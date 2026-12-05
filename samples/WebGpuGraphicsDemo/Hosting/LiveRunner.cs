using System;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CodeBrix.Sdl3;
using CodeBrix.WebGpu.Graphics;
using CodeBrix.WebGpu.Native;
using WebGpuGraphicsDemo.Rendering;
using WebGpuGraphicsDemo.Scenes;
using static CodeBrix.Sdl3.SDL3;

namespace WebGpuGraphicsDemo.Hosting;

/// <summary>
/// The live window: SDL opens it, its native handles become a WebGPU window surface, and the loop turns SDL's events
/// into plain values for the scenes (keys, pointer positions in the final target's pixels, wheel amounts). The scene
/// clock is the wall clock while running (Space pauses it); a scene is made afresh and starts at time 0 whenever it
/// is shown.
/// </summary>
internal static unsafe class LiveRunner
{
    /// <summary>Runs the live mode.</summary>
    /// <param name="assets">The Assets folder.</param>
    /// <param name="options">The options.</param>
    /// <returns>The exit code.</returns>
    public static int Run(string assets, DemoOptions options)
    {
        if (!string.IsNullOrEmpty(options.VideoDriver)) SDL_SetHint(SDL_HINT_VIDEO_DRIVER, options.VideoDriver);
        if (!SDL_Init(SDL_InitFlags.SDL_INIT_VIDEO))
        {
            Console.Error.WriteLine("SDL_Init failed: " + SDL_GetError());
            return 1;
        }

        SDL_WindowFlags flags = SDL_WindowFlags.SDL_WINDOW_RESIZABLE | SDL_WindowFlags.SDL_WINDOW_HIGH_PIXEL_DENSITY;
        if (OperatingSystem.IsMacOS()) flags |= SDL_WindowFlags.SDL_WINDOW_METAL;
        SDL_Window* window = SDL_CreateWindow("WebGpuGraphicsDemo - CodeBrix.WebGpu.Graphics", options.Width > 0 ? options.Width : 1280, options.Height > 0 ? options.Height : 720, flags);
        if (window == null)
        {
            Console.Error.WriteLine("SDL_CreateWindow failed: " + SDL_GetError());
            SDL_Quit();
            return 1;
        }

        IntPtr metalView = IntPtr.Zero;
        try
        {
            NativeWindowSource source = SdlWindowHandles.From(window, out metalView);
            Console.WriteLine("SDL video driver: " + SDL_GetCurrentVideoDriver() + "; window: " + source);
            int pixelWidth;
            int pixelHeight;
            SDL_GetWindowSizeInPixels(window, &pixelWidth, &pixelHeight);
            using DemoRenderer renderer = new DemoRenderer(assets, pixelWidth, pixelHeight, headless: false, showTimings: true);
            renderer.ShowHud = options.Hud;
            using WindowSurface surface = renderer.Context.CreateWindowSurface(source);
            surface.Configure(pixelWidth, pixelHeight, PresentMode.Fifo, TextureFormat.Undefined, withDepth: false);
            Console.WriteLine("Device: " + renderer.Device.Backend + " - " + renderer.Device.AdapterName + "; surface " + surface.Width + "x" + surface.Height + " " + surface.Format + "; final target " + renderer.Target);
            int first = options.Scene == null || options.Scene == "all" ? 0 : SceneCatalog.IndexOf(options.Scene);
            return new Session(window, renderer, surface, first, options).Loop();
        }
        finally
        {
            if (metalView != IntPtr.Zero) SDL_Metal_DestroyView(metalView);
            SDL_DestroyWindow(window);
            SDL_Quit();
        }
    }

    private sealed class Session
    {
        private readonly SDL_Window* window;
        private readonly DemoRenderer renderer;
        private readonly WindowSurface surface;
        private readonly DemoOptions options;
        private DemoScene scene;
        private int current;
        private double sceneTime;
        private bool paused;
        private float pixelScale = 1f;

        public Session(SDL_Window* window, DemoRenderer renderer, WindowSurface surface, int first, DemoOptions options)
        {
            this.window = window;
            this.renderer = renderer;
            this.surface = surface;
            this.options = options;
            current = first;
            UpdatePixelScale();
        }

        private DemoScene Scene => scene;

