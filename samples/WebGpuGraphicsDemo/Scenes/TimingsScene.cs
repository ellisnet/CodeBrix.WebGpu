using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using WebGpuGraphicsDemo.Hud;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// The frame timer: every pass of every frame in this demo is marked with FrameTimer.Pass(name), and the GPU times
/// arrive a few frames later without anything waiting for the GPU. This scene does more work in more passes (a field
/// of models, then glows and particles in a second pass, bloom) and draws the timer's results as bars: GPU time per
/// pass, smoothed, and the CPU time of the frame.
/// </summary>
internal sealed class TimingsScene : DemoScene
{
    private readonly List<ModelInstance> instances = new List<ModelInstance>();
    private readonly Queue<double> cpuHistory = new Queue<double>();
    private readonly Camera camera = new Camera { FieldOfView = 0.85f, NearPlane = 0.1f, FarPlane = 200f };
    private readonly OrbitCamera orbit = new OrbitCamera { Target = new Vector3(0f, 0.5f, 0f), Distance = 22f, Pitch = 0.42f };
    private ModelRenderer models;
    private GlowLayer glows;
    private ParticleSystem sparks;
    private Model ground;
    private SceneLighting lighting;
    private double time;

    /// <inheritdoc />
    public override string Key => "timings";

    /// <inheritdoc />
    public override string Title => "Frame timer";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "Every pass of this demo is timed: scene, effects, tone map, overlay - GPU milliseconds per pass, smoothed over 30 frames.",
        "The bars (right) are FrameTimer.Timings.Passes; the graph is the CPU time of the last frames. Nothing waits for the GPU.",
        "A headless render leaves the measured numbers out unless --timings is given (they differ from run to run).",
    };

    /// <inheritdoc />
    public override bool UsesBloom => true;

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        this.time = time;
        orbit.Yaw = (float)time * 0.12f;
        orbit.Apply(camera);
        Animate(instances, delta);
        if (Demo.Timer.Timings.Frame > 0)
        {
            cpuHistory.Enqueue(Demo.Timer.Timings.CpuMilliseconds);
            while (cpuHistory.Count > 120) cpuHistory.Dequeue();
        }
    }

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        sparks.Update(frame.Frame, frame.Delta);
        using (RenderPass pass = frame.BeginScenePass("scene", Color4.Black))
        {
            models.Begin(pass, camera, lighting);
            foreach (ModelInstance instance in instances) models.Draw(instance);
            models.EndOpaque();
            Demo.Sky.Draw(pass, camera, lighting);
        }

        using (RenderPass pass = frame.BeginScenePass("effects", null))
        {
            glows.Begin(pass, camera, time);
            for (int index = 0; index < 40; index++)
            {
                float angle = index * MathF.Tau / 40f;
                glows.Add(new Glow(new Vector3(MathF.Sin(angle) * 9f, 1.2f, MathF.Cos(angle) * 9f), 0.6f, new Vector3(1f, 0.7f, 0.35f), 4f).WithPulse(new GlowPulse(1f, 0.5f, index / 40f)));
            }

            glows.End();
            sparks.Draw(pass, camera);
            models.EndBlended(pass);
        }
    }

    /// <inheritdoc />
    public override void DrawOverlay(SpriteBatch batch, HudText text, SceneFrame frame)
    {
        float s = DemoHud.Scale(frame.Height);
        float width = MathF.Round(280 * s);
        float row = MathF.Round(20 * s);
        float size = MathF.Round(13 * s);
        IReadOnlyList<PassTiming> passes = Demo.Timer.Timings.Passes;
        RectangleF panel = new RectangleF(frame.Width - width - (12 * s), frame.Height - (row * (passes.Count + 6)) - (12 * s), width, row * (passes.Count + 6));
        batch.FillRectangle(panel, DemoHud.Panel);
        float x = panel.Left + (10 * s);
        float y = panel.Top + (8 * s);
        text.Draw(text.Bold, "GPU time per pass", size, new Vector2(x, y), DemoHud.Accent);
        y += row;
        if (!Demo.ShowTimings)
        {
            text.Draw(text.Regular, "(measured live, or with --timings)", size, new Vector2(x, y), DemoHud.Dim);
            return;
        }

        if (!Demo.Timer.GpuAvailable) text.Draw(text.Regular, "this device has no timestamp queries", size, new Vector2(x, y), DemoHud.Dim);
        double scale = Math.Max(1.0, Demo.Timer.Timings.GpuTotalMillisecondsSmoothed ?? 1.0);
        foreach (PassTiming pass in passes)
        {
            string label = string.Format(CultureInfo.InvariantCulture, "{0} {1:0.00} ms", pass.Name, pass.GpuMillisecondsSmoothed);
            float bar = (float)(pass.GpuMillisecondsSmoothed / scale) * (width - (20 * s));
            batch.FillRectangle(new RectangleF(x, y + (2 * s), Math.Max(2f, bar), row - (4 * s)), new Color4(0.35f, 0.6f, 1f, 0.75f));
            text.Draw(text.Regular, label, size, new Vector2(x + (4 * s), y + (2 * s)), Color4.White);
            y += row;
        }

        y += row * 0.5f;
        text.Draw(text.Bold, string.Format(CultureInfo.InvariantCulture, "CPU per frame (now {0:0.00} ms)", Demo.Timer.Timings.CpuMillisecondsSmoothed), size, new Vector2(x, y), DemoHud.Accent);
        y += row;
        float graphHeight = row * 2.5f;
        int index = 0;
        float step = (width - (20 * s)) / 120f;
        foreach (double cpu in cpuHistory)
        {
            float h = (float)Math.Min(1.0, cpu / 33.3) * graphHeight;
            batch.FillRectangle(new RectangleF(x + (index * step), y + graphHeight - h, Math.Max(1f, step - 0.5f), h), cpu <= 16.7 ? new Color4(0.42f, 0.84f, 0.42f, 1f) : DemoHud.Accent);
            index++;
        }
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        sparks?.Dispose();
        glows?.Dispose();
        models?.Dispose();
        ground?.Dispose();
    }

    /// <inheritdoc />
    protected override void Setup()
    {
        models = Gpu.CreateModelRenderer();
        glows = Gpu.CreateGlowLayer();
        ground = SceneKit.Ground(Gpu, 100f, SceneKit.Color(100, 120, 90));
        lighting = Demo.DuskLighting();
        lighting.LightIntensity = 0.8f;
        instances.Add(ground.CreateInstance());
        string[] animals = { "fox", "dog", "cat", "panda", "bunny", "pig" };
        for (int ring = 0; ring < 3; ring++)
        {
            for (int index = 0; index < 16; index++)
            {
                Model model = Demo.Assets.Animal(animals[(index + ring) % animals.Length]);
                float angle = (index * MathF.Tau / 16f) + (ring * 0.2f);
                ModelInstance instance = model.CreateInstance(SceneKit.Standing(model, new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle)) * (3f + (ring * 2f)), 0.9f, angle));
                instance.Animation.Play("dance", AnimationLoopMode.Loop, 1f, index * 0.1f);
                instances.Add(instance);
            }
        }

        sparks = Gpu.CreateParticleSystem(new ParticleSystemOptions { Capacity = 8192, Seed = 5 });
        sparks.Emitter.Shape = EmitterShape.Cone(0.2f, 0.5f);
        sparks.Emitter.Rate = 900f;
        sparks.Emitter.SpeedMin = 2f;
        sparks.Emitter.SpeedMax = 5f;
        sparks.Settings.Acceleration = new Vector3(0f, -3f, 0f);
        sparks.Settings.SizeAtBirth = 0.08f;
        sparks.Settings.Intensity = 4f;
    }
}
