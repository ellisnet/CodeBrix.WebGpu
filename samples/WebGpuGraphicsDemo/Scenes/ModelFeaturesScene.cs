using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using CodeBrix.WebGpu.Graphics.Text;
using WebGpuGraphicsDemo.Hud;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// The model renderer's per-instance looks (Tint, Alpha), node visibility, and the two ways to finish a frame: the
/// WebPlatform renderer's order and options (EndOpaque, the sky, EndBlended, with TwoPassDoubleSided and
/// SortBlendedByCurrentPose on) against this renderer's defaults (End() before the sky, both options off).
/// </summary>
internal sealed class ModelFeaturesScene : DemoScene
{
    private readonly List<ModelInstance> instances = new List<ModelInstance>();
    private readonly List<(Vector3 Place, string Label)> labelled = new List<(Vector3, string)>();
    private readonly Camera camera = new Camera { FieldOfView = 0.8f, NearPlane = 0.1f, FarPlane = 200f };
    private readonly OrbitCamera orbit = new OrbitCamera { Target = new Vector3(0.2f, 1.3f, 0f), Distance = 9f, Pitch = 0.12f };
    private ModelRenderer models;
    private Model ground;
    private Model glass;
    private Model redPane;
    private Model bluePane;
    private SceneLighting lighting;
    private ModelInstance fading;
    private ModelInstance chest;
    private ModelInstance cat;
    private int? chosenMode;
    private int mode;

    /// <inheritdoc />
    public override string Key => "models";

