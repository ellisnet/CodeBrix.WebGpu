using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// The glow layer and bloom at dusk: camera-facing lamp glows, round glows lying on the ground under them, an upright
/// fixed glow, two pulsing blue glows (the pulse is worked out on the GPU from the scene time) and the camp fire's
/// glow; then bloom on the HDR scene before tone mapping - default settings, strong settings, or off, alternating.
/// </summary>
internal sealed class GlowBloomScene : DemoScene
{
    private static readonly string[] ModeNames = { "bloom with its default settings", "strong bloom (threshold 1.1, intensity 2, radius 7)", "bloom OFF" };
    private readonly List<ModelInstance> instances = new List<ModelInstance>();
    private readonly Camera camera = new Camera { FieldOfView = 0.8f, NearPlane = 0.1f, FarPlane = 200f };
    private readonly OrbitCamera orbit = new OrbitCamera { Target = new Vector3(0f, 0.9f, 0f), Distance = 10f, Pitch = 0.3f };
    private readonly Vector3[] lamps = { new Vector3(-3.5f, 1.9f, 1f), new Vector3(3.2f, 1.9f, 0.5f), new Vector3(0.2f, 1.9f, -3.4f) };
    private ModelRenderer models;
    private GlowLayer glows;
    private Model ground;
    private SceneLighting lighting;
    private int? chosenMode;
    private int mode;
    private double time;

    /// <inheritdoc />
    public override string Key => "glow-bloom";

    /// <inheritdoc />
    public override string Title => "Glow layer and bloom";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "Lamps: camera-facing glows; round glows lie on the ground under them; an upright glow stands behind; two blue glows pulse.",
        "NOW: " + ModeNames[mode] + ". Bloom gives bright things a wide, soft halo (it alternates every 3 s).",
        "Glows are additive light sprites (depth tested, never written); bloom works on the HDR scene before tone mapping.",
    };

    /// <inheritdoc />
    public override string Controls => "B: next bloom setting";

    /// <inheritdoc />
    public override bool UsesBloom => mode != 2;

    /// <inheritdoc />
    public override double[] DefaultStills => new[] { 1.0, 4.0, 7.0 };

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        this.time = time;
        mode = chosenMode ?? CycledMode(time, 3);
        Demo.Bloom.Settings = mode == 1 ? new BloomSettings { Threshold = 1.1f, Intensity = 2f, Radius = 7 } : new BloomSettings();
        orbit.Yaw = 0.4f + ((float)time * 0.07f);
        orbit.Apply(camera);
        Animate(instances, delta);
    }

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        DrawModelsAndSky(frame, models, camera, lighting, renderer =>
        {
            foreach (ModelInstance instance in instances) renderer.Draw(instance);
        }, pass =>
        {
            glows.Begin(pass, camera, time);
            Vector3 warm = new Vector3(1f, 0.72f, 0.38f);
            foreach (Vector3 lamp in lamps)
            {
                glows.Add(new Glow(lamp, 0.9f, warm, 6f));
                glows.AddOriented(new Glow(new Vector3(lamp.X, 0.02f, lamp.Z), 3.2f, warm, 0.8f), GlowFacing.Flat(Vector3.UnitY, 1f));
            }

            glows.AddOriented(new Glow(new Vector3(0f, 1.4f, -6f), 2.2f, new Vector3(1f, 0.85f, 0.55f), 2.5f), GlowFacing.Flat(Vector3.UnitZ, 1.6f));
            glows.Add(new Glow(new Vector3(-1.8f, 1.2f, -1.5f), 0.7f, new Vector3(0.3f, 0.55f, 1f), 5f).WithPulse(new GlowPulse(0.8f, 0.8f, 0f)));
            glows.Add(new Glow(new Vector3(1.9f, 1.2f, -1.5f), 0.7f, new Vector3(0.3f, 0.55f, 1f), 5f).WithPulse(new GlowPulse(0.8f, 0.8f, 0.5f)));
            glows.Add(new Glow(new Vector3(0f, 0.45f, 1.8f), 1.4f, new Vector3(1f, 0.45f, 0.12f), 5f).WithPulse(new GlowPulse(3.1f, 0.25f, 0f)));
            glows.End();
        });
    }

    /// <inheritdoc />
    public override void AddStats(List<string> lines) => lines.Add("glows " + glows.LastGlowCount + " in " + glows.LastDrawCallCount + " draw calls   bloom levels " + Demo.Bloom.LastLevelCount);

    /// <inheritdoc />
    public override void Dispose()
    {
        Demo.Bloom.Settings = new BloomSettings();
        glows?.Dispose();
        models?.Dispose();
        ground?.Dispose();
    }

    /// <inheritdoc />
    protected override void Setup()
    {
        models = Gpu.CreateModelRenderer();
        glows = Gpu.CreateGlowLayer();
        ground = SceneKit.Ground(Gpu, 80f, SceneKit.Color(90, 96, 88));
        lighting = Demo.DuskLighting();
        instances.Add(ground.CreateInstance());
        Model barrel = Demo.Assets.Prop("barrel");
        foreach (Vector3 lamp in lamps) instances.Add(barrel.CreateInstance(SceneKit.Standing(barrel, new Vector3(lamp.X, 0f, lamp.Z), 1.4f, lamp.X)));
        foreach ((string name, float x, float z, float h) in new[] { ("campfire-pit", 0f, 1.8f, 0.5f), ("tree", -5.5f, -4f, 3.4f), ("tree-tall", 5f, -5f, 4f), ("fence", 0f, -6.3f, 1f) })
        {
            Model model = Demo.Assets.Prop(name);
            instances.Add(model.CreateInstance(SceneKit.Standing(model, new Vector3(x, 0f, z), h, x)));
        }

        Model fox = Demo.Assets.Animal("fox");
        ModelInstance sitting = fox.CreateInstance(SceneKit.Standing(fox, new Vector3(1.6f, 0f, 3f), 0.9f, -2.4f));
        sitting.Animation.Play("idle");
        instances.Add(sitting);
    }

    /// <inheritdoc />
    protected override void OnKey(char key)
    {
        if (key == 'b') chosenMode = (mode + 1) % 3;
    }
}
