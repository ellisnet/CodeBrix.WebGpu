using CodeBrix.WebGpu.Graphics;

namespace WebGpuGraphicsDemo.Rendering;

/// <summary>What a scene gets for one frame: the GraphicsFrame (on the final target), the HDR scene target, the size and the time.</summary>
internal sealed class SceneFrame
{
    /// <summary>Creates the frame record.</summary>
    /// <param name="renderer">The renderer.</param>
    /// <param name="time">Scene seconds.</param>
    /// <param name="delta">The step since the last frame.</param>
    public SceneFrame(DemoRenderer renderer, double time, double delta)
    {
        Renderer = renderer;
        Time = time;
        Delta = delta;
    }

    /// <summary>The renderer.</summary>
    public DemoRenderer Renderer { get; }

    /// <summary>The frame being recorded (null outside <see cref="Scenes.DemoScene.Render" /> and Compose).</summary>
    public GraphicsFrame Frame { get; internal set; }

    /// <summary>Scene seconds.</summary>
    public double Time { get; }

    /// <summary>The step since the last frame (0 when paused).</summary>
    public double Delta { get; }

    /// <summary>The HDR scene target (RGBA16Float, Depth32Float depth, the scene's sample count).</summary>
    public HeadlessRenderTarget Hdr => Renderer.Hdr;

    /// <summary>The final target's width in pixels.</summary>
    public int Width => Renderer.Width;

    /// <summary>The final target's height in pixels.</summary>
    public int Height => Renderer.Height;

    /// <summary>Width / height.</summary>
    public float Aspect => Width / (float)Height;

    /// <summary>Opens a pass on the HDR target, timed by the frame timer under <paramref name="name" />.</summary>
    /// <param name="name">The timer's name for the pass.</param>
    /// <param name="clear">The clear colour, or null to keep (load) colour and depth.</param>
    /// <returns>The pass.</returns>
    public RenderPass BeginScenePass(string name, Color4? clear)
    {
        RenderPassOptions options = new RenderPassOptions { Timestamps = Renderer.Timer.Pass(name), Label = name };
        return Frame.BeginRenderPass(Hdr.View, clear, clear.HasValue ? 1f : (float?)null, in options);
    }
}
