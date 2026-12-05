using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>The blend, depth and cull presets: the blend equations of each preset on the CPU, and the premultiplied presets on the GPU.</summary>
public class PresetsTests : IClassFixture<GraphicsGpuFixture>
{
    private readonly GraphicsGpuFixture gpu;

    public PresetsTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    /// <summary>The blend equation of a preset on one colour channel and alpha (no GPU): <c>[colour, alpha]</c>.</summary>
    private static (float Color, float Alpha) Blended(BlendPreset preset, (float Color, float Alpha) src, (float Color, float Alpha) dst)
    {
        BlendState state = Presets.Blend(preset).Value;
        float Factor(BlendFactor factor, bool alpha) => factor switch
        {
            BlendFactor.Zero => 0f,
            BlendFactor.One => 1f,
            BlendFactor.SrcAlpha => src.Alpha,
            BlendFactor.OneMinusSrcAlpha => 1f - src.Alpha,
            BlendFactor.Dst => alpha ? dst.Alpha : dst.Color,
            BlendFactor.DstAlpha => dst.Alpha,
            _ => float.NaN,
        };
        state.Color.Operation.Should().Be(BlendOperation.Add);
        state.Alpha.Operation.Should().Be(BlendOperation.Add);
        float color = (src.Color * Factor(state.Color.SrcFactor, false)) + (dst.Color * Factor(state.Color.DstFactor, false));
        float alphaValue = (src.Alpha * Factor(state.Alpha.SrcFactor, true)) + (dst.Alpha * Factor(state.Alpha.DstFactor, true));
        return (color, alphaValue);
    }

    [Fact]
    public void Blend_of_PremultipliedAlpha_is_one_and_one_minus_source_alpha()
    {
        //Act
        BlendState state = Presets.Blend(BlendPreset.PremultipliedAlpha).Value;

        //Assert
        state.Color.SrcFactor.Should().Be(BlendFactor.One);
        state.Color.DstFactor.Should().Be(BlendFactor.OneMinusSrcAlpha);
        Presets.Blend(BlendPreset.Opaque).HasValue.Should().BeFalse();
    }

    [Fact]
    public void PremultipliedAdditive_adds_a_premultiplied_texel_once()
    {
        // A half-covered white texel, premultiplied: (0.5, a 0.5), over 0.2.
        (float, float) src = (0.5f, 0.5f);
        (float, float) dst = (0.2f, 1f);
        (float Color, float Alpha) once = Blended(BlendPreset.PremultipliedAdditive, src, dst);
        once.Color.Should().BeApproximately(0.7f, 1e-6f);
        Blended(BlendPreset.Additive, src, dst).Color.Should().BeApproximately(0.45f, 1e-6f, "the straight preset multiplies by alpha again");

        // A straight source under Additive is what PremultipliedAdditive gives for its premultiplied form.
        Blended(BlendPreset.Additive, (1f, 0.5f), dst).Color.Should().BeApproximately(once.Color, 1e-6f);
    }

    [Fact]
    public void PremultipliedMultiply_keeps_the_pixel_under_a_transparent_texel()
    {
        (float, float) dst = (0.8f, 1f);

        // Opaque: the same as Multiply.
        (float Color, float Alpha) opaque = Blended(BlendPreset.PremultipliedMultiply, (0.5f, 1f), dst);
        opaque.Color.Should().BeApproximately(Blended(BlendPreset.Multiply, (0.5f, 1f), dst).Color, 1e-6f);
        opaque.Color.Should().BeApproximately(0.4f, 1e-6f);

        // Transparent (premultiplied zeros): the pixel stays; Multiply would make it black.
        (float Color, float Alpha) clear = Blended(BlendPreset.PremultipliedMultiply, (0f, 0f), dst);
        clear.Color.Should().BeApproximately(0.8f, 1e-6f);
        clear.Alpha.Should().BeApproximately(1f, 1e-6f);
        Blended(BlendPreset.Multiply, (0f, 0f), dst).Color.Should().Be(0f);

        // Half-covered black: half as bright.
        Blended(BlendPreset.PremultipliedMultiply, (0f, 0.5f), dst).Color.Should().BeApproximately(0.4f, 1e-6f);
    }

    [Fact]
    public void Depth_and_Cull_presets_map_to_the_native_state()
    {
        //Act
        Presets.Depth(DepthPreset.ReadOnly, out CompareFunction readOnly, out bool readOnlyWrites);
        Presets.Depth(DepthPreset.None, out CompareFunction none, out bool noneWrites);

        //Assert
        readOnly.Should().Be(CompareFunction.LessEqual);
        readOnlyWrites.Should().BeFalse();
        none.Should().Be(CompareFunction.Always);
        noneWrites.Should().BeFalse();
        Presets.Cull(CullPreset.Back).Should().Be(CullMode.Back);
    }

    [Fact]
    public void premultiplied_presets_blend_on_the_GPU_as_their_equations_say()
    {
        //Arrange
        gpu.RequireDevice();
        using HeadlessRenderTarget target = gpu.Context.CreateHeadlessTarget(8, 4, TextureFormat.RGBA8Unorm, false);
        using SpriteBatch sprites = gpu.Context.CreateSpriteBatch();
        Color4 grey = new Color4(0.8f, 0.8f, 0.8f, 1f);

        //Act: left half - add (0.2, a 0.5) premultiplied; right half - multiply by (0.25, a 0.5) premultiplied.
        using (GraphicsFrame frame = gpu.Context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, grey))
            {
                sprites.Begin(pass, null, BlendPreset.PremultipliedAdditive);
                sprites.FillRectangle(new System.Drawing.RectangleF(0, 0, 4, 4), new Color4(0.1f, 0.1f, 0.1f, 0.5f));
                sprites.End();
                sprites.Begin(pass, null, BlendPreset.PremultipliedMultiply);
                sprites.FillRectangle(new System.Drawing.RectangleF(4, 0, 4, 4), new Color4(0.25f, 0.25f, 0.25f, 0.5f));
                sprites.End();
            }

            frame.Submit();
        }

        byte[] rgba = target.ReadRgba();

        //Assert: 0.1 + 0.8 = 0.9 (alpha 1 + 0.5 clamps to 1); 0.25 * 0.8 + 0.8 * 0.5 = 0.6 (alpha kept at 1).
        ((int)rgba[(2 * 8 + 1) * 4]).Should().BeInRange(228, 232);
        ((int)rgba[(2 * 8 + 1) * 4 + 3]).Should().Be(255);
        ((int)rgba[(2 * 8 + 6) * 4]).Should().BeInRange(151, 155);
        ((int)rgba[(2 * 8 + 6) * 4 + 3]).Should().Be(255);
    }
}
