using System;
using System.Collections.Generic;
using System.Drawing;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using WebGpuGraphicsDemo.Hud;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// Frustum culling: a field of 576 trees, rocks and barrels with walking foxes among them; the camera stands inside
/// and turns, so most of the field is outside the view at any moment. With ModelRenderer.FrustumCulling on, those
/// instances are left out before anything is uploaded - the picture is the same, only the counts fall. The map
/// (bottom right) is the field from above: each instance tested with CullVolume.FromCamera against its model's
/// culling bounds - red outside the view.
/// </summary>
internal sealed class CullingScene : DemoScene
{
    private const int Side = 24;
    private const float Spacing = 3f;
    private readonly List<ModelInstance> instances = new List<ModelInstance>();
    private readonly List<ModelInstance> foxes = new List<ModelInstance>();
    private readonly Camera camera = new Camera { FieldOfView = 0.9f, NearPlane = 0.1f, FarPlane = 120f };
    private ModelRenderer models;
    private Model ground;
    private SceneLighting lighting;
    private bool? chosen;
    private bool culling;
    private double time;

    /// <inheritdoc />
    public override string Key => "culling";

    /// <inheritdoc />
    public override string Title => "Frustum culling";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "576 props and 12 walking foxes; the camera stands in the middle of the field and turns.",
        "Culling on or off gives the SAME picture: only the counts change (bottom left). It alternates every 3 s.",
        "The map: the field from above, red = outside the view (CullVolume.FromCamera vs CullingBoundsMin/Max).",
    };

    /// <inheritdoc />
    public override string Controls => "C: culling on / off";

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        this.time = time;
        culling = chosen ?? CycledMode(time, 2) == 0;
        float yaw = (float)time * 0.35f;
        camera.Position = new Vector3(0f, 2.2f, 0f);
        camera.Target = camera.Position + new Vector3(MathF.Sin(yaw), -0.12f, -MathF.Cos(yaw));
        for (int index = 0; index < foxes.Count; index++)
        {
            float angle = (index * MathF.Tau / foxes.Count) + ((float)time * 0.15f);
            Vector3 at = new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle)) * (8f + (index % 3 * 7f));
            foxes[index].World = Matrix4x4.CreateScale(0.6f) * Matrix4x4.CreateRotationY(angle + (MathF.PI / 2f)) * Matrix4x4.CreateTranslation(at);
        }

        Animate(foxes, delta);
    }

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        models.FrustumCulling = culling;
        DrawModelsAndSky(frame, models, camera, lighting, renderer =>
        {
            foreach (ModelInstance instance in instances) renderer.Draw(instance);
        });
    }

    /// <inheritdoc />
    public override void DrawOverlay(SpriteBatch batch, HudText text, SceneFrame frame)
    {
        float s = DemoHud.Scale(frame.Height);
        float size = MathF.Round(190 * s);
        RectangleF map = new RectangleF(frame.Width - size - (12 * s), frame.Height - size - (12 * s), size, size);
        batch.FillRectangle(map, DemoHud.Panel);
        float half = Side * Spacing / 2f;
        Vector2 Map(Vector3 world) => new Vector2(map.Left + ((world.X + half) / (2 * half) * map.Width), map.Top + ((world.Z + half) / (2 * half) * map.Height));
        CullVolume view = CullVolume.FromCamera(camera, frame.Aspect);
        foreach (ModelInstance instance in instances)
        {
            if (instance.Model == ground) continue;
            bool inView = view.IntersectsTransformedBox(instance.Model.CullingBoundsMin, instance.Model.CullingBoundsMax, instance.World);
            batch.FillCircle(Map(instance.World.Translation), 1.6f * s, inView ? new Color4(0.85f, 0.95f, 0.8f, 1f) : new Color4(1f, 0.25f, 0.2f, 1f));
        }

        Vector2 eye = Map(camera.Position);
        float yaw = (float)time * 0.35f;
        for (int side = -1; side <= 1; side += 2)
        {
            float edge = yaw + (side * MathF.Atan(MathF.Tan(camera.FieldOfView / 2f) * frame.Aspect));
            batch.DrawLine(eye, eye + (new Vector2(MathF.Sin(edge), -MathF.Cos(edge)) * size * 0.45f), DemoHud.Accent, 1.5f);
        }

        batch.FillCircle(eye, 4f * s, Color4.White);
        text.DrawShadowed(text.Regular, "from above", MathF.Round(12 * s), new Vector2(map.Left + (6 * s), map.Top + (4 * s)), DemoHud.Dim);
    }

    /// <inheritdoc />
    public override void AddStats(List<string> lines)
    {
        ModelRenderStats stats = models.FrameStats;
        lines.Add("FrustumCulling " + (culling ? "ON" : "off") + "   instances drawn " + stats.Instances + "   culled " + stats.CulledInstances + "   draw calls " + stats.DrawCalls);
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
        ground = SceneKit.Ground(Gpu, 160f, SceneKit.Color(104, 150, 80));
        lighting = Demo.DayLighting();
        instances.Add(ground.CreateInstance());
        string[] kinds = { "tree", "tree-tall", "rock-a", "tree-autumn", "barrel", "rock-b" };
        float[] heights = { 3f, 3.6f, 0.9f, 3.2f, 0.9f, 0.8f };
        Random random = new Random(11);
        for (int row = 0; row < Side; row++)
        {
            for (int column = 0; column < Side; column++)
            {
                Vector3 at = new Vector3((column - ((Side - 1) / 2f)) * Spacing, 0f, (row - ((Side - 1) / 2f)) * Spacing);
                if (at.LengthSquared() < 4f) continue;
                at += new Vector3((float)(random.NextDouble() - 0.5) * 1.6f, 0f, (float)(random.NextDouble() - 0.5) * 1.6f);
                int kind = random.Next(kinds.Length);
                Model model = Demo.Assets.Prop(kinds[kind]);
                instances.Add(model.CreateInstance(SceneKit.Standing(model, at, heights[kind] * (0.8f + (0.4f * (float)random.NextDouble())), (float)(random.NextDouble() * MathF.Tau))));
            }
        }

        Model fox = Demo.Assets.Animal("fox");
        for (int index = 0; index < 12; index++)
        {
            ModelInstance instance = fox.CreateInstance();
            instance.Animation.Play("walk", AnimationLoopMode.Loop, 1f, index * 0.11f);
            foxes.Add(instance);
            instances.Add(instance);
        }
    }

    /// <inheritdoc />
    protected override void OnKey(char key)
    {
        if (key == 'c') chosen = !culling;
    }
}
