using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Numerics;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Opt-in renders for a visual check of level of detail, bloom, the glow layer, GPU particles and the frame timer's
/// summary line (set CODEBRIX_WEBGPU_RENDER_OUTPUT to a folder). HDR, 4 samples, Khronos PBR Neutral tone mapping.
/// </summary>
public class EffectsGalleryTests : IClassFixture<FeatureGpuFixture>
{
    private const int W = 640;
    private const int H = 400;
    private readonly FeatureGpuFixture gpu;

    public EffectsGalleryTests(FeatureGpuFixture fixture)
    {
        gpu = fixture;
    }

    private static string Asset(string set, string file) => Path.Combine(AppContext.BaseDirectory, "Assets", set, file);

    private static Matrix4x4 Standing(Model model, Vector3 at, float height, float yaw)
    {
        Vector3 extent = model.BoundsMax - model.BoundsMin;
        float scale = height / MathF.Max(extent.Y, 1e-3f);
        Vector3 foot = new Vector3(model.BoundsCenter.X, model.BoundsMin.Y, model.BoundsCenter.Z);
        return Matrix4x4.CreateTranslation(-foot) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(at);
    }

    private Model Plain(string name, Vector4 color, TestGltf.Geometry geometry, bool unlit = false)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, name, color, 0f, 0.8f);
        if (unlit)
        {
            Gltf.Toolkit.WithUnlit(material);
            Gltf.Toolkit.WithChannelColor(material, "BaseColor", color);
        }

        TestGltf.AddMesh(root, name, material, geometry);
        return TestGltf.Load(gpu.Context, root, name);
    }

    [Fact]
    public void renders_lod_bloom_glows_and_particles_for_a_visual_check()
    {
        //Arrange
        string folder = Environment.GetEnvironmentVariable("CODEBRIX_WEBGPU_RENDER_OUTPUT");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(folder), "Opt-in: set CODEBRIX_WEBGPU_RENDER_OUTPUT to a folder to receive renders of level of detail, bloom, glows and particles.");
        gpu.RequireDevice();
        Directory.CreateDirectory(folder);
        GraphicsContext context = gpu.Context;
        using Model archer = context.LoadModel(Asset("kenney-mini-forest", "character-archer.glb"));
        using Model tree = context.LoadModel(Asset("kenney-mini-forest", "tree.glb"));
        using Model floor = Plain("floor", new Vector4(0.45f, 0.47f, 0.5f, 1f), TestGltf.Quad(120f));
        using Model bulb = Plain("bulb", new Vector4(1f, 0.9f, 0.7f, 1f), TestGltf.Sphere(0.12f, 16, 8), unlit: true);
        using ModelRenderer models = context.CreateModelRenderer();
        using SkyboxRenderer sky = context.CreateSkyboxRenderer();
        using ToneMapper toneMapper = context.CreateToneMapper();
        using BloomRenderer bloom = context.CreateBloomRenderer();
        using GlowLayer glows = context.CreateGlowLayer();
        using SpriteBatch sprites = context.CreateSpriteBatch();
        toneMapper.Operator = ToneMapOperator.KhronosPbrNeutral;
        ModelInstance ground = floor.CreateInstance(Matrix4x4.CreateRotationX(-MathF.PI / 2f));

        void Render(string name, Camera camera, SceneLighting lighting, Action<RenderPass> scene, Action<RenderPass> effects = null, Action<GraphicsFrame> outside = null, bool bloomed = false, int samples = 4, Action<HeadlessRenderTarget> crop = null, FrameTimer timer = null)
        {
            using HeadlessRenderTarget hdr = context.CreateHeadlessTargetWithSamples(W, H, samples, TextureFormat.RGBA16Float);
            using HeadlessRenderTarget final = context.CreateHeadlessTarget(W, H, TextureFormat.RGBA8UnormSrgb, false);
            using (GraphicsFrame frame = context.BeginFrame())
            {
                outside?.Invoke(frame);
                RenderPassOptions options = new RenderPassOptions { Timestamps = timer != null ? timer.Pass("scene") : default };
                using (RenderPass pass = frame.BeginRenderPass(hdr.View, Color4.Black, 1f, in options))
                {
                    models.Begin(pass, camera, lighting);
                    models.Draw(ground);
                    scene(pass);
                    models.EndOpaque();
                    sky.Draw(pass, camera, lighting);
                    effects?.Invoke(pass);
                    models.EndBlended();
                }

                if (bloomed) bloom.Apply(frame, hdr.Color);
                toneMapper.Apply(frame, hdr.Color, final.View);
                timer?.SetCount("draw calls", models.LastDrawCallCount);
                timer?.SetCount("glows", glows.LastGlowCount);
                timer?.EndFrame(frame);
                frame.Submit();
            }

            context.TakeErrors().Should().BeEmpty();
            if (name != null) final.SaveAsPng(Path.Combine(folder, name));
            crop?.Invoke(final);
        }

        void Crop(HeadlessRenderTarget source, RectangleF region, string name)
        {
            using HeadlessRenderTarget zoom = context.CreateHeadlessTarget(W, H, TextureFormat.RGBA8UnormSrgb, false);
            sprites.UseNearestFiltering = true;
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(zoom.View, Color4.Black))
                {
                    sprites.Begin(pass);
                    sprites.Draw(source.Color, new RectangleF(0, 0, W, H), region, Color4.White);
                    sprites.End();
                }

                frame.Submit();
            }

            sprites.UseNearestFiltering = false;
            zoom.SaveAsPng(Path.Combine(folder, name));
        }

        SceneLighting Day() => new SceneLighting { LightDirection = Vector3.Normalize(new Vector3(-0.6f, -1f, -0.45f)), LightIntensity = 2.2f, EnvironmentIntensity = 0.6f };
        SceneLighting Dusk() => new SceneLighting { LightDirection = Vector3.Normalize(new Vector3(0.5f, -0.4f, -0.6f)), LightColor = new Color4(1f, 0.6f, 0.4f), LightIntensity = 0.5f, EnvironmentIntensity = 0.12f };

        // LOD - a row of archers receding from the camera; level 0 as loaded, level 1 tinted green, level 2 tinted blue, a
        // cut-off at 34 m; fade bands of 20 %, so some of the row are caught mid-fade.
        LodInstance Archer(Matrix4x4 world, Vector3 tint1, Vector3 tint2)
        {
            Matrix4x4 local = Standing(archer, Vector3.Zero, 1.6f, 0.3f);
            ModelInstance level0 = archer.CreateInstance(local);
            ModelInstance level1 = archer.CreateInstance(local);
            level1.Tint = tint1;
            ModelInstance level2 = archer.CreateInstance(local);
            level2.Tint = tint2;
            return new LodInstance(world, new[] { new LodLevel(level0, 9f), new LodLevel(level1, 18f), new LodLevel(level2, 34f) }) { FadeBand = 0.2f };
        }

        List<LodInstance> row = new List<LodInstance>();
        for (int index = 0; index < 12; index++) row.Add(Archer(Matrix4x4.CreateTranslation((index % 2 == 0 ? -1f : 1f) * 1.2f, 0f, 2f - (index * 3.2f)), new Vector3(0.35f, 1f, 0.35f), new Vector3(0.35f, 0.45f, 1f)));
        Camera rowCamera = new Camera { Position = new Vector3(0f, 2.2f, 6f), Target = new Vector3(0f, 0.6f, -12f), FieldOfView = 0.7f, FarPlane = 300f };
        List<LodState> states = new List<LodState>();
        Render("lod-row.png", rowCamera, Day(), _ =>
        {
            foreach (LodInstance lod in row) states.Add(models.DrawLod(lod));
        });
        File.WriteAllLines(Path.Combine(folder, "lod-row-states.txt"), states.ConvertAll(state => state.ToString()));

        // One archer mid-fade (level 0 out, level 1 in, half way), close, at 1 sample so the dither is raw; a 4x crop.
        LodInstance close = Archer(Matrix4x4.Identity, new Vector3(0.35f, 1f, 0.35f), new Vector3(0.35f, 0.45f, 1f));
        close.SetMaxDistance(0, 3.2f / 0.9f);
        close.SetMaxDistance(1, 30f);
        close.SetMaxDistance(2, 40f);
        Camera closeCamera = new Camera { Position = new Vector3(0f, 1.0f, 3.2f), Target = new Vector3(0f, 0.8f, 0f), FieldOfView = 0.6f };
        LodState mid = default;
        Render("lod-mid-fade.png", closeCamera, Day(), _ => mid = models.DrawLod(close), samples: 1, crop: final => Crop(final, new RectangleF(270, 120, W / 4f, H / 4f), "lod-mid-fade-crop-4x.png"));
        File.AppendAllText(Path.Combine(folder, "lod-row-states.txt"), "mid-fade close-up: " + mid + Environment.NewLine);

        // GLOWS AND BLOOM - dusk: three lamps (bulbs with camera-facing glows and pulsing ones), round glows lying on the
        // ground under them, an upright fixed "window" glow behind, archers and trees.
        Vector3[] lamps = { new Vector3(-2.2f, 1.6f, -1.5f), new Vector3(0.2f, 1.6f, -3f), new Vector3(2.4f, 1.6f, -1.2f) };
        List<ModelInstance> props = new List<ModelInstance>
        {
            archer.CreateInstance(Standing(archer, new Vector3(-1f, 0f, -0.6f), 1.2f, 0.4f)),
            archer.CreateInstance(Standing(archer, new Vector3(1.2f, 0f, -0.3f), 1.2f, -0.5f)),
            tree.CreateInstance(Standing(tree, new Vector3(-3.5f, 0f, -5f), 2.6f, 0f)),
            tree.CreateInstance(Standing(tree, new Vector3(3.6f, 0f, -5.5f), 2.4f, 1f)),
        };
        foreach (Vector3 lamp in lamps) props.Add(bulb.CreateInstance(Matrix4x4.CreateTranslation(lamp)));
        Camera duskCamera = new Camera { Position = new Vector3(0f, 1.8f, 5f), Target = new Vector3(0f, 1f, -2f), FieldOfView = 0.8f };
        void DuskProps(RenderPass pass)
        {
            foreach (ModelInstance prop in props) models.Draw(prop);
        }

        void DuskGlows(RenderPass pass, double time)
        {
            glows.Begin(pass, duskCamera, time);
            foreach (Vector3 lamp in lamps)
            {
                glows.Add(new Glow(lamp, 1.1f, new Vector3(1f, 0.75f, 0.4f), 4f));
                glows.AddOriented(new Glow(new Vector3(lamp.X, 0.02f, lamp.Z), 2.4f, new Vector3(1f, 0.6f, 0.3f), 0.8f), GlowFacing.Flat(Vector3.UnitY, 1f));
            }

            glows.Add(new Glow(new Vector3(-0.6f, 0.4f, 0.8f), 0.35f, new Vector3(0.3f, 0.6f, 1f), 6f).WithPulse(new GlowPulse(1f, 0.8f, 0f)));
            glows.Add(new Glow(new Vector3(0.7f, 0.4f, 0.8f), 0.35f, new Vector3(0.3f, 0.6f, 1f), 6f).WithPulse(new GlowPulse(1f, 0.8f, 0.5f)));
            glows.AddOriented(new Glow(new Vector3(0f, 2.2f, -6.5f), 1.2f, new Vector3(1f, 0.85f, 0.5f), 3f), GlowFacing.Flat(Vector3.UnitZ, 1.6f));
            glows.End();
        }

        void RenderDusk(string name, bool withGlows, bool bloomed, double time, FrameTimer timer = null) =>
            Render(name, duskCamera, Dusk(), DuskProps, withGlows ? pass => DuskGlows(pass, time) : null, bloomed: bloomed, timer: timer);

        RenderDusk("glow-none.png", false, false, 0);
        RenderDusk("glow-bloom-off.png", true, false, 0);
        RenderDusk("glow-bloom-on.png", true, true, 0);
        RenderDusk("glow-bloom-on-time-0.5s.png", true, true, 0.5);
        bloom.Settings = new BloomSettings { Threshold = 1.2f, Intensity = 2f, Radius = 7 };
        RenderDusk("glow-bloom-strong.png", true, true, 0);
        bloom.Settings = new BloomSettings();

        // PARTICLES - a fountain (cone, gravity, drag) at three times, sparks stretched along their motion, lit smoke.
        Camera particleCamera = new Camera { Position = new Vector3(0f, 1.6f, 5.5f), Target = new Vector3(0f, 1.3f, 0f), FieldOfView = 0.8f };
        using ParticleSystem fountain = context.CreateParticleSystem(new ParticleSystemOptions { Capacity = 4096, Seed = 7 });
        fountain.Emitter.Shape = EmitterShape.Cone(0.05f, 0.25f);
        fountain.Emitter.Rate = 600f;
        fountain.Emitter.SpeedMin = 4.5f;
        fountain.Emitter.SpeedMax = 5.5f;
        fountain.Emitter.LifetimeMin = 1.6f;
        fountain.Emitter.LifetimeMax = 2.2f;
        fountain.Settings.Acceleration = new Vector3(0f, -9.81f, 0f);
        fountain.Settings.Drag = 0.3f;
        fountain.Settings.SizeAtBirth = 0.07f;
        fountain.Settings.SizeAtDeath = 0.04f;
        fountain.Settings.ColorAtBirth = new Vector3(0.5f, 0.8f, 1f);
        fountain.Settings.ColorAtDeath = new Vector3(0.2f, 0.4f, 1f);
        fountain.Settings.Intensity = 2.5f;
        double simulated = 0;
        foreach (double at in new[] { 0.5, 1.0, 2.0 })
        {
            int steps = (int)Math.Round((at - simulated) * 60.0);
            for (int step = 0; step < steps - 1; step++)
            {
                using GraphicsFrame frame = context.BeginFrame();
                fountain.Update(frame, 1.0 / 60.0);
                frame.Submit();
            }

            simulated = at;
            Render("particles-fountain-" + at.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "s.png", particleCamera, Dusk(), _ => { }, pass => fountain.Draw(pass, particleCamera), frame => fountain.Update(frame, 1.0 / 60.0), bloomed: true);
        }

        using ParticleSystem sparks = context.CreateParticleSystem(new ParticleSystemOptions { Capacity = 2048, Seed = 11 });
        sparks.Emitter.Shape = EmitterShape.Sphere(0.05f);
        sparks.Emitter.Position = new Vector3(0f, 1.4f, 0f);
        sparks.Emitter.Spread = MathF.PI;
        sparks.Emitter.Rate = 300f;
        sparks.Emitter.SpeedMin = 2f;
        sparks.Emitter.SpeedMax = 4.5f;
        sparks.Emitter.LifetimeMin = 0.5f;
        sparks.Emitter.LifetimeMax = 1f;
        sparks.Settings.Acceleration = new Vector3(0f, -6f, 0f);
        sparks.Settings.SizeAtBirth = 0.04f;
        sparks.Settings.SizeAtDeath = 0.02f;
        sparks.Settings.Intensity = 5f;
        for (int step = 0; step < 59; step++)
        {
            using GraphicsFrame frame = context.BeginFrame();
            sparks.Update(frame, 1.0 / 60.0);
            frame.Submit();
        }

        Render("particles-sparks-round.png", particleCamera, Dusk(), _ => { }, pass => sparks.Draw(pass, particleCamera), bloomed: true);
        sparks.Stretch = new ParticleStretch();
        Render("particles-sparks-stretched.png", particleCamera, Dusk(), _ => { }, pass => sparks.Draw(pass, particleCamera), bloomed: true);

        using ParticleSystem smoke = context.CreateParticleSystem(new ParticleSystemOptions { Capacity = 1024, Seed = 5, Blend = GlowBlend.Transparent });
        smoke.Emitter.Shape = EmitterShape.Box(new Vector3(0.6f, 0.05f, 0.3f));
        smoke.Emitter.Rate = 120f;
        smoke.Emitter.Spread = 0.4f;
        smoke.Emitter.SpeedMin = 0.4f;
        smoke.Emitter.SpeedMax = 0.8f;
        smoke.Emitter.LifetimeMin = 2f;
        smoke.Emitter.LifetimeMax = 3.5f;
        smoke.Settings.SizeAtBirth = 0.35f;
        smoke.Settings.SizeAtDeath = 1.1f;
        smoke.Settings.ColorAtBirth = new Vector3(0.8f);
        smoke.Settings.ColorAtDeath = new Vector3(0.6f);
        smoke.Settings.OpacityAtBirth = 0.35f;
        smoke.Settings.OpacityAtDeath = 0.05f;
        smoke.Settings.FadeOut = 0.4f;
        for (int step = 0; step < 179; step++)
        {
            using GraphicsFrame frame = context.BeginFrame();
            smoke.Update(frame, 1.0 / 60.0);
            frame.Submit();
        }

        SceneLighting sideLight = Day();
        sideLight.LightDirection = Vector3.Normalize(new Vector3(1f, -0.3f, 0f));
        sideLight.LightColor = new Color4(1f, 0.75f, 0.5f);
        Render("particles-smoke-unlit.png", particleCamera, sideLight, _ => { }, pass => smoke.Draw(pass, particleCamera));
        Render("particles-smoke-lit.png", particleCamera, sideLight, _ => { }, pass => smoke.DrawLit(pass, particleCamera, sideLight));

        // THE FRAME TIMER - the dusk scene with glows and bloom for 60 frames; the summary line to a text file.
        using FrameTimer timer = context.CreateFrameTimer();
        for (int frameIndex = 0; frameIndex < 60; frameIndex++)
        {
            timer.BeginFrame();
            RenderDusk(null, true, true, frameIndex / 60.0, timer);
        }

        timer.BeginFrame();
        File.WriteAllText(Path.Combine(folder, "frame-timer-summary.txt"), timer.Timings + Environment.NewLine + "(GPU timestamps " + (timer.GpuAvailable ? "available" : "not available") + "; GPU results from frame " + (timer.Timings.GpuFrame?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none") + " of " + timer.Timings.Frame + ")" + Environment.NewLine);
    }
}
