using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using CodeBrix.WebGpu.Graphics.Text;
using WebGpuGraphicsDemo.Hud;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// Picking and the orbit controller. The controller takes plain values the host turns its events into: a drag's
/// pixels (orbit, or pan with the right button or Shift), the wheel's amount, the view's height. A click casts
/// camera.ScreenToRay through the pixel and Ray.NearestBoxHit over the instances' boxes picks the nearest; the picked
/// one is tinted and named, and F frames it (OrbitController.FrameBox). Without input the scene plays a script: the
/// auto-orbit, a pick at 1.5 s, a drag at 2.5 s and framing at 4 s.
/// </summary>
internal sealed class PickingScene : DemoScene
{
    private readonly List<ModelInstance> instances = new List<ModelInstance>();
    private readonly List<(ModelInstance Instance, string Name)> pickable = new List<(ModelInstance, string)>();
    private readonly Camera camera = new Camera { FieldOfView = 0.8f, NearPlane = 0.1f, FarPlane = 200f };
    private readonly OrbitController orbit = new OrbitController(new OrbitCamera { Target = new Vector3(0f, 0.6f, 0f), Distance = 11f, Pitch = 0.45f });
    private ModelRenderer models;
    private Model ground;
    private SceneLighting lighting;
    private int picked = -1;
    private float? pickDistance;
    private Vector2 pressAt;
    private bool dragged;
    private double lastTime;
    private int width = 960;
    private int height = 540;

    /// <inheritdoc />
    public override string Key => "picking";

