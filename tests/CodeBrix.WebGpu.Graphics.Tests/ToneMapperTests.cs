using System;
using System.Numerics;
using System.Runtime.InteropServices;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>The tone-map operators: known values on the CPU, and the GPU pass against the CPU curve for every operator and target kind.</summary>
public class ToneMapperTests : IClassFixture<GraphicsGpuFixture>
{
    private readonly GraphicsGpuFixture gpu;

    public ToneMapperTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    [Fact]
    public void known_values_of_each_operator()
    {
        //Assert - Reinhard 1 -> 1/2; Narkowicz 1 -> 2.54 / 3.16; Hill's ACES fit maps grey 1 to 0.6191
        ToneMapper.Map(Vector3.One, ToneMapOperator.Reinhard).X.Should().BeApproximately(0.5f, 1e-6f);
        ToneMapper.Map(Vector3.One, ToneMapOperator.AcesNarkowicz).X.Should().BeApproximately(2.54f / 3.16f, 1e-5f);
        ToneMapper.Map(Vector3.One, ToneMapOperator.AcesFitted).X.Should().BeApproximately(0.61911f, 2e-4f);
        ToneMapper.Map(new Vector3(0.25f), ToneMapOperator.Clamp).X.Should().Be(0.25f);
        ToneMapper.Map(new Vector3(7f), ToneMapOperator.Clamp).X.Should().Be(1f);

        // Khronos PBR Neutral: below the compression start only the toe offset applies (0.04, or x - 6.25 x^2 under 0.08).
        ToneMapper.Map(new Vector3(0.5f), ToneMapOperator.KhronosPbrNeutral).X.Should().BeApproximately(0.46f, 1e-6f);
        ToneMapper.Map(new Vector3(0.04f), ToneMapOperator.KhronosPbrNeutral).X.Should().BeApproximately(0.01f, 1e-6f);
        Vector3 hue = ToneMapper.Map(new Vector3(0.6f, 0.3f, 0.1f), ToneMapOperator.KhronosPbrNeutral);
        hue.X.Should().BeApproximately(0.56f, 1e-6f);
        hue.Y.Should().BeApproximately(0.26f, 1e-6f);
        hue.Z.Should().BeApproximately(0.06f, 1e-6f);
    }

    [Theory]
    [InlineData(ToneMapOperator.AcesFitted)]
    [InlineData(ToneMapOperator.KhronosPbrNeutral)]
    [InlineData(ToneMapOperator.Reinhard)]
    [InlineData(ToneMapOperator.AcesNarkowicz)]
    [InlineData(ToneMapOperator.Clamp)]
    public void every_operator_is_monotonic_bounded_and_black_at_zero(ToneMapOperator op)
    {
        //Act / Assert
        ToneMapper.Map(Vector3.Zero, op).Should().Be(Vector3.Zero);
        ToneMapper.Map(new Vector3(-3f), op).Should().Be(Vector3.Zero);
        float previous = 0f;
        for (float value = 0.01f; value < 200f; value *= 1.3f)
        {
            float mapped = ToneMapper.Map(new Vector3(value), op).X;
            mapped.Should().BeGreaterThanOrEqualTo(previous - 1e-6f, op + " at " + value);
            mapped.Should().BeInRange(0f, 1f);
            previous = mapped;
        }

        if (op != ToneMapOperator.Reinhard) previous.Should().BeGreaterThan(0.97f);
    }

    [Fact]
    public void exposure_multiplies_the_input_before_the_curve()
    {
        //Assert
        ToneMapper.Map(new Vector3(0.25f), ToneMapOperator.AcesFitted, 4f).Should().Be(ToneMapper.Map(Vector3.One, ToneMapOperator.AcesFitted));
    }

    private static GpuTexture Ramp(GraphicsContext context, out Vector3[] values)
    {
        const int Width = 64;
        values = new Vector3[Width];
        Half[] texels = new Half[Width * 4];
        for (int x = 0; x < Width; x++)
        {
            float v = 0.02f * MathF.Pow(1.12f, x);
            values[x] = new Vector3(v, v * 0.6f, v * 0.25f);
            texels[x * 4] = (Half)values[x].X;
            texels[(x * 4) + 1] = (Half)values[x].Y;
            texels[(x * 4) + 2] = (Half)values[x].Z;
            texels[(x * 4) + 3] = Half.One;
            values[x] = new Vector3((float)texels[x * 4], (float)texels[(x * 4) + 1], (float)texels[(x * 4) + 2]);
        }

        GpuTexture texture = context.CreateTexture2D(Width, 1, TextureFormat.RGBA16Float, TextureUsage.TextureBinding | TextureUsage.CopyDst);
        texture.Write<Half>(texels);
        return texture;
    }

