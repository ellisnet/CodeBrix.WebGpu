using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// Point lights and spotlights (SceneLighting.LocalLights) at dusk: three coloured point lights circle the camp at
/// different heights and a warm spotlight sweeps across it. Each light also carries a glow (GlowLayer), so where it
/// is can be seen; the glow is a look, the light is what colours the ground and the animals.
/// </summary>
internal sealed class LightsScene : DemoScene
{
    private readonly List<ModelInstance> instances = new List<ModelInstance>();
    private readonly Camera camera = new Camera { FieldOfView = 0.8f, NearPlane = 0.1f, FarPlane = 200f };
    private readonly OrbitCamera orbit = new OrbitCamera { Target = new Vector3(0f, 0.6f, 0f), Distance = 11f, Pitch = 0.5f };
    private readonly PointLight[] points =
    {
        new PointLight(Vector3.Zero, new Color4(1f, 0.25f, 0.2f), 4f, 7f),
        new PointLight(Vector3.Zero, new Color4(0.25f, 1f, 0.35f), 4f, 7f),
        new PointLight(Vector3.Zero, new Color4(0.3f, 0.45f, 1f), 4f, 7f),
    };

    private ModelRenderer models;
    private GlowLayer glows;
    private Model ground;
    private SceneLighting lighting;
    private SpotLight spot;
    private double time;

    /// <inheritdoc />
    public override string Key => "lights";

    /// <inheritdoc />
    public override string Title => "Point lights and spotlights";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "Dusk: three point lights (red, green, blue) circle the camp; a warm spotlight sweeps across it from above.",
        "Look for the coloured pools on the ground and the light on the animals' sides; the spot's edge is a soft cone.",
        "Up to 16 local lights per Begin/End pair, chosen by importance; the glows only show where each light is.",
    };

    /// <inheritdoc />
    public override bool UsesBloom => true;

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        this.time = time;
        orbit.Yaw = 0.3f + ((float)time * 0.08f);
        orbit.Apply(camera);
        for (int index = 0; index < points.Length; index++)
        {
            float angle = (index * MathF.Tau / 3f) + ((float)time * 0.6f);
            points[index].Position = new Vector3(MathF.Sin(angle) * 3.4f, 0.8f + (0.4f * index), MathF.Cos(angle) * 3.4f);
        }

        float sweep = MathF.Sin((float)time * 0.5f) * 3f;
        spot.Direction = new Vector3(sweep, 0f, 0f) - spot.Position;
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
            foreach (PointLight light in points) glows.Add(new Glow(light.Position, 0.7f, new Vector3(light.Color.R, light.Color.G, light.Color.B), 3f));
            glows.Add(new Glow(spot.Position, 0.9f, new Vector3(1f, 0.85f, 0.6f), 3f));
            glows.End();
        });
    }

    /// <inheritdoc />
    public override void AddStats(List<string> lines) => lines.Add("local lights shaded " + models.LastLocalLightCount + " (3 point lights + 1 spotlight)");

    /// <inheritdoc />
    public override void Dispose()
    {
        glows?.Dispose();
        models?.Dispose();
        ground?.Dispose();
    }

    /// <inheritdoc />
    protected override void Setup()
    {
        models = Gpu.CreateModelRenderer();
        glows = Gpu.CreateGlowLayer();
        ground = SceneKit.Ground(Gpu, 80f, SceneKit.Color(150, 150, 140));
        lighting = Demo.DuskLighting();
        spot = new SpotLight(new Vector3(0f, 6f, 2f), -Vector3.UnitY, new Color4(1f, 0.85f, 0.6f), 30f, 14f, 0.22f, 0.36f);
        lighting.LocalLights.AddRange(points);
        lighting.LocalLights.Add(spot);
        instances.Add(ground.CreateInstance());
        string[] animals = { "fox", "dog", "cat", "panda", "bunny" };
        for (int index = 0; index < animals.Length; index++)
        {
            Model model = Demo.Assets.Animal(animals[index]);
            float angle = (index * MathF.Tau / animals.Length) + 0.4f;
            ModelInstance instance = model.CreateInstance(SceneKit.Standing(model, new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle)) * 2f, 1f, angle));
            instance.Animation.Play("idle", AnimationLoopMode.Loop, 1f, index * 0.4f);
            instances.Add(instance);
        }

        foreach ((string name, float x, float z, float h) in new[] { ("tree", -5f, -3f, 3.2f), ("tree-tall", 4.5f, -4f, 3.8f), ("campfire-pit", 0f, 0f, 0.5f), ("barrel", 3.6f, 2.5f, 0.9f), ("rock-c", -3.5f, 3f, 0.7f) })
        {
            Model model = Demo.Assets.Prop(name);
            instances.Add(model.CreateInstance(SceneKit.Standing(model, new Vector3(x, 0f, z), h, x)));
        }
    }
}
