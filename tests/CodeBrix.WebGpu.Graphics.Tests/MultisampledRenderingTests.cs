using System;
using System.IO;
using System.Numerics;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using RectangleF = System.Drawing.RectangleF;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Multisampling on the GPU across the library: 4-sample headless targets resolve into their colour texture with
/// smoothed edges where 1 sample has none, every built-in renderer draws into a 4-sample pass (its pipelines keyed by
/// the sample count), the targets switch counts and keep or release their buffers, and a pipeline of the wrong sample
/// count is refused by <see cref="RenderPass.SetPipeline" /> with the reason.
/// </summary>
public class MultisampledRenderingTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Size = 64;
    private readonly GraphicsGpuFixture gpu;

    public MultisampledRenderingTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    /// <summary>Draws a white triangle with two diagonal edges on black, and reads the target back.</summary>
    private static byte[] DrawTriangle(GraphicsContext context, HeadlessRenderTarget target)
    {
        using SpriteBatch sprites = context.CreateSpriteBatch();
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                sprites.Begin(pass);
                sprites.FillTriangle(new Vector2(4, 4), new Vector2(60, 20), new Vector2(20, 60), Color4.White);
                sprites.End();
            }

            frame.Submit();
        }

        return target.ReadRgba();
    }

    private static int Intermediate(byte[] rgba)
    {
        int count = 0;
        for (int index = 0; index < rgba.Length; index += 4)
        {
            if (rgba[index] > 0 && rgba[index] < 255) count++;
        }

        return count;
    }

    private static int Lit(byte[] rgba)
    {
        int count = 0;
        for (int index = 0; index < rgba.Length; index += 4)
        {
            if (rgba[index] > 0 || rgba[index + 1] > 0 || rgba[index + 2] > 0) count++;
        }

        return count;
    }

    [Fact]
    public void a_four_sample_target_smooths_diagonal_edges_where_one_sample_has_none()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget single = context.CreateHeadlessTarget(Size, Size);
        using HeadlessRenderTarget multi = context.CreateHeadlessTargetWithSamples(Size, Size, 4);

        //Act
        byte[] hard = DrawTriangle(context, single);
        byte[] smooth = DrawTriangle(context, multi);

        //Assert
        Intermediate(hard).Should().Be(0);
        Intermediate(smooth).Should().BeGreaterThan(40);
        TestPixels.At(smooth, Size, 25, 25).Should().Be(((byte)255, (byte)255, (byte)255, (byte)255));
        TestPixels.At(smooth, Size, 60, 60).Should().Be(((byte)0, (byte)0, (byte)0, (byte)255));
        multi.SampleCount.Should().Be(4);
        multi.View.SampleCount.Should().Be(4);
        multi.View.ResolveView.Should().Be(multi.Color.View);
        multi.MultisampledColor.SampleCount.Should().Be(4);
        multi.Depth.SampleCount.Should().Be(4);
        multi.Color.SampleCount.Should().Be(1);
        context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void SetSampleCount_switches_both_ways_and_keeps_then_releases_the_other_buffers()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(Size, Size);
        GpuTexture singleDepth = target.Depth;

        //Act / Assert
        target.MultisampledColor.Should().BeNull();
        target.SetSampleCount(4);
        GpuTexture multisampled = target.MultisampledColor;
        Intermediate(DrawTriangle(context, target)).Should().BeGreaterThan(40);
        target.SetSampleCount(1);
        target.Depth.Should().BeSameAs(singleDepth);
        target.MultisampledColor.Should().BeNull();
        Intermediate(DrawTriangle(context, target)).Should().Be(0);
        target.SetSampleCount(4);
        target.MultisampledColor.Should().BeSameAs(multisampled, "the buffers of a count are kept");
        target.ReleaseUnusedBuffers();
        singleDepth.IsDisposed.Should().BeTrue();
        target.SetSampleCount(1);
        target.Depth.Should().NotBeSameAs(singleDepth);
        target.ReleaseUnusedBuffers();
        multisampled.IsDisposed.Should().BeTrue();
        Action refused = () => target.SetSampleCount(2);
        refused.Should().Throw<ArgumentOutOfRangeException>();
        target.SampleCount.Should().Be(1);
    }

    [Fact]
    public void ReadDepth_is_refused_at_four_samples()
    {
        //Arrange
        gpu.RequireDevice();
        using HeadlessRenderTarget target = gpu.Context.CreateHeadlessTargetWithSamples(8, 8, 4);

        //Act
        Action read = () => target.ReadDepth();

        //Assert
        read.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("multisampled depth");
    }

    [Fact]
    public void CreateHeadlessTargetWithSamples_refuses_other_counts() =>
        ((Action)(() => gpu.Context.CreateHeadlessTargetWithSamples(8, 8, 8))).Should().Throw<ArgumentOutOfRangeException>().Which.Message.Should().Contain("sample count of 8");

    [Fact]
    public void SetPipeline_refuses_a_one_sample_pipeline_on_a_four_sample_target_and_names_the_fix()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        const string Wgsl = "@vertex fn vs_main(@builtin(vertex_index) i: u32) -> @builtin(position) vec4<f32> { return vec4<f32>(0.0, 0.0, 0.0, 1.0); }\n@fragment fn fs_main() -> @location(0) vec4<f32> { return vec4<f32>(1.0); }\n";
        using GpuShader shader = context.CreateShader(Wgsl);
        using HeadlessRenderTarget target = context.CreateHeadlessTargetWithSamples(8, 8, 4);
        using GpuRenderPipeline oneSample = context.CreateRenderPipeline(shader).WithColorTarget(target.Format).WithDepth(TextureFormat.Depth32Float).WithLabel("mine").Build();
        using GpuRenderPipeline fourSamples = context.CreateRenderPipeline(shader).WithColorTarget(target.Format).WithDepth(TextureFormat.Depth32Float).WithSampleCount(4).Build();

        //Act
        string message = null;
        bool fourSet;
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                Action wrong = () => pass.SetPipeline(oneSample);
                message = wrong.Should().Throw<GraphicsException>().Which.Message;
                fourSet = pass.TrySetPipeline(fourSamples, out string none);
                none.Should().BeNull();
                pass.TrySetPipeline(oneSample, out string again).Should().BeFalse();
                again.Should().Be(message);
                pass.Draw(3);
            }

            frame.Submit();
        }

        //Assert
        fourSet.Should().BeTrue();
        message.Should().Contain("'mine' draws with 1 sample per pixel").And.Contain("has 4").And.Contain("WithSampleCount(pass.Target.SampleCount)");
        context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void every_built_in_renderer_draws_into_a_four_sample_target()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget scene = context.CreateHeadlessTargetWithSamples(Size, Size, 4, TextureFormat.RGBA16Float);
        using HeadlessRenderTarget final = context.CreateHeadlessTargetWithSamples(Size, Size, 4, TextureFormat.RGBA8UnormSrgb, false);
        using Model archer = context.LoadModel(Path.Combine(AppContext.BaseDirectory, "Assets", "kenney-mini-forest", "character-archer.glb"));
        using ModelRenderer models = context.CreateModelRenderer();
        using MeshRenderer meshes = context.CreateMeshRenderer();
        using Mesh cube = context.CreateMesh(MeshShapes.Cube(0.6f));
        LitMaterial red = meshes.CreateMaterial(Color4.Red);
        using SkyboxRenderer sky = context.CreateSkyboxRenderer();
        using ToneMapper toneMapper = context.CreateToneMapper();
        using SpriteBatch sprites = context.CreateSpriteBatch();
        ModelInstance instance = archer.CreateInstance(Matrix4x4.CreateTranslation(-archer.BoundsCenter));
        Camera camera = new Camera { Position = new Vector3(0.4f, 0.5f, 2.2f), Target = Vector3.Zero };
        SceneLighting lighting = new SceneLighting();

        //Act
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(scene.View, Color4.Black))
            {
                models.Begin(pass, camera, lighting);
                models.Draw(instance);
                models.End();
                meshes.Begin(pass, camera, lighting);
                meshes.Draw(cube, red, Matrix4x4.CreateTranslation(0.6f, -0.3f, 0f));
                meshes.End();
                sky.Draw(pass, camera, lighting);
            }

            toneMapper.Apply(frame, scene.Color, final.View);
            using (RenderPass hud = frame.BeginRenderPass(final.View, null, null))
            {
                sprites.Begin(hud);
                sprites.FillCircle(new Vector2(8, 8), 6, Color4.Yellow);
                sprites.End();
            }

            frame.Submit();
        }

        //Assert
        byte[] pixels = final.ReadRgba();
        Lit(pixels).Should().Be(Size * Size, "the sky fills what the models leave");
        (byte R, byte G, byte B, byte A) hudPixel = TestPixels.At(pixels, Size, 8, 8);
        ((int)hudPixel.R).Should().BeGreaterThan(240);
        ((int)hudPixel.B).Should().BeLessThan(20);
        Intermediate(pixels).Should().BeGreaterThan(0);
        context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void one_sample_output_is_unchanged_by_a_four_sample_pass_on_the_same_renderers()
    {
        //Arrange - the same renderer objects draw a 1-sample target before and after drawing a 4-sample one
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget single = context.CreateHeadlessTarget(Size, Size);
        using HeadlessRenderTarget multi = context.CreateHeadlessTargetWithSamples(Size, Size, 4);
        using MeshRenderer meshes = context.CreateMeshRenderer();
        using Mesh cube = context.CreateMesh(MeshShapes.Cube(1.2f));
        LitMaterial material = meshes.CreateMaterial(Color4.FromHex("#E07A3F"));
        Camera camera = new Camera { Position = new Vector3(2, 1.5f, 2.5f) };

        byte[] Draw(HeadlessRenderTarget target)
        {
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.CornflowerBlue))
                {
                    meshes.Begin(pass, camera, new SceneLighting());
                    meshes.Draw(cube, material, Matrix4x4.CreateRotationY(0.4f));
                    meshes.End();
                }

                frame.Submit();
            }

            return target.ReadRgba();
        }

        //Act
        byte[] before = Draw(single);
        byte[] smooth = Draw(multi);
        byte[] after = Draw(single);

        //Assert
        after.Should().Equal(before);
        smooth.Should().NotEqual(before);
    }

    [Fact]
    public void BeginRenderPass_resolve_target_option_wins_over_the_targets_own()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTargetWithSamples(8, 8, 4, TextureFormat.RGBA8Unorm, false);
        using GpuTexture elsewhere = context.CreateRenderTexture(8, 8);
        RenderPassOptions options = new RenderPassOptions { ResolveTarget = elsewhere.View };

        //Act
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Red, null, in options))
            {
            }

            frame.Submit();
        }

        //Assert
        TestPixels.At(elsewhere.ReadRgba(), 8, 4, 4).Should().Be(((byte)255, (byte)0, (byte)0, (byte)255));
    }

    private static string Asset(string relative) => Path.Combine(AppContext.BaseDirectory, "Assets", relative);

    /// <summary>A placement that stands a model on the ground at <paramref name="at" />, scaled to <paramref name="height" />.</summary>
    private static Matrix4x4 Standing(Model model, Vector3 at, float height, float yaw)
    {
        Vector3 size = model.BoundsMax - model.BoundsMin;
        float scale = height / MathF.Max(size.Y, 1e-3f);
        Vector3 foot = new Vector3(model.BoundsCenter.X, model.BoundsMin.Y, model.BoundsCenter.Z);
        return Matrix4x4.CreateTranslation(-foot) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(at);
    }

    [Fact]
    public void renders_one_and_four_sample_scenes_and_a_preserved_alpha_tone_map_for_a_visual_check()
    {
        //Arrange
        string folder = Environment.GetEnvironmentVariable("CODEBRIX_WEBGPU_RENDER_OUTPUT");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(folder), "Opt-in: set CODEBRIX_WEBGPU_RENDER_OUTPUT to a folder to receive 1- and 4-sample renders and a preserved-alpha tone map.");
        gpu.RequireDevice();
        Directory.CreateDirectory(folder);
        GraphicsContext context = gpu.Context;
        const int W = 480;
        const int H = 320;
        using Model archer = context.LoadModel(Asset("kenney-mini-forest/character-archer.glb"));
        using Model tree = context.LoadModel(Asset("kenney-mini-forest/tree.glb"));
        using Model sign = context.LoadModel(Asset("polyhaven-wet-floor-sign/WetFloorSign_01_2k.gltf"));
        ModelInstance[] instances =
        {
            archer.CreateInstance(Standing(archer, new Vector3(-0.7f, 0f, 0.2f), 1.1f, 0.5f)),
            tree.CreateInstance(Standing(tree, new Vector3(0.9f, 0f, -0.6f), 1.6f, 0f)),
            sign.CreateInstance(Standing(sign, new Vector3(0.25f, 0f, 0.6f), 0.7f, -0.6f)),
        };
        using ModelRenderer models = context.CreateModelRenderer();
        using MeshRenderer meshes = context.CreateMeshRenderer();
        using Mesh ground = context.CreateMesh(MeshShapes.Plane(8f, 8f, new Color4(0.3f, 0.32f, 0.34f)));
        using Mesh cube = context.CreateMesh(MeshShapes.Cube(0.35f));
        LitMaterial groundMaterial = meshes.CreateMaterial(Color4.White);
        LitMaterial cubeMaterial = meshes.CreateMaterial(Color4.FromHex("#E07A3F"));
        using SkyboxRenderer sky = context.CreateSkyboxRenderer();
        using ToneMapper toneMapper = context.CreateToneMapper();
        toneMapper.Operator = ToneMapOperator.KhronosPbrNeutral;
        using SpriteBatch sprites = context.CreateSpriteBatch();
        Camera camera = new Camera { Position = new Vector3(0.3f, 1.1f, 3.1f), Target = new Vector3(0.05f, 0.55f, 0f), FieldOfView = 0.75f };
        SceneLighting lighting = new SceneLighting { LightIntensity = 1.4f };
        Matrix4x4 cubeWorld = Matrix4x4.CreateRotationY(0.7f) * Matrix4x4.CreateRotationX(0.3f) * Matrix4x4.CreateTranslation(0.95f, 0.3f, 1f);

        void Scene(RenderPass pass, bool withSky)
        {
            models.Begin(pass, camera, lighting);
            foreach (ModelInstance instance in instances) models.Draw(instance);
            models.End();
            meshes.Begin(pass, camera, lighting);
            if (withSky) meshes.Draw(ground, groundMaterial, Matrix4x4.Identity);
            meshes.Draw(cube, cubeMaterial, cubeWorld);
            meshes.End();
            if (withSky) sky.Draw(pass, camera, lighting);
        }

        void Hud(RenderPass pass)
        {
            sprites.Begin(pass);
            for (int line = 0; line < 6; line++) sprites.DrawLine(new Vector2(12, 300 - (line * 6)), new Vector2(150, 230 - (line * 14)), Color4.White, 1f);
            sprites.DrawCircle(new Vector2(440, 40), 26, Color4.Yellow, 1.5f);
            sprites.End();
        }

        void Crop(HeadlessRenderTarget source, string name)
        {
            using HeadlessRenderTarget zoom = context.CreateHeadlessTarget(W, H, TextureFormat.RGBA8UnormSrgb, false);
            sprites.UseNearestFiltering = true;
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(zoom.View, Color4.Black))
                {
                    sprites.Begin(pass);
                    sprites.Draw(source.Color, new RectangleF(0, 0, W, H), new RectangleF(200, 150, W / 4, H / 4), Color4.White);
                    sprites.End();
                }

                frame.Submit();
            }

            sprites.UseNearestFiltering = false;
            zoom.SaveAsPng(Path.Combine(folder, name));
        }

        //Act - the same scene at 1 and at 4 samples (HDR scene, tone mapped, HUD lines), then the preserved-alpha tone map
        foreach (int samples in new[] { 1, 4 })
        {
            using HeadlessRenderTarget hdr = context.CreateHeadlessTargetWithSamples(W, H, samples, TextureFormat.RGBA16Float);
            using HeadlessRenderTarget final = context.CreateHeadlessTargetWithSamples(W, H, samples, TextureFormat.RGBA8UnormSrgb, false);
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(hdr.View, Color4.Black)) Scene(pass, true);
                toneMapper.Apply(frame, hdr.Color, final.View);
                using (RenderPass hud = frame.BeginRenderPass(final.View, null, null)) Hud(hud);
                frame.Submit();
            }

            final.SaveAsPng(Path.Combine(folder, "scene-" + samples + "-sample" + (samples == 1 ? string.Empty : "s") + ".png"));
            Crop(final, "scene-" + samples + "-sample" + (samples == 1 ? string.Empty : "s") + "-crop-4x.png");
        }

        foreach (bool preserve in new[] { true, false })
        {
            using HeadlessRenderTarget hdr = context.CreateHeadlessTargetWithSamples(W, H, 4, TextureFormat.RGBA16Float);
            using HeadlessRenderTarget final = context.CreateHeadlessTargetWithSamples(W, H, 4, TextureFormat.RGBA8UnormSrgb, false);
            toneMapper.PreserveAlpha = preserve;
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(hdr.View, Color4.Transparent)) Scene(pass, false);
                using (RenderPass pass = frame.BeginRenderPass(final.View, new Color4(0.85f, 0.85f, 0.85f, 1f)))
                {
                    sprites.Begin(pass);
                    for (int y = 0; y < H; y += 20)
                    {
                        for (int x = (y / 20) % 2 * 20; x < W; x += 40) sprites.FillRectangle(new RectangleF(x, y, 20, 20), new Color4(0.35f, 0.35f, 0.35f, 1f));
                    }

                    sprites.End();
                    toneMapper.Apply(pass, hdr.Color);
                }

                frame.Submit();
            }

            final.SaveAsPng(Path.Combine(folder, preserve ? "tonemap-preserve-alpha-over-checkerboard.png" : "tonemap-default-over-checkerboard.png"));
        }

        toneMapper.PreserveAlpha = false;

        //Assert
        context.TakeErrors().Should().BeEmpty();
    }
}