    [Theory]
    [InlineData(ToneMapOperator.AcesFitted, TextureFormat.RGBA8UnormSrgb)]
    [InlineData(ToneMapOperator.AcesFitted, TextureFormat.RGBA8Unorm)]
    [InlineData(ToneMapOperator.KhronosPbrNeutral, TextureFormat.RGBA8UnormSrgb)]
    [InlineData(ToneMapOperator.Reinhard, TextureFormat.BGRA8Unorm)]
    [InlineData(ToneMapOperator.AcesNarkowicz, TextureFormat.RGBA8UnormSrgb)]
    [InlineData(ToneMapOperator.Clamp, TextureFormat.RGBA8Unorm)]
    public void the_gpu_pass_matches_the_cpu_curve(ToneMapOperator op, TextureFormat format)
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using GpuTexture ramp = Ramp(context, out Vector3[] values);
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(ramp.Width, 1, format, false);
        using ToneMapper toneMapper = context.CreateToneMapper();
        toneMapper.Operator = op;
        toneMapper.Exposure = 1.3f;

        //Act
        using (GraphicsFrame frame = context.BeginFrame())
        {
            toneMapper.Apply(frame, ramp, target.View);
            frame.Submit();
        }

        //Assert
        byte[] pixels = target.ReadRgba();
        for (int x = 0; x < values.Length; x++)
        {
            Vector3 expected = ToneMapper.Map(values[x], op, 1.3f);
            (byte R, byte G, byte B, byte A) actual = TestPixels.At(pixels, ramp.Width, x, 0);
            TestPixels.Near(actual, ModelPbrTests.Encode(expected.X), ModelPbrTests.Encode(expected.Y), ModelPbrTests.Encode(expected.Z), 1).Should().BeTrue(op + " texel " + x + " = " + actual + " vs " + expected);
        }

        context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void a_float_destination_receives_the_linear_curve_and_a_pass_with_depth_works_too()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using GpuTexture ramp = Ramp(context, out Vector3[] values);
        using HeadlessRenderTarget linear = context.CreateHeadlessTarget(ramp.Width, 1, TextureFormat.RGBA16Float, false);
        using HeadlessRenderTarget withDepth = context.CreateHeadlessTarget(ramp.Width, 1, TextureFormat.RGBA8UnormSrgb, true);
        using ToneMapper toneMapper = context.CreateToneMapper();
        toneMapper.Operator = ToneMapOperator.KhronosPbrNeutral;

        //Act
        using (GraphicsFrame frame = context.BeginFrame())
        {
            toneMapper.Apply(frame, ramp, linear.View);
            using (RenderPass pass = frame.BeginRenderPass(withDepth.View, Color4.Black)) toneMapper.Apply(pass, ramp);
            frame.Submit();
        }

        //Assert
        ReadOnlySpan<Half> halves = MemoryMarshal.Cast<byte, Half>(linear.ReadPixels());
        byte[] encoded = withDepth.ReadRgba();
        for (int x = 0; x < values.Length; x++)
        {
            Vector3 expected = ToneMapper.Map(values[x], ToneMapOperator.KhronosPbrNeutral);
            ((float)halves[x * 4]).Should().BeApproximately(expected.X, 0.002f + (expected.X * 0.002f));
            TestPixels.At(encoded, ramp.Width, x, 0).R.Should().BeInRange((byte)Math.Max(0, ModelPbrTests.Encode(expected.X) - 1), (byte)Math.Min(255, ModelPbrTests.Encode(expected.X) + 1));
        }

