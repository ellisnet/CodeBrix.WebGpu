using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using CodeBrix.WebGpu.Graphics.Text;
using CodeBrix.WebGpu.Native;
using WebGpuGraphicsDemo.Hud;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// Multisampling: the same scene rendered twice per frame - into the renderer's 4-sample HDR target and into a
/// 1-sample target of the scene's own - and tone mapped side by side: the left half from 1 sample, the right half
/// (a scissor rectangle on the same pass) from 4. The model renderer, the sky and the tone mapper key their pipelines
/// by the target's sample count, so the same renderer draws into both.
/// </summary>
internal sealed class AntialiasingScene : DemoScene
{
    private readonly List<ModelInstance> instances = new List<ModelInstance>();
    private readonly Camera camera = new Camera { FieldOfView = 0.75f, NearPlane = 0.1f, FarPlane = 200f };
    private readonly OrbitCamera orbit = new OrbitCamera { Target = new Vector3(0f, 0.9f, 0f), Distance = 8.5f, Pitch = 0.28f };
    private ModelRenderer models;
    private Model ground;
    private SceneLighting lighting;
    private HeadlessRenderTarget single;

    /// <inheritdoc />
    public override string Key => "antialiasing";

    /// <inheritdoc />
    public override string Title => "Multisampling: 1 or 4 samples";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "Left half: 1 sample per pixel. Right half: 4 samples (4x MSAA). The same scene, rendered twice.",
        "Look at the fence rails, the trunks and the far edges: staircases on the left, smooth on the right.",
        "Only geometric edges change; textures and shading stay the same.",
    };

    /// <inheritdoc />
    public override int SampleCount => 4;

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        orbit.Yaw = 0.55f + ((float)time * 0.1f);
        orbit.Apply(camera);
    }

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        if (single == null || single.Width != frame.Width || single.Height != frame.Height)
        {
            single?.Dispose();
            single = Gpu.CreateHeadlessTarget(frame.Width, frame.Height, TextureFormat.RGBA16Float, withDepth: true, TextureFormat.Depth32Float);
        }

        DrawModelsAndSky(frame, models, camera, lighting, DrawAll);
        RenderPassOptions options = new RenderPassOptions { Timestamps = Demo.Timer.Pass("scene 1 sample"), Label = "scene 1 sample" };
        using RenderPass pass = frame.Frame.BeginRenderPass(single.View, Color4.Black, 1f, in options);
        models.Begin(pass, camera, lighting);
        DrawAll(models);
        models.EndOpaque();
        Demo.Sky.Draw(pass, camera, lighting);
        models.EndBlended();
    }

    /// <inheritdoc />
    public override void Compose(RenderPass pass, SceneFrame frame)
    {
        Demo.ToneMapper.Apply(pass, single.Color);
        int half = frame.Width / 2;
        pass.SetScissorRect(half, 0, frame.Width - half, frame.Height);
        Demo.ToneMapper.Apply(pass, frame.Hdr.Color);
    }

    /// <inheritdoc />
    public override void DrawOverlay(SpriteBatch batch, HudText text, SceneFrame frame)
    {
        float half = frame.Width / 2f;
        float s = DemoHud.Scale(frame.Height);
        batch.DrawLine(new Vector2(half, 0), new Vector2(half, frame.Height), Color4.White.WithAlpha(0.8f), 2f);
        float y = MathF.Round(frame.Height * 0.6f);
        float size = MathF.Round(18 * s);
        TextQuads left = text.Layout(text.Bold, "1 sample", size);
        text.DrawShadowed(text.Bold, "1 sample", size, new Vector2(half - left.Metrics.Width - (16 * s), y), Color4.White);
        text.DrawShadowed(text.Bold, "4 samples", size, new Vector2(half + (16 * s), y), Color4.White);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        single?.Dispose();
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
        Model fence = Demo.Assets.Prop("fence");
        for (int index = -7; index <= 7; index++)
        {
            // Two fence lines at slight angles to the view: their rails make long, nearly horizontal edges.
            instances.Add(fence.CreateInstance(SceneKit.Standing(fence, new Vector3(index * 0.98f, 0f, -1.6f + (index * 0.12f)), 0.9f, 0.12f)));
            instances.Add(fence.CreateInstance(SceneKit.Standing(fence, new Vector3(index * 0.98f, 0f, 3.2f - (index * 0.2f)), 0.9f, -0.2f)));
        }

        (string Name, float X, float Z, float Height)[] props =
        {
            ("tree-tall", -4.5f, -5f, 3.6f), ("tree", 3.5f, -6f, 3f), ("tree-autumn", 6.5f, -3f, 3.2f), ("tree", -7f, -2f, 2.8f),
            ("barrel", 1.2f, 0.8f, 0.8f), ("chest", -1.5f, 1f, 0.7f), ("rock-b", 2.6f, 2f, 0.6f),
        };
        foreach ((string name, float x, float z, float height) in props)
        {
            Model model = Demo.Assets.Prop(name);
            instances.Add(model.CreateInstance(SceneKit.Standing(model, new Vector3(x, 0f, z), height, x)));
        }

        Model fox = Demo.Assets.Animal("fox");
        instances.Add(fox.CreateInstance(SceneKit.Standing(fox, new Vector3(-0.2f, 0f, 1.6f), 0.9f, 0.4f)));
    }

    private void DrawAll(ModelRenderer renderer)
    {
        foreach (ModelInstance instance in instances) renderer.Draw(instance);
    }
}
