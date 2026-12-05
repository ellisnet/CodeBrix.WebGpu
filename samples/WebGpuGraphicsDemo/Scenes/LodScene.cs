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
/// Level of detail: two rows of objects, each a LodInstance with three levels - the fox as loaded (near), the fox
/// tinted green (middle), a rock tinted blue standing in for a far, simpler model - and a cut-off. The camera dollies
/// back and forth, so objects cross the fade bands: both levels are drawn there through complementary 8 x 8 dither
/// patterns, so one dissolves into the next and nothing pops. Each object's state is written under it.
/// </summary>
internal sealed class LodScene : DemoScene
{
    private readonly List<LodInstance> objects = new List<LodInstance>();
    private readonly List<ModelInstance> animated = new List<ModelInstance>();
    private readonly Camera camera = new Camera { FieldOfView = 0.75f, NearPlane = 0.1f, FarPlane = 200f };
    private ModelRenderer models;
    private Model ground;
    private ModelInstance groundInstance;
    private SceneLighting lighting;

    /// <inheritdoc />
    public override string Key => "lod";

    /// <inheritdoc />
    public override string Title => "Level of detail";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "Three levels per object: the fox as loaded (to 10 m), the fox tinted green (to 20 m), a blue rock (to 32 m), then nothing.",
        "The camera moves back and forth: watch objects dissolve from one level to the next (25 % fade bands) - nothing pops.",
        "The text under each object is its LodState (the level, or the fade and its progress).",
    };

    /// <inheritdoc />
    public override double[] DefaultStills => new[] { 1.0, 3.0, 5.0 };

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        float z = 5f + (12f * (0.5f - (0.5f * MathF.Cos((float)time * 0.45f))));
        camera.Position = new Vector3(0f, 2.6f, z);
        camera.Target = new Vector3(0f, 0.5f, z - 10f);

        // Only the levels shown at the last choice are animated.
        animated.Clear();
        foreach (LodInstance lod in objects)
        {
            foreach (LodLevel level in lod.GetShownLevels()) animated.AddRange(level.Instances);
        }

        Animate(animated, delta);
    }

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        DrawModelsAndSky(frame, models, camera, lighting, renderer =>
        {
            renderer.Draw(groundInstance);
            foreach (LodInstance lod in objects) renderer.DrawLod(lod);
        });
    }

    /// <inheritdoc />
    public override void DrawOverlay(SpriteBatch batch, HudText text, SceneFrame frame)
    {
        float size = MathF.Round(12 * DemoHud.Scale(frame.Height));
        foreach (LodInstance lod in objects)
        {
            ScreenPoint point = camera.WorldToScreenPoint(lod.Position + new Vector3(0f, -0.15f, 0.6f), frame.Width, frame.Height);
            if (!point.InView) continue;
            LodState state = lod.State;
            string label = state.Kind == LodStateKind.Fading
                ? string.Format(CultureInfo.InvariantCulture, "{0} -> {1} {2:0%}", state.Level, state.NextLevel < 0 ? "off" : state.NextLevel.ToString(CultureInfo.InvariantCulture), state.Progress)
                : state.Kind == LodStateKind.Level ? "level " + state.Level : null;
            if (label == null) continue;
            TextQuads quads = text.Layout(text.Regular, label, size);
            text.DrawShadowed(text.Regular, label, size, new Vector2(point.X - (quads.Metrics.Width / 2f), point.Y), Color4.White);
        }
    }

    /// <inheritdoc />
    public override void AddStats(List<string> lines)
    {
        ModelRenderStats stats = models.FrameStats;
        lines.Add(string.Format(CultureInfo.InvariantCulture, "camera z {0:0.0}   objects fading {1}   culled {2}   draw calls {3}", camera.Position.Z, stats.FadingLods, stats.CulledLods, stats.DrawCalls));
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
        ground = SceneKit.Ground(Gpu, 120f, SceneKit.Color(118, 160, 90));
        groundInstance = ground.CreateInstance();
        lighting = Demo.DayLighting();
        Model fox = Demo.Assets.Animal("fox");
        Model rock = Demo.Assets.Prop("rock-b");
        for (int index = 0; index < 12; index++)
        {
            float x = (index % 2 == 0 ? -2.2f : 2.2f) + ((index % 4) < 2 ? 0f : 0.7f);
            float z = 2f - (index * 2.6f);
            ModelInstance near = fox.CreateInstance(SceneKit.Standing(fox, Vector3.Zero, 1f, 0.6f));
            near.Animation.Play("walk", AnimationLoopMode.Loop, 1f, index * 0.2f);
            ModelInstance middle = fox.CreateInstance(SceneKit.Standing(fox, Vector3.Zero, 1f, 0.6f));
            middle.Tint = new Vector3(0.55f, 1f, 0.55f);
            middle.Animation.Play("walk", AnimationLoopMode.Loop, 1f, index * 0.2f);
            ModelInstance far = rock.CreateInstance(SceneKit.Standing(rock, Vector3.Zero, 0.9f, index));
            far.Tint = new Vector3(0.4f, 0.55f, 1.3f);
            LodInstance lod = new LodInstance(Matrix4x4.CreateTranslation(x, 0f, z), new[]
            {
                new LodLevel(near, 10f),
                new LodLevel(middle, 20f),
                new LodLevel(far, 32f),
            });
            lod.FadeBand = 0.25f;
            objects.Add(lod);
        }
    }
}