        context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void a_source_of_another_size_is_scaled_to_the_destination()
    {
        //Arrange - a 2 x 2 source, left column 0, right column 4 (Clamp -> 0 and 1)
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using GpuTexture source = context.CreateTexture2D(2, 2, TextureFormat.RGBA16Float, TextureUsage.TextureBinding | TextureUsage.CopyDst);
        Half zero = Half.Zero;
        Half four = (Half)4f;
        source.Write<Half>(new[] { zero, zero, zero, Half.One, four, four, four, Half.One, zero, zero, zero, Half.One, four, four, four, Half.One });
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(32, 16, TextureFormat.RGBA8Unorm, false);
        using ToneMapper toneMapper = context.CreateToneMapper();
        toneMapper.Operator = ToneMapOperator.Clamp;

        //Act
        using (GraphicsFrame frame = context.BeginFrame())
        {
            toneMapper.Apply(frame, source, target.View);
            frame.Submit();
        }

        //Assert
        byte[] pixels = target.ReadRgba();
        TestPixels.At(pixels, 32, 1, 8).R.Should().Be(0);
        TestPixels.At(pixels, 32, 30, 8).R.Should().Be(255);
    }
    [Fact]
    public void an_unfilterable_rgba32float_source_is_refused_with_webgpus_message()
    {
        //Arrange - the documented limit: the pass samples its source with a filtering sampler
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        Assert.SkipWhen(context.HasFeature(FeatureName.Float32Filterable), "The device filters RGBA32Float.");
        using GpuTexture source = context.CreateTexture2D(4, 4, TextureFormat.RGBA32Float, TextureUsage.TextureBinding | TextureUsage.CopyDst);
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(4, 4, TextureFormat.RGBA8Unorm, false);
        using ToneMapper toneMapper = context.CreateToneMapper();

        //Act
        Action apply = () =>
        {
            using GraphicsFrame frame = context.BeginFrame();
            toneMapper.Apply(frame, source, target.View);
            frame.Submit();
        };

        //Assert
        apply.Should().Throw<GraphicsException>();
        context.TakeErrors();
    }

    [Fact]
    public void MapPreservingAlpha_maps_the_straight_colour_and_premultiplies_again()
    {
        //Act - a bright model's edge pixel, half covered over a transparent clear: premultiplied 2.0
        (Vector3 edge, float alpha) = ToneMapper.MapPreservingAlpha(new Vector3(2f), 0.5f, ToneMapOperator.Reinhard);
        Vector3 full = ToneMapper.Map(new Vector3(4f), ToneMapOperator.Reinhard);

        //Assert
        alpha.Should().Be(0.5f);
        edge.X.Should().BeApproximately(full.X * 0.5f, 1e-6f);
        ToneMapper.Map(new Vector3(2f), ToneMapOperator.Reinhard).X.Should().BeGreaterThan(edge.X + 0.2f, "without the option the curve would see 2.0 - a bright fringe");
        ToneMapper.MapPreservingAlpha(Vector3.One, 0f, ToneMapOperator.AcesFitted).Should().Be((Vector3.Zero, 0f));
        ToneMapper.MapPreservingAlpha(new Vector3(0.7f), 1f, ToneMapOperator.AcesFitted).Color.Y.Should().BeApproximately(ToneMapper.Map(new Vector3(0.7f), ToneMapOperator.AcesFitted).Y, 1e-6f);
    }

    [Fact]
    public void ToneMapUniforms_without_a_viewport_are_the_whole_targets_as_before()
    {
        //Act - a 1280 x 720 source onto a 640 x 360 target
        ToneMapUniforms uniforms = ToneMapUniforms.Create(2f, ToneMapOperator.Reinhard, true, 1280, 720, 640, 360, false, null);
        Vector2 position = new Vector2(321.5f, 17.5f);

        //Assert
        uniforms.Params.Should().Be(new Vector4(2f, 2f, 0f, 1f));
        uniforms.Source.Should().Be(new Vector4(1280f, 720f, 1f / 640f, 1f / 360f));
        uniforms.Viewport.Should().Be(new Vector4(0f, 0f, 1f / 640f, 1f / 360f));
        uniforms.SourceUv(position).Should().Be(position * new Vector2(uniforms.Source.Z, uniforms.Source.W));
        uniforms.SourceUv(new Vector2(640f, 360f)).Should().Be(Vector2.One);
        ToneMapUniforms.Create(1f, ToneMapOperator.AcesFitted, false, 4, 4, 0, 0, true, null).Viewport.Should().Be(new Vector4(0f, 0f, 1f, 1f));
    }