    /// <inheritdoc />
    public override string Title => "Picking and the orbit controller";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "Click an animal or a prop: a ray through the pixel picks the nearest box; it is tinted and named.",
        "The camera orbits by itself until the first drag. Labels follow each animal (WorldToScreenPoint).",
        "Without input: a scripted pick at 1.5 s, a drag at 2.5 s, FrameBox on the pick at 4 s.",
    };

    /// <inheritdoc />
    public override string Controls => "Left drag: orbit   right drag / Shift: pan   wheel: zoom   click: pick   F: frame the pick";

    /// <inheritdoc />
    public override double[] DefaultStills => new[] { 1.0, 2.0, 3.5, 5.0 };

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        if (!HasUserInput) Script(time);
        lastTime = time;
        orbit.Update((float)delta);
        orbit.SetViewport(camera, height);
        orbit.Apply(camera);
        Animate(instances, delta);
    }

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        width = frame.Width;
        height = frame.Height;
        for (int index = 0; index < pickable.Count; index++) pickable[index].Instance.Tint = index == picked ? new Vector3(1.6f, 0.55f, 0.35f) : Vector3.One;
        DrawModelsAndSky(frame, models, camera, lighting, renderer =>
        {
            foreach (ModelInstance instance in instances) renderer.Draw(instance);
        });
    }

    /// <inheritdoc />
    public override void DrawOverlay(SpriteBatch batch, HudText text, SceneFrame frame)
    {
        float s = DemoHud.Scale(frame.Height);
        for (int index = 0; index < pickable.Count; index++)
        {
            (ModelInstance instance, string name) = pickable[index];
            Vector3 top = Vector3.Transform(new Vector3(instance.Model.BoundsCenter.X, instance.Model.BoundsMax.Y, instance.Model.BoundsCenter.Z), instance.World);
            ScreenPoint point = camera.WorldToScreenPoint(top + new Vector3(0f, 0.15f, 0f), frame.Width, frame.Height);
            if (!point.InView) continue;
            bool isPicked = index == picked;
            string label = isPicked ? name + string.Format(CultureInfo.InvariantCulture, "  (picked, {0:0.0} m)", pickDistance ?? 0) : name;
            float size = MathF.Round((isPicked ? 16 : 13) * s);
            TextQuads quads = text.Layout(text.Bold, label, size);
            text.DrawShadowed(text.Bold, label, size, new Vector2(point.X - (quads.Metrics.Width / 2f), point.Y - quads.Metrics.Height), isPicked ? DemoHud.Accent : Color4.White);
        }
    }

    /// <inheritdoc />
    public override void AddStats(List<string> lines)
    {
        lines.Add(string.Format(CultureInfo.InvariantCulture, "orbit yaw {0:0.00}  pitch {1:0.00}  distance {2:0.0}   auto-orbit {3}   picked {4}",
            orbit.Orbit.Yaw, orbit.Orbit.Pitch, orbit.Orbit.Distance, orbit.IsAutoOrbiting ? "on" : "off", picked >= 0 ? pickable[picked].Name : "nothing"));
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
        ground = SceneKit.Ground(Gpu, 80f, SceneKit.Color(110, 168, 84));
        lighting = Demo.DayLighting();
        instances.Add(ground.CreateInstance());
        string[] animals = { "fox", "dog", "cat", "panda", "bunny", "pig" };
        for (int index = 0; index < animals.Length; index++)
        {
            Model model = Demo.Assets.Animal(animals[index]);
            float angle = index * MathF.Tau / animals.Length;
            ModelInstance instance = model.CreateInstance(SceneKit.Standing(model, new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle)) * 3.2f, 1f, angle + MathF.PI));
            instance.Animation.Play(index % 2 == 0 ? "idle" : "dance", AnimationLoopMode.Loop, 1f, index * 0.3f);
            instances.Add(instance);
            pickable.Add((instance, animals[index]));
        }

        foreach ((string name, float x, float z, float h) in new[] { ("chest", 0f, 0f, 0.8f), ("barrel", 5.5f, -1f, 0.9f), ("tree", -6f, -4f, 3.2f), ("rock-a", 4f, 4.5f, 0.8f) })
        {
            Model model = Demo.Assets.Prop(name);
            ModelInstance instance = model.CreateInstance(SceneKit.Standing(model, new Vector3(x, 0f, z), h, x));
            instances.Add(instance);
            pickable.Add((instance, name));
        }
    }

    /// <inheritdoc />
    protected override void OnPointerDown(int button, Vector2 position, bool shift)
    {
        pressAt = position;
        dragged = false;
    }

    /// <inheritdoc />
    protected override void OnPointerMove(Vector2 position, Vector2 delta, int buttons, bool shift)
    {
        if (buttons == 0) return;
        if (Vector2.Distance(position, pressAt) > 4f) dragged = true;
        orbit.DragBy(delta, (buttons & 6) != 0 || shift ? OrbitDragMode.Pan : OrbitDragMode.Orbit);
    }

    /// <inheritdoc />
    protected override void OnPointerUp(int button, Vector2 position)
    {
        if (button == 1 && !dragged) Pick(position);
    }

    /// <inheritdoc />
    protected override void OnWheel(float amount) => orbit.Wheel(amount);

    /// <inheritdoc />
    protected override void OnKey(char key)
    {
        if (key == 'f') FramePick();
    }

    private void Pick(Vector2 pixel)
    {
        Ray ray = camera.ScreenToRay(pixel.X, pixel.Y, width, height);
        List<(Vector3 Min, Vector3 Max, Matrix4x4 Transform)> boxes = new List<(Vector3, Vector3, Matrix4x4)>();
        foreach ((ModelInstance instance, string _) in pickable) boxes.Add((instance.Model.BoundsMin, instance.Model.BoundsMax, instance.World));
        (int Index, float Distance)? hit = ray.NearestBoxHit(boxes);
        picked = hit?.Index ?? -1;
        pickDistance = hit?.Distance;
    }

    private void FramePick()
    {
        if (picked < 0) return;
        ModelInstance instance = pickable[picked].Instance;
        Vector3 min = new Vector3(float.MaxValue);
        Vector3 max = new Vector3(float.MinValue);
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 local = new Vector3((corner & 1) == 0 ? instance.Model.CullingBoundsMin.X : instance.Model.CullingBoundsMax.X, (corner & 2) == 0 ? instance.Model.CullingBoundsMin.Y : instance.Model.CullingBoundsMax.Y, (corner & 4) == 0 ? instance.Model.CullingBoundsMin.Z : instance.Model.CullingBoundsMax.Z);
            Vector3 world = Vector3.Transform(local, instance.World);
            min = Vector3.Min(min, world);
            max = Vector3.Max(max, world);
        }

        orbit.FrameBox(min, max, camera, width / (float)height);
    }

    /// <summary>The script played until the user does anything: everything happens at fixed scene times.</summary>
    private void Script(double time)
    {
        bool Crossed(double at) => lastTime < at && time >= at;
        if (Crossed(1.5))
        {
            // Click on the dog where it is on the screen at this moment.
            ModelInstance dog = pickable[1].Instance;
            ScreenPoint point = camera.WorldToScreenPoint(Vector3.Transform(dog.Model.BoundsCenter, dog.World), width, height);
            Pick(new Vector2(point.X, point.Y));
        }

        if (time >= 2.5 && time < 3.3) orbit.DragBy(new Vector2(-4f, 0.6f));
        if (Crossed(4.0)) FramePick();
    }
}