    /// <inheritdoc />
    public override string Title => "Model renderer: looks, nodes, drawing order";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "Foxes: as loaded, Tint (1, 0.35, 0.35), Alpha fading in and out. The chest's lid and the cat's tail are hidden nodes, now and then.",
        mode == 0
            ? "NOW: EndOpaque / sky / EndBlended, TwoPassDoubleSided + SortBlendedByCurrentPose on (the WebPlatform renderer's way)."
            : "NOW: End() then the sky, both options off (this renderer's defaults): the panes vanish against the sky.",
        "The glass ball: one draw of both faces (off) or back faces then front faces (on). The panes: red and blue glass in the sky.",
    };

    /// <inheritdoc />
    public override string Controls => "M: switch the finishing order and options (they alternate every 3 s until pressed)";

    /// <inheritdoc />
    public override double[] DefaultStills => new[] { 1.0, 2.0, 4.0 };

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        mode = chosenMode ?? CycledMode(time, 2);
        orbit.Yaw = 0.25f + (0.25f * MathF.Sin((float)time * 0.3f));
        orbit.Apply(camera);
        fading.Alpha = 0.15f + (0.85f * (0.5f + (0.5f * MathF.Cos((float)time * 1.6f))));
        bool hidden = ((int)Math.Floor(time / 1.5)) % 2 == 0;
        chest.SetNodeVisibleNamed("lid", !hidden);
        cat.SetNodeVisibleNamed("tail", !hidden);
        Animate(instances, delta);
    }

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        bool webPlatform = mode == 0;
        models.TwoPassDoubleSided = webPlatform;
        models.SortBlendedByCurrentPose = webPlatform;
        using RenderPass pass = frame.BeginScenePass("scene", Color4.Black);
        models.Begin(pass, camera, lighting);
        foreach (ModelInstance instance in instances) models.Draw(instance);
        if (webPlatform)
        {
            models.EndOpaque();
            Demo.Sky.Draw(pass, camera, lighting);
            models.EndBlended();
        }
        else
        {
            models.End();
            Demo.Sky.Draw(pass, camera, lighting);
        }
    }

    /// <inheritdoc />
    public override void DrawOverlay(SpriteBatch batch, HudText text, SceneFrame frame)
    {
        float size = MathF.Round(14 * DemoHud.Scale(frame.Height));
        foreach ((Vector3 place, string label) in labelled)
        {
            // Under the feet: the label follows the 3D point as the camera moves.
            ScreenPoint point = camera.WorldToScreenPoint(place + new Vector3(0f, 0f, 0.7f), frame.Width, frame.Height);
            if (!point.InView) continue;
            TextQuads quads = text.Layout(text.Bold, label, size);
            text.DrawShadowed(text.Bold, label, size, new Vector2(point.X - (quads.Metrics.Width / 2f), point.Y), Color4.White);
        }
    }

    /// <inheritdoc />
    public override void AddStats(List<string> lines)
    {
        ModelRenderStats stats = models.FrameStats;
        lines.Add("draw calls " + stats.DrawCalls + " (opaque " + stats.OpaqueDrawCalls + ", blended " + stats.BlendedDrawCalls + ")   instances " + stats.Instances + " (blended " + stats.BlendedInstances + ")");
        lines.Add("fading fox Alpha " + fading.Alpha.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        models?.Dispose();
        ground?.Dispose();
        glass?.Dispose();
        redPane?.Dispose();
        bluePane?.Dispose();
    }

    /// <inheritdoc />
    protected override void Setup()
    {
        models = Gpu.CreateModelRenderer();
        ground = SceneKit.Ground(Gpu, 80f, SceneKit.Color(110, 168, 84));
        lighting = Demo.DayLighting();
        instances.Add(ground.CreateInstance());

        Model fox = Demo.Assets.Animal("fox");
        ModelInstance plain = Add(fox, new Vector3(-3.6f, 0f, 0f), 1.1f, "as loaded");
        ModelInstance tinted = Add(fox, new Vector3(-2f, 0f, 0f), 1.1f, "Tint");
        tinted.Tint = new Vector3(1f, 0.35f, 0.35f);
        fading = Add(fox, new Vector3(-0.4f, 0f, 0f), 1.1f, "Alpha");
        chest = Add(Demo.Assets.Prop("chest"), new Vector3(1.4f, 0f, 0f), 0.9f, "lid node");
        chest.Animation.Play("open-close");
        cat = Add(Demo.Assets.Animal("cat"), new Vector3(3.2f, 0f, 0f), 1.1f, "tail node");
        foreach (ModelInstance animal in new[] { plain, tinted, fading, cat }) animal.Animation.Play("idle");

        // Glass: blended, double-sided materials (set right after loading, before the first draw).
        glass = Translucent("glass ball", SceneKit.Sphere(0.55f, 48, 24), SceneKit.Color(170, 220, 255, 0.28f));
        instances.Add(glass.CreateInstance(Matrix4x4.CreateTranslation(-1.1f, 0.65f, 2.2f)));
        redPane = Translucent("red pane", SceneKit.Quad(1.6f, 1.1f), SceneKit.Color(255, 60, 60, 0.45f));
        bluePane = Translucent("blue pane", SceneKit.Quad(1.6f, 1.1f), SceneKit.Color(70, 120, 255, 0.45f));
        instances.Add(redPane.CreateInstance(Matrix4x4.CreateRotationY(0.25f) * Matrix4x4.CreateTranslation(-2.4f, 2.5f, -1.5f)));
        instances.Add(bluePane.CreateInstance(Matrix4x4.CreateRotationY(-0.25f) * Matrix4x4.CreateTranslation(0.6f, 2.5f, -1.5f)));
    }

    /// <inheritdoc />
    protected override void OnKey(char key)
    {
        if (key == 'm') chosenMode = (mode + 1) % 2;
    }

    private ModelInstance Add(Model model, Vector3 at, float height, string label)
    {
        ModelInstance instance = model.CreateInstance(SceneKit.Standing(model, at, height, 0.35f));
        instances.Add(instance);
        labelled.Add((at, label));
        return instance;
    }

    private Model Translucent(string name, SceneKit.Geometry geometry, Vector4 color)
    {
        Model model = SceneKit.Build(Gpu, name, color, 0f, 0.05f, geometry);
        model.Materials[0].AlphaMode = MaterialAlphaMode.Blend;
        model.Materials[0].DoubleSided = true;
        return model;
    }
}
