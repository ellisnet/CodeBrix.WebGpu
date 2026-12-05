using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// GPU particles: three systems simulated by a compute pass each frame and drawn in one instanced draw each - sparks
/// rising from the camp fire (additive, stretched along their motion), smoke drifting up from it (transparent, lit by
/// the scene's light) and a fountain falling back under gravity. The same seed and the same time steps give the same
/// particles, which is why the headless frames repeat exactly.
/// </summary>
internal sealed class ParticlesScene : DemoScene
{
    private readonly List<ModelInstance> instances = new List<ModelInstance>();
    private readonly Camera camera = new Camera { FieldOfView = 0.8f, NearPlane = 0.1f, FarPlane = 200f };
    private readonly OrbitCamera orbit = new OrbitCamera { Target = new Vector3(0.8f, 1.4f, 0f), Distance = 9.5f, Pitch = 0.22f };
    private ModelRenderer models;
    private ParticleSystem sparks;
    private ParticleSystem smoke;
    private ParticleSystem fountain;
    private Model ground;
    private SceneLighting lighting;

    /// <inheritdoc />
    public override string Key => "particles";

    /// <inheritdoc />
    public override string Title => "GPU particles";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "Sparks: additive, stretched along their motion. Smoke: transparent, lit by the key light (DrawLit).",
        "The fountain: a cone emitter, gravity and drag, a burst every 2 s.",
        "Each system is one compute step and one instanced draw per frame; seeded, so a replay gives the same particles.",
    };

    /// <inheritdoc />
    public override bool UsesBloom => true;

    /// <inheritdoc />
    public override double[] DefaultStills => new[] { 1.0, 2.5, 4.0 };

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        orbit.Yaw = 0.2f + ((float)time * 0.06f);
        orbit.Apply(camera);
        if (Math.Floor(time / 2.0) != Math.Floor((time - delta) / 2.0)) fountain.Burst(160);
    }

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        // Outside any pass, before the pass that draws them.
        sparks.Update(frame.Frame, frame.Delta);
        smoke.Update(frame.Frame, frame.Delta);
        fountain.Update(frame.Frame, frame.Delta);
        DrawModelsAndSky(frame, models, camera, lighting, renderer =>
        {
            foreach (ModelInstance instance in instances) renderer.Draw(instance);
        }, pass =>
        {
            smoke.DrawLit(pass, camera, lighting);
            fountain.Draw(pass, camera);
            sparks.Draw(pass, camera);
        });
    }

    /// <inheritdoc />
    public override void AddStats(List<string> lines) => lines.Add("spawned: sparks " + sparks.SpawnedCount + ", smoke " + smoke.SpawnedCount + ", fountain " + fountain.SpawnedCount + "   alive at most " + (sparks.AliveAtMost + smoke.AliveAtMost + fountain.AliveAtMost));

    /// <inheritdoc />
    public override void Dispose()
    {
        sparks?.Dispose();
        smoke?.Dispose();
        fountain?.Dispose();
        models?.Dispose();
        ground?.Dispose();
    }

    /// <inheritdoc />
    protected override void Setup()
    {
        models = Gpu.CreateModelRenderer();
        ground = SceneKit.Ground(Gpu, 80f, SceneKit.Color(96, 104, 90));
        lighting = Demo.DuskLighting();
        lighting.LightIntensity = 0.9f;
        lighting.Ambient = AmbientLighting.Environment;
        instances.Add(ground.CreateInstance());
        Model fire = Demo.Assets.Prop("campfire-pit");
        instances.Add(fire.CreateInstance(SceneKit.Standing(fire, Vector3.Zero, 0.5f, 0f)));
        Model rock = Demo.Assets.Prop("rock-c");
        instances.Add(rock.CreateInstance(SceneKit.Standing(rock, new Vector3(4f, 0f, -0.5f), 0.8f, 0f)));

        sparks = Gpu.CreateParticleSystem(new ParticleSystemOptions { Capacity = 4096, Seed = 7, Label = "sparks" });
        sparks.Emitter.Shape = EmitterShape.Cone(0.25f, 0.35f);
        sparks.Emitter.Position = new Vector3(0f, 0.3f, 0f);
        sparks.Emitter.Rate = 220f;
        sparks.Emitter.SpeedMin = 1.5f;
        sparks.Emitter.SpeedMax = 3.2f;
        sparks.Emitter.LifetimeMin = 0.8f;
        sparks.Emitter.LifetimeMax = 1.6f;
        sparks.Settings.Acceleration = new Vector3(0.2f, 0.6f, 0f);
        sparks.Settings.Drag = 0.6f;
        sparks.Settings.SizeAtBirth = 0.06f;
        sparks.Settings.SizeAtDeath = 0.02f;
        sparks.Settings.Intensity = 6f;
        sparks.Stretch = new ParticleStretch();

        smoke = Gpu.CreateParticleSystem(new ParticleSystemOptions { Capacity = 2048, Seed = 3, Blend = GlowBlend.Transparent, Label = "smoke" });
        smoke.Emitter.Shape = EmitterShape.Sphere(0.3f);
        smoke.Emitter.Position = new Vector3(0f, 0.6f, 0f);
        smoke.Emitter.Rate = 40f;
        smoke.Emitter.Spread = 0.2f;
        smoke.Emitter.SpeedMin = 0.5f;
        smoke.Emitter.SpeedMax = 0.9f;
        smoke.Emitter.LifetimeMin = 3f;
        smoke.Emitter.LifetimeMax = 4.5f;
        smoke.Settings.Acceleration = new Vector3(0.35f, 0.1f, 0f);
        smoke.Settings.SizeAtBirth = 0.4f;
        smoke.Settings.SizeAtDeath = 1.6f;
        smoke.Settings.ColorAtBirth = new Vector3(0.45f, 0.42f, 0.4f);
        smoke.Settings.ColorAtDeath = new Vector3(0.6f, 0.6f, 0.62f);
        smoke.Settings.OpacityAtBirth = 0.5f;
        smoke.Settings.OpacityAtDeath = 0f;

        fountain = Gpu.CreateParticleSystem(new ParticleSystemOptions { Capacity = 4096, Seed = 11, Label = "fountain" });
        fountain.Emitter.Shape = EmitterShape.Cone(0.08f, 0.22f);
        fountain.Emitter.Position = new Vector3(4f, 0.8f, -0.5f);
        fountain.Emitter.Rate = 300f;
        fountain.Emitter.SpeedMin = 4.2f;
        fountain.Emitter.SpeedMax = 5f;
        fountain.Emitter.LifetimeMin = 1.6f;
        fountain.Emitter.LifetimeMax = 1.9f;
        fountain.Settings.Acceleration = new Vector3(0f, -9.81f, 0f);
        fountain.Settings.Drag = 0.3f;
        fountain.Settings.SizeAtBirth = 0.07f;
        fountain.Settings.SizeAtDeath = 0.04f;
        fountain.Settings.ColorAtBirth = new Vector3(0.55f, 0.8f, 1f);
        fountain.Settings.ColorAtDeath = new Vector3(0.3f, 0.5f, 1f);
        fountain.Settings.Intensity = 2.5f;
    }
}
