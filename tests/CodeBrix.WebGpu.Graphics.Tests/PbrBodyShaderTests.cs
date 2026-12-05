using System.Linq;
using System.Text.RegularExpressions;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The model renderer's PBR shader body, copied from the WebPlatform graphics crate: the twelve constants put in front
/// of it, the source-level guard against arrays of matrices (the Adreno 640 Vulkan driver read a runtime-sized
/// <c>array&lt;mat4x4&lt;f32&gt;&gt;</c> wrongly; matrices are read as four <c>vec4&lt;f32&gt;</c> columns), and its
/// feature variants compiled on the shipped engine.
/// </summary>
public class PbrBodyShaderTests : IClassFixture<GraphicsGpuFixture>
{
    private readonly GraphicsGpuFixture gpu;

    public PbrBodyShaderTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    [Fact]
    public void Source_starts_with_one_constant_per_feature_then_the_body()
    {
        //Act
        string source = PbrBodyShader.Source(PbrFeatures.Skinned | PbrFeatures.ClearCoat);
        string[] lines = source.Split('\n').Take(12).ToArray();

        //Assert
        lines[0].Should().Be("const SKINNED: bool = true;");
        lines[1].Should().Be("const MORPHED: bool = false;");
        lines[7].Should().Be("const CLEARCOAT: bool = true;");
        lines[8].Should().Be("const ENCODE_SRGB: bool = false;");
        lines[9].Should().Be("const LOCAL_LIGHTS: bool = false;");
        lines[10].Should().Be("const SHADOWS: bool = false;");
        lines[11].Should().Be("const DITHER_FADE: bool = false;");
        PbrBodyShader.Source(PbrFeatures.DitherFade).Should().Contain("const DITHER_FADE: bool = true;");
        PbrBodyShader.Source(PbrFeatures.Shadows).Should().Contain("const SHADOWS: bool = true;");
        source.Should().EndWith(PbrBodyShader.Body);
    }

    [Fact]
    public void the_pipeline_only_feature_does_not_change_the_shader() =>
        PbrBodyShader.Source(PbrFeatures.Mirrored | PbrFeatures.Unlit).Should().Be(PbrBodyShader.Source(PbrFeatures.Unlit));

    [Fact]
    public void the_shader_features_are_the_low_contiguous_bits()
    {
        //Arrange
        PbrFeatures[] variants = PbrBodyShader.EveryShaderVariant().ToArray();

        //Assert
        for (int index = 0; index < PbrBodyShader.ShaderFeatures.Length; index++) ((int)PbrBodyShader.ShaderFeatures[index].Flag).Should().Be(1 << index);
        variants.Length.Should().Be(4096);
        variants.Any(v => (v & PbrFeatures.Mirrored) != 0).Should().BeFalse();
    }

    [Fact]
    public void no_shader_variant_declares_an_array_of_matrices()
    {
        //Arrange
        Regex storageMatrixArray = new Regex(@"array\s*<\s*mat", RegexOptions.Compiled);

        //Act / Assert
        foreach (PbrFeatures variant in PbrBodyShader.EveryShaderVariant())
        {
            string source = PbrBodyShader.Source(variant);
            storageMatrixArray.IsMatch(source).Should().BeFalse("variant " + variant + " must not declare array<mat...>");
            source.Should().Contain("fn load_matrix(");
        }
    }

    [Fact]
    public void every_shader_variant_compiles()
    {
        //Arrange
        gpu.RequireDevice();

        //Act / Assert
        foreach (PbrFeatures variant in PbrBodyShader.EveryShaderVariant())
        {
            using GpuShader shader = ShaderProof.Compile(gpu.Context, PbrBodyShader.Source(variant), "pbr body " + variant);
        }
    }

    [Fact]
    public void the_plain_variant_each_single_feature_and_all_features_build_model_pipelines()
    {
        //Arrange
        gpu.RequireDevice();
        PbrFeatures all = PbrFeatures.None;
        foreach ((string _, PbrFeatures flag) in PbrBodyShader.ShaderFeatures) all |= flag;
        PbrFeatures[] variants = new[] { PbrFeatures.None, all }.Concat(PbrBodyShader.ShaderFeatures.Select(feature => feature.Flag)).ToArray();

        foreach (PbrFeatures variant in variants)
        {
            //Act
            using GpuShader shader = ShaderProof.Compile(gpu.Context, PbrBodyShader.Source(variant), "pbr body " + variant);

            //Assert
            bool blend = (variant & PbrFeatures.AlphaBlend) != 0;
            ShaderProof.RenderEntries(gpu.Context, shader, "vs_main", "fs_main", TextureFormat.RGBA16Float, b => b
                .WithVertexBuffer(ShaderProof.ModelVertexLayout)
                .WithDepth(TextureFormat.Depth32Float, blend ? DepthPreset.ReadOnly : DepthPreset.ReadWrite)
                .WithSampleCount(4));
        }
    }
}