        public int Loop()
        {
            Stopwatch wall = Stopwatch.StartNew();
            Stopwatch frameClock = Stopwatch.StartNew();
            double shownAt = 0;
            int scenesShown = 1;
            long presented = 0;
            bool running = true;
            Show(current);
            SDL_Event e;
            while (running)
            {
                while (SDL_PollEvent(&e))
                {
                    running &= Handle(ref e);
                }

                if (options.Seconds > 0 && wall.Elapsed.TotalSeconds >= options.Seconds) running = false;
                if (options.MaxFrames > 0 && presented >= options.MaxFrames) running = false;
                if (running && options.Tour > 0 && wall.Elapsed.TotalSeconds - shownAt >= options.Tour)
                {
                    Show((current + 1) % SceneCatalog.All.Count);
                    shownAt = wall.Elapsed.TotalSeconds;
                    scenesShown++;
                }

                if (!running) break;
                if (surface.Width == 0 || surface.Height == 0)
                {
                    SDL_Delay(16);
                    continue;
                }

                double delta = paused ? 0 : Math.Min(0.1, frameClock.Elapsed.TotalSeconds);
                frameClock.Restart();
                sceneTime += delta;
                renderer.RenderFrame(Scene, current, sceneTime, delta, paused);
                if (renderer.PresentTo(surface)) presented++;
                foreach (string error in renderer.Device.TakeUncapturedErrors()) Console.WriteLine("WebGPU error: " + error);
                foreach (GraphicsError error in renderer.Context.TakeErrors()) Console.WriteLine("WebGPU error: " + error.Message);
            }

            double elapsed = wall.Elapsed.TotalSeconds;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "Presented {0} frames in {1:F1} s: {2:F1} fps average; {3} scene(s) shown, the last {4}", presented, elapsed, presented / Math.Max(0.001, elapsed), scenesShown, SceneCatalog.All[current].Key));
            renderer.Context.WaitIdle();
            scene?.Dispose();
            return 0;
        }

        private bool Handle(ref SDL_Event e)
        {
            switch ((SDL_EventType)e.type)
            {
                case SDL_EventType.SDL_EVENT_QUIT:
                case SDL_EventType.SDL_EVENT_WINDOW_CLOSE_REQUESTED:
                    return false;
                case SDL_EventType.SDL_EVENT_WINDOW_PIXEL_SIZE_CHANGED:
                    surface.Resize(e.window.data1, e.window.data2);
                    if (e.window.data1 > 0 && e.window.data2 > 0) renderer.Resize(e.window.data1, e.window.data2);
                    UpdatePixelScale();
                    break;
                case SDL_EventType.SDL_EVENT_KEY_DOWN:
                    return OnKey(e.key);
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN:
                    Scene.PointerDown(e.button.button, new Vector2(e.button.x, e.button.y) * pixelScale, Shift());
                    break;
                case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_UP:
                    Scene.PointerUp(e.button.button, new Vector2(e.button.x, e.button.y) * pixelScale);
                    break;
                case SDL_EventType.SDL_EVENT_MOUSE_MOTION:
                    int buttons = 0;
                    if ((e.motion.state & SDL_MouseButtonFlags.SDL_BUTTON_LMASK) != 0) buttons |= 1;
                    if ((e.motion.state & SDL_MouseButtonFlags.SDL_BUTTON_MMASK) != 0) buttons |= 2;
                    if ((e.motion.state & SDL_MouseButtonFlags.SDL_BUTTON_RMASK) != 0) buttons |= 4;
                    Scene.PointerMove(new Vector2(e.motion.x, e.motion.y) * pixelScale, new Vector2(e.motion.xrel, e.motion.yrel) * pixelScale, buttons, Shift());
                    break;
                case SDL_EventType.SDL_EVENT_MOUSE_WHEEL:
                    // SDL's wheel is positive away from the user; the scenes take positive TOWARDS the user (zoom out).
                    Scene.Wheel(-e.wheel.y);
                    break;
            }

            return true;
        }

        private bool OnKey(SDL_KeyboardEvent key)
        {
            switch (key.key)
            {
                case SDL_Keycode.SDLK_ESCAPE:
                    return false;
                case SDL_Keycode.SDLK_RIGHT:
                case SDL_Keycode.SDLK_PAGEDOWN:
                    Show((current + 1) % SceneCatalog.All.Count);
                    break;
                case SDL_Keycode.SDLK_LEFT:
                case SDL_Keycode.SDLK_PAGEUP:
                    Show((current + SceneCatalog.All.Count - 1) % SceneCatalog.All.Count);
                    break;
                case SDL_Keycode.SDLK_SPACE:
                    if (!key.repeat) paused = !paused;
                    break;
                case SDL_Keycode.SDLK_H:
                    if (!key.repeat) renderer.ShowHud = !renderer.ShowHud;
                    break;
                default:
                    uint code = (uint)key.key;
                    if (!key.repeat && code >= 'a' && code <= 'z') Scene.KeyPress((char)code);
                    break;
            }

            return true;
        }

        /// <summary>Shows a scene from its start: the one shown before is released (the kit models stay loaded).</summary>
        private void Show(int index)
        {
            renderer.Context.WaitIdle();
            scene?.Dispose();
            current = index;
            sceneTime = 0;
            scene = SceneCatalog.All[index].Create();
            scene.Load(renderer);
            SDL_SetWindowTitle(window, "WebGpuGraphicsDemo - " + SceneCatalog.All[index].Title);
        }

        private bool Shift() => (SDL_GetModState() & SDL_Keymod.SDL_KMOD_SHIFT) != 0;

        private void UpdatePixelScale()
        {
            int width;
            int height;
            int pixelWidth;
            int pixelHeight;
            SDL_GetWindowSize(window, &width, &height);
            SDL_GetWindowSizeInPixels(window, &pixelWidth, &pixelHeight);
            pixelScale = width > 0 ? pixelWidth / (float)width : 1f;
        }
    }
}
