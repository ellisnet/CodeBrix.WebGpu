using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes.Compositing;

/// <summary>
/// The 3D picture the three compositing scenes put a CodeBrix.Imaging.Drawing animation over: animals walking round a
/// camp fire under the day sky, the camera orbiting slowly. Each scene adds its own route.
/// </summary>
internal abstract class CompositeSceneBase : DemoScene
{
    private readonly List<ModelInstance> walkers = new List<ModelInstance>();
    private Model ground;

    /// <summary>The models of the 3D picture.</summary>
    protected List<ModelInstance> Instances { get; } = new List<ModelInstance>();

    /// <summary>The camera.</summary>
    protected Camera Camera { get; } = new Camera { FieldOfView = 0.8f, NearPlane = 0.1f, FarPlane = 200f };

    /// <summary>The model renderer.</summary>
    protected ModelRenderer Models { get; private set; }

    /// <summary>The lighting.</summary>
    protected SceneLighting Lighting { get; private set; }

    /// <inheritdoc />
    public override double[] DefaultStills => new[] { 0.5, 1.5, 3.0, 5.2 };

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        OrbitCamera orbit = new OrbitCamera { Target = new Vector3(0f, 0.8f, 0f), Distance = 9.5f, Pitch = 0.32f, Yaw = 0.4f + ((float)time * 0.1f) };
        orbit.Apply(Camera);
        for (int index = 0; index < walkers.Count; index++)
        {
            float angle = (index * MathF.Tau / walkers.Count) + ((float)time * 0.3f);
            walkers[index].World = SceneKit.Standing(walkers[index].Model, new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle)) * 2.8f, 0.9f, angle + (MathF.PI / 2f));
        }

        Animate(Instances, delta);
    }

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        DrawModelsAndSky(frame, Models, Camera, Lighting, renderer =>
        {
            foreach (ModelInstance instance in Instances) renderer.Draw(instance);
        });
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        Models?.Dispose();
        ground?.Dispose();
    }

    /// <summary>Builds the 3D picture; call first in Setup.</summary>
    protected void CreateBackdrop()
    {
        Models = Gpu.CreateModelRenderer();
        Lighting = Demo.DayLighting();
        ground = SceneKit.Ground(Gpu, 80f, SceneKit.Color(110, 168, 84));
        Instances.Add(ground.CreateInstance());
        Model fire = Demo.Assets.Prop("campfire-pit");
        Instances.Add(fire.CreateInstance(SceneKit.Standing(fire, Vector3.Zero, 0.5f, 0f)));
        foreach ((string name, float x, float z, float h) in new[] { ("tree", -5f, -4f, 3.4f), ("tree-tall", 5.2f, -4.5f, 4f), ("tree-autumn", -6f, 3f, 3.2f), ("rock-a", 4f, 3f, 0.8f) })
        {
            Model model = Demo.Assets.Prop(name);
            Instances.Add(model.CreateInstance(SceneKit.Standing(model, new Vector3(x, 0f, z), h, x)));
        }

        foreach (string name in new[] { "fox", "dog", "cat", "panda" })
        {
            ModelInstance walker = Demo.Assets.Animal(name).CreateInstance();
            walker.Animation.Play("walk", AnimationLoopMode.Loop, 1f, walkers.Count * 0.2f);
            walkers.Add(walker);
            Instances.Add(walker);
        }
    }
}