    [Fact]
    public void ToneMapUniforms_with_a_viewport_map_the_whole_source_onto_its_rectangle()
    {
        //Act - an inset of 200 x 100 at (400, 50) on a 640 x 360 target
        ToneMapUniforms uniforms = ToneMapUniforms.Create(1f, ToneMapOperator.AcesFitted, false, 800, 400, 640, 360, true, new System.Drawing.RectangleF(400f, 50f, 200f, 100f));
        ToneMapUniforms whole = ToneMapUniforms.Create(1f, ToneMapOperator.AcesFitted, false, 800, 400, 640, 360, true, new System.Drawing.RectangleF(0f, 0f, 640f, 360f));
        ToneMapUniforms empty = ToneMapUniforms.Create(1f, ToneMapOperator.AcesFitted, false, 8, 8, 640, 360, true, new System.Drawing.RectangleF(10f, 10f, 0f, 0f));

        //Assert
        uniforms.Params.Z.Should().Be(1f);
        uniforms.Source.Should().Be(new Vector4(800f, 400f, 1f / 640f, 1f / 360f), "the source row is unchanged");
        uniforms.Viewport.Should().Be(new Vector4(400f, 50f, 1f / 200f, 1f / 100f));
        uniforms.SourceUv(new Vector2(400f, 50f)).Should().Be(Vector2.Zero);
        uniforms.SourceUv(new Vector2(600f, 150f)).Should().Be(Vector2.One);
        uniforms.SourceUv(new Vector2(500f, 100f)).Should().Be(new Vector2(0.5f));
        uniforms.SourceUv(new Vector2(400.5f, 50.5f)).Should().Be(new Vector2(0.5f / 200f, 0.5f / 100f));
        whole.Should().Be(ToneMapUniforms.Create(1f, ToneMapOperator.AcesFitted, false, 800, 400, 640, 360, true, null));
        empty.Viewport.Should().Be(new Vector4(10f, 10f, 0f, 0f));
    }

    /// <summary>A 2 x 2 RGBA16Float source: the left column transparent, the right column premultiplied red (1, 0, 0) at alpha 0.5.</summary>
    private static GpuTexture HalfCovered(GraphicsContext context)
    {
        GpuTexture source = context.CreateTexture2D(2, 2, TextureFormat.RGBA16Float, TextureUsage.TextureBinding | TextureUsage.CopyDst);
        Half zero = Half.Zero;
        Half half = (Half)0.5f;
        source.Write<Half>(new[] { zero, zero, zero, zero, half, zero, zero, half, zero, zero, zero, zero, half, zero, zero, half });
        return source;
    }

