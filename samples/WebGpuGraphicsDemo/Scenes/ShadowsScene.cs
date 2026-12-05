using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// Shadows of the model renderer in three lightings that alternate: the sun's shadow from ONE map over the camp, the
/// sun's shadow in FOUR CASCADES out along a long field, and two SPOTLIGHTS casting shadows at night. Walking animals
/// show that casters cast in their current pose. Nothing else changes in the calls: shadows are switched on in the
/// SceneLighting.
/// </summary>
internal sealed class ShadowsScene : DemoScene
{
    private static readonly string[] ModeNames = { "sun, one 2048 map over the camp", "sun, 4 cascades out to 120 m", "night, two spotlights casting" };
    private readonly List<ModelInstance> instances = new List<ModelInstance>();
    private readonly List<ModelInstance> walkers = new List<ModelInstance>();
    private readonly Camera camera = new Camera { FieldOfView = 0.85f, NearPlane = 0.1f, FarPlane = 250f };
    private readonly SceneLighting[] lightings = new SceneLighting[3];
    private ModelRenderer models;
    private Model ground;
    private int? chosenMode;
    private int mode;

    /// <inheritdoc />
    public override string Key => "shadows";

    /// <inheritdoc />
    public override string Title => "Shadows: sun, cascades, spotlights";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "NOW: " + ModeNames[mode] + ". The three alternate every 3 s.",
        "One map: sharp near the camp, nothing beyond its region. Cascades: sharp near the camera AND present far off.",
        "Spotlights: each casting spot gets its own map; the walking foxes' legs cast in their current pose.",
    };

    /// <inheritdoc />
    public override string Controls => "M: next lighting";

    /// <inheritdoc />
    public override double[] DefaultStills => new[] { 1.0, 4.0, 7.0 };

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        mode = chosenMode ?? CycledMode(time, 3);
        float sway = MathF.Sin((float)time * 0.2f) * 0.25f;
        camera.Position = new Vector3(1.5f + sway, 2.6f, 9f);
        camera.Target = new Vector3(-0.5f, 0.4f, -6f);
        for (int index = 0; index < walkers.Count; index++)
        {
            float z = 4f - ((((float)time * 0.9f) + (index * 2.3f)) % 9f);
            walkers[index].World = Matrix4x4.CreateScale(0.7f) * Matrix4x4.CreateRotationY(MathF.PI) * Matrix4x4.CreateTranslation(-2.5f + (index * 1.6f), 0f, z);
        }

        Animate(instances, delta);
    }

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        DrawModelsAndSky(frame, models, camera, lightings[mode], renderer =>
        {
            foreach (ModelInstance instance in instances) renderer.Draw(instance);
        });
    }

    /// <inheritdoc />
    public override void AddStats(List<string> lines)
    {
        ModelRenderStats stats = models.FrameStats;
        lines.Add("shadow passes " + stats.ShadowPasses + "   shadow draw calls " + stats.ShadowDrawCalls + "   shadowed spotlights " + stats.ShadowedSpotlights + "   culled " + stats.CulledInstances);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        models?.Dispose();
        ground?.Dispose();
    }

    /// <inheritdoc />
    protected override void Setup()
    {
        models = Gpu.CreateModelRenderer();
        models.FrustumCulling = true;
        ground = SceneKit.Ground(Gpu, 400f, SceneKit.Color(118, 160, 90));
        instances.Add(ground.CreateInstance());

        // The camp near the camera ...
        foreach ((string name, float x, float z, float h) in new[] { ("chest", 0f, 0f, 0.8f), ("barrel", 2.4f, -1f, 0.9f), ("tree", -4f, -2f, 3.2f), ("tree-tall", 3.8f, -3.5f, 3.8f), ("campfire-pit", -1.6f, 2f, 0.5f), ("fence", 1f, 2.5f, 0.9f) })
        {
            Model model = Demo.Assets.Prop(name);
            instances.Add(model.CreateInstance(SceneKit.Standing(model, new Vector3(x, 0f, z), h, x)));
        }

        // ... and a long field of tree rows to the horizon (what the cascades are for).
        string[] trees = { "tree", "tree-tall", "tree-autumn" };
        for (int row = 0; row < 14; row++)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                Model model = Demo.Assets.Prop(trees[(row + side + 2) % 3]);
                instances.Add(model.CreateInstance(SceneKit.Standing(model, new Vector3(side * (6f + (row % 2)), 0f, -8f - (row * 7.5f)), 3.4f, row)));
            }
        }

        Model fox = Demo.Assets.Animal("fox");
        for (int index = 0; index < 4; index++)
        {
            ModelInstance walker = fox.CreateInstance();
            walker.Animation.Play("walk", AnimationLoopMode.Loop, 1f, index * 0.2f);
            walkers.Add(walker);
            instances.Add(walker);
        }

        SceneLighting oneMap = Demo.DayLighting();
        oneMap.SunShadows = SunShadowSettings.Covering(new Vector3(-12f, -1f, -12f), new Vector3(12f, 8f, 12f));
        SceneLighting cascades = Demo.DayLighting();
        cascades.SunShadows = SunShadowSettings.Covering(new Vector3(-30f, -1f, -130f), new Vector3(30f, 10f, 15f)).WithCascades(4, 120f);
        SceneLighting night = Demo.DuskLighting();
        night.LightIntensity = 0.05f;
        night.EnvironmentIntensity = 0.35f;
        night.LocalLights.Add(new SpotLight(new Vector3(-3f, 5f, 4f), new Vector3(2.5f, -5f, -4f), new Color4(1f, 0.8f, 0.55f), 40f, 18f, 0.3f, 0.5f) { CastsShadows = true });
        night.LocalLights.Add(new SpotLight(new Vector3(4f, 4.5f, 1f), new Vector3(-3.5f, -4.5f, -2f), new Color4(0.55f, 0.7f, 1f), 30f, 16f, 0.3f, 0.5f) { CastsShadows = true });
        lightings[0] = oneMap;
        lightings[1] = cascades;
        lightings[2] = night;
    }

    /// <inheritdoc />
    protected override void OnKey(char key)
    {
        if (key == 'm') chosenMode = (mode + 1) % 3;
    }
}
