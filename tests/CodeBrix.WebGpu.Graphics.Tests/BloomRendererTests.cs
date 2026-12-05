using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Bloom: the chain sizes, the bright pass, the defaults, the composite and the scene checks (ported from the crate's
/// bloom_renderer.rs); on the GPU, a halo around a bright pixel, a dim scene left untouched, the alpha kept, the resolved
/// texture of a 4-sample target, and the refusals with their messages.
/// </summary>
public class BloomRendererTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Size = 64;
    private readonly GraphicsGpuFixture gpu;

    public BloomRendererTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    [Fact]
    public void ChainSizes_halves_from_half_the_scene_for_radius_levels()
    {
        //Act / Assert
        BloomRenderer.ChainSizes(1920, 1080, 6).Should().Equal((960, 540), (480, 270), (240, 135), (120, 67), (60, 33), (30, 16));
        BloomRenderer.ChainSizes(1920, 1080, 20).Count.Should().Be(8);
        BloomRenderer.ChainSizes(1920, 1080, 20)[7].Should().Be((7, 4));
        BloomRenderer.ChainSizes(1920, 1080, 0).Should().Equal((960, 540));
        BloomRenderer.ChainSizes(16, 16, 6).Should().Equal((8, 8), (4, 4), (2, 2));
        BloomRenderer.ChainSizes(4, 4, 6).Should().Equal((2, 2));
        BloomRenderer.ChainSizes(3, 300, 6).Should().BeEmpty();
        BloomRenderer.ChainSizes(0, 0, 6).Should().BeEmpty();
    }

    [Fact]
    public void ChainSizes_are_the_mip_sizes_of_the_first_level()
    {
        //Act
        List<(int Width, int Height)> sizes = BloomRenderer.ChainSizes(1001, 777, 8);

        //Assert
        for (int level = 0; level < sizes.Count; level++) sizes[level].Should().Be((Math.Max(sizes[0].Width >> level, 1), Math.Max(sizes[0].Height >> level, 1)));
    }

    [Fact]
    public void BrightPass_keeps_only_what_lies_above_the_threshold_with_a_soft_knee()
    {
        //Arrange
        const float Threshold = 1f;
        const float Knee = 0.5f;
        float At(float b) => BloomRenderer.BrightPass(new Vector3(b), Threshold, Knee).X;

        //Act / Assert
        BloomRenderer.BrightPass(new Vector3(0.4f), Threshold, Knee).Should().Be(Vector3.Zero);
        BloomRenderer.BrightPass(Vector3.Zero, Threshold, Knee).Should().Be(Vector3.Zero);
        (BloomRenderer.BrightPass(new Vector3(4f, 2f, 0f), Threshold, Knee) - new Vector3(3f, 1.5f, 0f)).Length().Should().BeLessThan(1e-4f);
        At(0.5f + 1e-4f).Should().BeLessThan(1e-6f);
        MathF.Abs(At(1.5f - 1e-4f) - At(1.5f + 1e-4f)).Should().BeLessThan(1e-3f);
        float previous = 0f;
        for (int step = 0; step <= 200; step++)
        {
            float value = At(step * 0.01f);
            value.Should().BeGreaterThanOrEqualTo(previous - 1e-6f);
            previous = value;
        }

        BloomRenderer.BrightPass(new Vector3(0.99f), 1f, 0f).Should().Be(Vector3.Zero);
        MathF.Abs(BloomRenderer.BrightPass(new Vector3(1.5f), 1f, 0f).X - 0.5f).Should().BeLessThan(1e-5f);
    }

    [Fact]
    public void the_defaults_leave_ordinary_lit_surfaces_alone()
    {
        //Arrange
        BloomSettings settings = new BloomSettings();

        //Act / Assert
        (settings.Threshold, settings.SoftKnee, settings.Intensity, settings.Radius).Should().Be((1.5f, 0.25f, 0.8f, 6));
        BloomRenderer.BrightPass(Vector3.One, settings.Threshold, settings.SoftKnee).Should().Be(Vector3.Zero);
        BloomRenderer.BrightPass(new Vector3(4f), settings.Threshold, settings.SoftKnee).X.Should().BeGreaterThan(2f);
    }

    [Fact]
    public void CompositeScale_averages_the_levels()
    {
        //Act / Assert
        BloomRenderer.CompositeScale(0.8f, 4).Should().Be(0.2f);
        BloomRenderer.CompositeScale(-1f, 4).Should().Be(0f);
        BloomRenderer.CompositeScale(1f, 0).Should().Be(1f);
    }

    [Fact]
    public void CheckScene_takes_only_float_scene_textures_that_can_be_drawn_and_sampled()
    {
        //Arrange
        TextureUsage usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc;
        Action srgb = () => BloomRenderer.CheckScene(TextureFormat.RGBA8UnormSrgb, usage, false, false);
        Action sampledOnly = () => BloomRenderer.CheckScene(TextureFormat.RGBA16Float, TextureUsage.TextureBinding, false, false);

        //Act / Assert
        BloomRenderer.CheckScene(TextureFormat.RGBA16Float, usage, false, false);
        BloomRenderer.CheckScene(TextureFormat.RG11B10Ufloat, usage, false, false);
        srgb.Should().Throw<ArgumentException>().WithMessage("*HDR path*");
        sampledOnly.Should().Throw<ArgumentException>().WithMessage("*RenderAttachment*");
    }

    [Fact]
    public void CheckScene_takes_an_rgba32float_scene_only_with_the_filterable_and_blendable_features()
    {
        //Arrange
        TextureUsage usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding;

        //Act / Assert
        BloomRenderer.CheckScene(TextureFormat.RGBA32Float, usage, true, true);
        foreach ((bool filterable, bool blendable) in new[] { (false, false), (true, false), (false, true) })
        {
            Action check = () => BloomRenderer.CheckScene(TextureFormat.RGBA32Float, usage, filterable, blendable);
            check.Should().Throw<ArgumentException>().WithMessage("*float32-filterable*float32-blendable*RGBA16Float*");
        }
    }

    [Fact]
    public void CheckSceneSampleCount_refuses_a_multisampled_scene()
    {
        //Arrange
        Action multisampled = () => BloomRenderer.CheckSceneSampleCount(4);

        //Act / Assert
        BloomRenderer.CheckSceneSampleCount(1);
        multisampled.Should().Throw<ArgumentException>().WithMessage("*resolved scene*Color*");
    }

    /// <summary>Draws a black RGBA16Float scene (alpha 1) with one bright 2 x 2 square of <paramref name="brightness" /> at the centre into <paramref name="samples" /> samples, blooms it (or not) and reads it back as floats.</summary>
    private float[] Scene(float brightness, bool bloom, int samples, BloomSettings settings = null, int size = Size)
    {
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget hdr = context.CreateHeadlessTargetWithSamples(size, size, samples, TextureFormat.RGBA16Float, withDepth: false);
        using BloomRenderer bloomRenderer = context.CreateBloomRenderer();
        if (settings != null) bloomRenderer.Settings = settings;
        using GpuShader shader = context.CreateShader(TestShaders.FullScreenUniformColor);
        using GpuRenderPipeline pipeline = context.CreateRenderPipeline(shader).WithColorTarget(TextureFormat.RGBA16Float).WithSampleCount(samples).Build();
        using GpuBuffer color = context.CreateBuffer(new[] { new Vector4(brightness, brightness, brightness, 1f) }, BufferUsage.Uniform);
        using GpuBindGroupLayout layout = pipeline.GetBindGroupLayout(0);
        using GpuBindGroup group = context.CreateBindGroup(layout, "bright", BindingEntry.ForBuffer(0, color));
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(hdr.View, new Color4(0f, 0f, 0f, 1f), null))
            {
                pass.SetPipeline(pipeline);
                pass.SetBindGroup(0, group);
                pass.SetScissorRect((size / 2) - 1, (size / 2) - 1, 2, 2);
                pass.Draw(3);
            }

            if (bloom) bloomRenderer.Apply(frame, hdr.Color);
            frame.Submit();
        }

        context.TakeErrors().Should().BeEmpty();
        byte[] bytes = hdr.Color.ReadPixels();
        float[] values = new float[bytes.Length / 2];
        for (int index = 0; index < values.Length; index++) values[index] = (float)BitConverter.ToHalf(bytes, index * 2);
        return values;
    }

    private static float Red(float[] values, int x, int y, int size = Size) => values[((y * size) + x) * 4];

    private static float Alpha(float[] values, int x, int y, int size = Size) => values[(((y * size) + x) * 4) + 3];

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Apply_spreads_a_halo_around_a_bright_pixel_and_keeps_the_alpha(int samples)
    {
        //Arrange
        gpu.RequireDevice();

        //Act
        float[] plain = Scene(20f, false, samples);
        float[] bloomed = Scene(20f, true, samples);

        //Assert - black stays black without bloom; with it, light around the square, falling off with distance
        Red(plain, 10, 32).Should().Be(0f);
        Red(bloomed, 26, 32).Should().BeGreaterThan(0.01f);
        Red(bloomed, 26, 32).Should().BeGreaterThan(Red(bloomed, 14, 32));
        Red(bloomed, 32 + 6, 32).Should().BeGreaterThan(0.01f);
        Red(bloomed, 32, 32).Should().BeGreaterThan(Red(plain, 32, 32));
        Alpha(bloomed, 5, 5).Should().Be(1f);
        Alpha(bloomed, 30, 32).Should().Be(1f);
    }

    [Fact]
    public void Apply_leaves_a_dim_scene_and_a_zero_intensity_untouched()
    {
        //Arrange
        gpu.RequireDevice();

        //Act - a square at 1 (an ordinary lit white) under the default threshold; a bright one with intensity 0
        float[] dimPlain = Scene(1f, false, 1);
        float[] dimBloomed = Scene(1f, true, 1);
        float[] offPlain = Scene(20f, false, 1);
        float[] offBloomed = Scene(20f, true, 1, new BloomSettings { Intensity = 0f });

        //Assert
        dimBloomed.Should().Equal(dimPlain);
        offBloomed.Should().Equal(offPlain);
    }

    [Fact]
    public void Apply_refuses_an_8_bit_scene_a_multisampled_texture_and_one_it_cannot_draw_into()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using BloomRenderer bloom = context.CreateBloomRenderer();
        using HeadlessRenderTarget ldr = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA8UnormSrgb, false);
        using HeadlessRenderTarget msaa = context.CreateHeadlessTargetWithSamples(Size, Size, 4, TextureFormat.RGBA16Float, false);
        using GpuTexture sampledOnly = context.CreateTexture2D(Size, Size, TextureFormat.RGBA16Float, TextureUsage.TextureBinding);
        using GraphicsFrame frame = context.BeginFrame();
        Action eightBit = () => bloom.Apply(frame, ldr.Color);
        Action multisampled = () => bloom.Apply(frame, msaa.MultisampledColor);
        Action notDrawable = () => bloom.Apply(frame, sampledOnly);

        //Act / Assert
        eightBit.Should().Throw<ArgumentException>().WithMessage("*HDR path*RGBA16Float*");
        multisampled.Should().Throw<ArgumentException>().WithMessage("*resolved scene*");
        notDrawable.Should().Throw<ArgumentException>().WithMessage("*RenderAttachment*TextureBinding*");
        bloom.LastLevelCount.Should().Be(0);
    }

    [Fact]
    public void Apply_uses_radius_levels_and_keeps_its_chain_and_pipelines()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using BloomRenderer bloom = context.CreateBloomRenderer();
        using HeadlessRenderTarget hdr = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA16Float, false);

        //Act
        for (int round = 0; round < 3; round++)
        {
            using GraphicsFrame frame = context.BeginFrame();
            bloom.Apply(frame, hdr.Color);
            bloom.Apply(frame, hdr.Color);
            frame.Submit();
        }

        //Assert - 64 x 64: 32, 16, 8, 4, 2 (five of the default six); bright, down and up (the chain and the scene are
        // both single-sampled RGBA16Float, so they share the up pipeline)
        bloom.LastLevelCount.Should().Be(5);
        bloom.PipelineCount.Should().Be(3);
        context.TakeErrors().Should().BeEmpty();
    }
}
