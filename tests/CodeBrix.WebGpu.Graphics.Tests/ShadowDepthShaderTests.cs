using System.Linq;
using System.Text.RegularExpressions;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The shadow passes' depth shader, copied from the WebPlatform graphics crate: its sixteen variants, the constants put
/// in front of the body, and every variant compiled and built as the depth-only pipeline it will be - with a fragment
/// stage and NO colour target for alpha-tested and fading parts (what <see cref="RenderPipelineBuilder" /> now allows
/// when a depth format is set), without a fragment stage for the others.
/// </summary>
public class ShadowDepthShaderTests : IClassFixture<GraphicsGpuFixture>
{
    private readonly GraphicsGpuFixture gpu;

    public ShadowDepthShaderTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    [Fact]
    public void EveryVariant_lists_sixteen_variants_from_four_features()
    {
        //Arrange
        PbrFeatures[] variants = ShadowDepthShader.EveryVariant().ToArray();
        PbrFeatures all = (PbrFeatures)0xFFFF;

        //Assert
        variants.Length.Should().Be(16);
        variants[0].Should().Be(PbrFeatures.None);
        variants[7].Should().Be(PbrFeatures.Skinned | PbrFeatures.Morphed | PbrFeatures.AlphaMask);
        variants[15].Should().Be(PbrFeatures.Skinned | PbrFeatures.Morphed | PbrFeatures.AlphaMask | PbrFeatures.DitherFade);
        ShadowDepthShader.FeaturesOf(all).Should().Be(variants[15]);
        ShadowDepthShader.FeaturesOf(PbrFeatures.DoubleSided | PbrFeatures.Shadows).Should().Be(PbrFeatures.None);
        ShadowDepthShader.NeedsFragment(PbrFeatures.AlphaMask).Should().BeTrue();
        ShadowDepthShader.NeedsFragment(PbrFeatures.DitherFade).Should().BeTrue();
        ShadowDepthShader.NeedsFragment(PbrFeatures.Skinned | PbrFeatures.Morphed).Should().BeFalse();
    }

    [Fact]
    public void Source_starts_with_one_constant_per_feature_then_the_body()
    {
        //Act
        string source = ShadowDepthShader.Source(PbrFeatures.AlphaMask | PbrFeatures.Unlit);

        //Assert
        source.Should().StartWith("const SKINNED: bool = false;\nconst MORPHED: bool = false;\nconst ALPHA_MASK: bool = true;\nconst DITHER_FADE: bool = false;\n");
        source.Should().EndWith(ShadowDepthShader.Body);
        source.Should().Contain("fn vs_shadow(").And.Contain("fn fs_shadow(");
        Regex.IsMatch(source, @"array\s*<\s*mat").Should().BeFalse();
    }

    [Fact]
    public void every_variant_compiles_and_builds_its_depth_only_pipeline()
    {
        //Arrange
        gpu.RequireDevice();

        foreach (PbrFeatures variant in ShadowDepthShader.EveryVariant())
        {
            //Act
            using GpuShader shader = ShaderProof.Compile(gpu.Context, ShadowDepthShader.Source(variant), "shadow depth " + variant);
            RenderPipelineBuilder builder = gpu.Context.CreateRenderPipeline(shader)
                .WithLabel("shadow depth " + variant)
                .WithVertexEntry("vs_shadow")
                .WithVertexBuffer(ShaderProof.ModelVertexLayout)
                .WithDepth(TextureFormat.Depth32Float, DepthPreset.ReadWrite, 2, 2f);
            if (ShadowDepthShader.NeedsFragment(variant)) builder.WithFragmentEntry("fs_shadow");
            else builder.WithoutFragment();
            using GpuRenderPipeline pipeline = builder.Build();

            //Assert
            pipeline.ColorFormats.Should().BeEmpty();
            pipeline.DepthFormat.Should().Be(TextureFormat.Depth32Float);
        }
    }
}
