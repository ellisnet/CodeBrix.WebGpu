using System.Text.RegularExpressions;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The water shaders (wave field, the two forms of the water surface, the scene capture), copied from the WebPlatform
/// graphics crate: each compiles on the shipped engine and its entry points build pipelines.
/// </summary>
public class WaterShadersTests : IClassFixture<GraphicsGpuFixture>
{
    private readonly GraphicsGpuFixture gpu;

    public WaterShadersTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    [Fact]
    public void every_water_shader_names_its_entry_points_and_one_sun_map()
    {
        foreach (string entry in new[] { "fn disturb_field(", "fn step_field(", "fn publish_field(" }) WaterShaders.WaveField.Should().Contain(entry);
        foreach (string surface in new[] { WaterShaders.Surface, WaterShaders.SurfaceCascaded })
        {
            surface.Should().Contain("fn vs_main(").And.Contain("fn fs_main(").And.Contain("fn fs_masked(");
            Regex.Matches(surface, @"@group\(3\) @binding\(0\) var sun_map:").Count.Should().Be(1);

            // Both forms sample an array, never a plain 2D depth texture (the shader's sun map says why).
            surface.Should().Contain("var sun_map: texture_depth_2d_array;").And.NotContain("texture_depth_2d;");
            surface.Should().Contain("textureSampleCompareLevel(sun_map, shadow_sampler, uv, layer, depth)");
        }

        foreach (string entry in new[] { "fn vs_main(", "fn fs_single(", "fn fs_multi(" }) WaterShaders.Capture.Should().Contain(entry);
    }

    [Fact]
    public void WaveField_compiles_and_builds_its_three_steps()
    {
        //Arrange
        gpu.RequireDevice();

        //Act
        using GpuShader shader = ShaderProof.Compile(gpu.Context, WaterShaders.WaveField, "wave field");

        //Assert
        foreach (string entry in new[] { "disturb_field", "step_field", "publish_field" }) ShaderProof.ComputeEntry(gpu.Context, shader, entry);
    }

    [Fact]
    public void Surface_compiles_with_one_sun_map_and_builds_both_fragment_stages()
    {
        //Arrange
        gpu.RequireDevice();

        //Act
        using GpuShader shader = ShaderProof.Compile(gpu.Context, WaterShaders.Surface, "water surface");

        //Assert
        foreach (string fragment in new[] { "fs_main", "fs_masked" }) ShaderProof.RenderEntries(gpu.Context, shader, "vs_main", fragment, TextureFormat.RGBA16Float, b => b.WithDepth(TextureFormat.Depth32Float));
    }

    [Fact]
    public void SurfaceCascaded_compiles_with_the_cascades_and_builds_both_fragment_stages()
    {
        //Arrange
        gpu.RequireDevice();

        //Act
        using GpuShader shader = ShaderProof.Compile(gpu.Context, WaterShaders.SurfaceCascaded, "water surface cascaded");

        //Assert
        foreach (string fragment in new[] { "fs_main", "fs_masked" }) ShaderProof.RenderEntries(gpu.Context, shader, "vs_main", fragment, TextureFormat.RGBA16Float, b => b.WithDepth(TextureFormat.Depth32Float));
    }

    [Fact]
    public void Capture_compiles_and_builds_the_single_and_multisampled_reads()
    {
        //Arrange
        gpu.RequireDevice();

        //Act
        using GpuShader shader = ShaderProof.Compile(gpu.Context, WaterShaders.Capture, "water capture");

        //Assert
        ShaderProof.RenderEntries(gpu.Context, shader, "vs_main", "fs_single", TextureFormat.R32Float);
        ShaderProof.RenderEntries(gpu.Context, shader, "vs_main", "fs_multi", TextureFormat.R32Float);
    }
}