    [Fact]
    public void PreserveAlpha_blends_the_mapped_scene_over_what_lies_below()
    {
        //Arrange - a checkerboard of 0.2 / 0.6 grey below
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using GpuTexture source = HalfCovered(context);
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(32, 16, TextureFormat.RGBA8Unorm, false);
        using SpriteBatch sprites = context.CreateSpriteBatch();
        using ToneMapper toneMapper = context.CreateToneMapper();
        toneMapper.Operator = ToneMapOperator.Clamp;
        toneMapper.PreserveAlpha = true;

        //Act
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, new Color4(0.2f, 0.2f, 0.2f, 1f)))
            {
                sprites.Begin(pass);
                for (int y = 0; y < 16; y += 4)
                {
                    for (int x = (y / 4) % 2 * 4; x < 32; x += 8) sprites.FillRectangle(new System.Drawing.RectangleF(x, y, 4, 4), new Color4(0.6f, 0.6f, 0.6f, 1f));
                }

                sprites.End();
                toneMapper.Apply(pass, source);
            }

            frame.Submit();
        }

        //Assert - left half: the checkerboard unchanged; right half: (0.5, 0, 0, 0.5) over it
        byte[] pixels = target.ReadRgba();
        TestPixels.At(pixels, 32, 1, 1).R.Should().BeInRange((byte)152, (byte)154);
        TestPixels.At(pixels, 32, 5, 1).R.Should().BeInRange((byte)50, (byte)52);
        (byte R, byte G, byte B, byte A) light = TestPixels.At(pixels, 32, 25, 1);
        (byte R, byte G, byte B, byte A) dark = TestPixels.At(pixels, 32, 29, 1);
        ((int)dark.R).Should().BeInRange(150, 155);
        ((int)dark.G).Should().BeInRange(24, 27);
        ((int)light.R).Should().BeInRange(202, 207);
        ((int)light.G).Should().BeInRange(75, 78);
        context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void Apply_with_PreserveAlpha_clears_its_destination_to_transparent()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using GpuTexture source = HalfCovered(context);
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(16, 16, TextureFormat.RGBA8Unorm, false);
        using ToneMapper toneMapper = context.CreateToneMapper();
        toneMapper.Operator = ToneMapOperator.Clamp;
        toneMapper.PreserveAlpha = true;

        //Act
        using (GraphicsFrame frame = context.BeginFrame())
        {
            toneMapper.Apply(frame, source, target.View);
            frame.Submit();
        }

        //Assert
        byte[] pixels = target.ReadRgba();
        TestPixels.At(pixels, 16, 2, 8).Should().Be(((byte)0, (byte)0, (byte)0, (byte)0));
        TestPixels.At(pixels, 16, 13, 8).A.Should().BeInRange((byte)127, (byte)128);
    }

    [Fact]
    public void Apply_in_a_pass_with_a_viewport_maps_the_whole_source_onto_the_viewport_when_asked()
    {
        //Arrange - a 2 x 2 source, left column 0, right column 4 (Clamp -> 0 and 1)
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using GpuTexture source = context.CreateTexture2D(2, 2, TextureFormat.RGBA16Float, TextureUsage.TextureBinding | TextureUsage.CopyDst);
        Half zero = Half.Zero;
        Half four = (Half)4f;
        source.Write<Half>(new[] { zero, zero, zero, Half.One, four, four, four, Half.One, zero, zero, zero, Half.One, four, four, four, Half.One });
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(64, 16, TextureFormat.RGBA8Unorm, false);
        using ToneMapper toneMapper = context.CreateToneMapper();
        toneMapper.Operator = ToneMapOperator.Clamp;
        toneMapper.MapSourceOntoViewport = true;

        //Act - the inset is the right half of the target
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, new Color4(0f, 0f, 1f, 1f)))
            {
                pass.SetViewport(32, 0, 32, 16);
                pass.Viewport.Should().Be(new RenderPassViewport(32, 0, 32, 16, 0, 1));
                toneMapper.Apply(pass, source);
            }

            frame.Submit();
        }

        //Assert - the inset holds the whole source; the left half keeps the clear colour
        byte[] pixels = target.ReadRgba();
        TestPixels.At(pixels, 64, 4, 8).Should().Be(((byte)0, (byte)0, (byte)255, (byte)255));
        TestPixels.At(pixels, 64, 33, 8).R.Should().Be(0);
        TestPixels.At(pixels, 64, 62, 8).R.Should().Be(255);
    }

    [Fact]
    public void Apply_in_a_pass_with_a_viewport_by_default_only_clips_to_the_viewport()
    {
        //Arrange - a 64 x 16 source, columns 0-15 and 32-47 at 0, columns 16-31 and 48-63 at 4 (Clamp -> 0 and 1)
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        const int Width = 64;
        const int Height = 16;
        Half[] texels = new Half[Width * Height * 4];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                Half value = (x / 16) % 2 == 1 ? (Half)4f : Half.Zero;
                int at = ((y * Width) + x) * 4;
                texels[at] = value;
                texels[at + 1] = value;
                texels[at + 2] = value;
                texels[at + 3] = Half.One;
            }
        }

        using GpuTexture source = context.CreateTexture2D(Width, Height, TextureFormat.RGBA16Float, TextureUsage.TextureBinding | TextureUsage.CopyDst);
        source.Write<Half>(texels);
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(Width, Height, TextureFormat.RGBA8Unorm, false);
        using ToneMapper toneMapper = context.CreateToneMapper();
        toneMapper.Operator = ToneMapOperator.Clamp;

        //Act - the viewport is the right half of the target; MapSourceOntoViewport stays false (the default)
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, new Color4(0f, 0f, 1f, 1f)))
            {
                pass.SetViewport(32, 0, 32, 16);
                toneMapper.Apply(pass, source);
            }

            frame.Submit();
        }

        //Assert - inside the viewport each pixel shows the source's pixel at the same place (not the squeezed source); outside it the clear colour stays
        byte[] pixels = target.ReadRgba();
        toneMapper.MapSourceOntoViewport.Should().BeFalse();
        TestPixels.At(pixels, Width, 4, 8).Should().Be(((byte)0, (byte)0, (byte)255, (byte)255));
        TestPixels.At(pixels, Width, 20, 8).Should().Be(((byte)0, (byte)0, (byte)255, (byte)255));
        TestPixels.At(pixels, Width, 36, 8).R.Should().Be(0);
        TestPixels.At(pixels, Width, 44, 8).R.Should().Be(0);
        TestPixels.At(pixels, Width, 52, 8).R.Should().Be(255);
        TestPixels.At(pixels, Width, 60, 8).R.Should().Be(255);
    }

    [Fact]
    public void Apply_refuses_a_multisampled_source()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget scene = context.CreateHeadlessTargetWithSamples(8, 8, 4, TextureFormat.RGBA16Float, false);
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(8, 8, TextureFormat.RGBA8Unorm, false);
        using ToneMapper toneMapper = context.CreateToneMapper();

        //Act
        Action apply = () =>
        {
            using GraphicsFrame frame = context.BeginFrame();
            toneMapper.Apply(frame, scene.MultisampledColor, target.View);
        };

        //Assert
        apply.Should().Throw<ArgumentException>().Which.Message.Should().Contain("multisampled");
    }
}
