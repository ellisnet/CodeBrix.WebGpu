using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using SkiaSharp;
using WebGpuGraphicsDemo.Rendering;
using WebGpuGraphicsDemo.Scenes;

namespace WebGpuGraphicsDemo.Hosting;

/// <summary>
/// Renders scenes into PNG files at a FIXED time step: frame n shows scene time n / fps and every scene steps by exactly
/// 1 / fps, so the same command always gives the same pictures (scenes that simulate - water, particles - are run
/// through every frame up to the last still). Scenes that use the pointer play their own script.
/// </summary>
internal static class HeadlessRunner
{
    /// <summary>Runs the headless mode.</summary>
    /// <param name="assets">The Assets folder.</param>
    /// <param name="options">The options.</param>
    /// <returns>The exit code (2 when WebGPU reported an error).</returns>
    public static int Run(string assets, DemoOptions options)
    {
        int width = options.Width > 0 ? options.Width : 960;
        int height = options.Height > 0 ? options.Height : 540;
        List<int> chosen = options.Scene == null || options.Scene == "all"
            ? Enumerable.Range(0, SceneCatalog.All.Count).ToList()
            : new List<int> { SceneCatalog.IndexOf(options.Scene) };
        using DemoRenderer renderer = new DemoRenderer(assets, width, height, headless: true, options.Timings);
        renderer.ShowHud = options.Hud;
        Console.WriteLine("Device: " + renderer.Device.Backend + " - " + renderer.Device.AdapterName + "; final target " + renderer.Target + "; frame timer GPU times: " + (renderer.Timer.GpuAvailable ? "yes" : "no"));
        double step = 1.0 / options.FramesPerSecond;
        int errorCount = 0;
        foreach (int index in chosen)
        {
            SceneInfo info = SceneCatalog.All[index];
            string folder = Path.Combine(options.HeadlessFolder, info.Key);
            Directory.CreateDirectory(folder);
            Stopwatch clock = Stopwatch.StartNew();
            using DemoScene scene = info.Create();
            scene.Load(renderer);
            double[] stills = options.Stills ?? scene.DefaultStills;
            int lastStill = stills.Length == 0 ? -1 : stills.Max(s => (int)Math.Round(s * options.FramesPerSecond));
            int frames = Math.Max(options.SequenceFrames, lastStill + 1);
            if (options.SequenceFrames > 0) Directory.CreateDirectory(Path.Combine(folder, "frames"));
            int written = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                renderer.RenderFrame(scene, index, frame * step, frame == 0 ? 0 : step, paused: false);
                if (frame < options.SequenceFrames)
                {
                    Save(renderer, Path.Combine(folder, "frames", string.Format(CultureInfo.InvariantCulture, "frame-{0:D4}.png", frame)));
                    written++;
                }

                foreach (double still in stills.Where(s => (int)Math.Round(s * options.FramesPerSecond) == frame))
                {
                    Save(renderer, Path.Combine(folder, "still-" + still.ToString("0.0##", CultureInfo.InvariantCulture) + "s.png"));
                    written++;
                }
            }

            renderer.Context.WaitIdle();
            foreach (string error in renderer.Device.TakeUncapturedErrors())
            {
                Console.WriteLine("WebGPU error: " + error);
                errorCount++;
            }

            foreach (CodeBrix.WebGpu.Graphics.GraphicsError error in renderer.Context.TakeErrors())
            {
                Console.WriteLine("WebGPU error: " + error.Message);
                errorCount++;
            }

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0,-18} {1,4} frames rendered, {2,3} PNGs in {3} ({4:F1} s)", info.Key, frames, written, folder, clock.Elapsed.TotalSeconds));
        }

        return errorCount == 0 ? 0 : 2;
    }

    private static void Save(DemoRenderer renderer, string path)
    {
        using SKImage image = renderer.ReadImage() ?? throw new InvalidOperationException("Reading the frame back failed: " + renderer.Target.LastError);
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        using FileStream stream = File.Create(path);
        png.SaveTo(stream);
    }
}
