using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The effect shaders (glow layer, bloom, particle step), copied from the WebPlatform graphics crate: each compiles on
/// the shipped engine and its entry points build pipelines.
/// </summary>
public class EffectShadersTests : IClassFixture<GraphicsGpuFixture>
{
    private readonly GraphicsGpuFixture gpu;

    public EffectShadersTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    [Fact]
    public void every_effect_shader_names_its_entry_points()
    {
        foreach (string entry in new[] { "fn vs_main(", "fn vs_lit(", "fn vs_oriented(", "fn fs_main(" }) EffectShaders.Glow.Should().Contain(entry);
        foreach (string entry in new[] { "fn vs_main(", "fn fs_bright(", "fn fs_down(", "fn fs_up(" }) EffectShaders.Bloom.Should().Contain(entry);
        EffectShaders.Particles.Should().Contain("fn step_particles(");
    }

    [Fact]
    public void Glow_compiles_and_builds_its_three_vertex_stages()
    {
        //Arrange
        gpu.RequireDevice();
        VertexLayout instance = VertexLayout.Describe(VertexStepMode.Instance).Add(VertexFormat.Float32x4, 0).Add(VertexFormat.Float32x4, 1).Add(VertexFormat.Float32x4, 2).Build();
        VertexLayout axes = VertexLayout.Describe(VertexStepMode.Instance).Add(VertexFormat.Float32x3, 3).Add(VertexFormat.Float32x3, 4).Build();

        //Act
        using GpuShader shader = ShaderProof.Compile(gpu.Context, EffectShaders.Glow, "glow");

        //Assert
        ShaderProof.RenderEntries(gpu.Context, shader, "vs_main", "fs_main", TextureFormat.RGBA16Float, b => b.WithVertexBuffer(instance).WithDepth(TextureFormat.Depth32Float, DepthPreset.ReadOnly));
        ShaderProof.RenderEntries(gpu.Context, shader, "vs_lit", "fs_main", TextureFormat.RGBA16Float, b => b.WithVertexBuffer(instance));
        ShaderProof.RenderEntries(gpu.Context, shader, "vs_oriented", "fs_main", TextureFormat.RGBA16Float, b => b.WithVertexBuffer(instance).WithVertexBuffer(axes));
    }

    [Fact]
    public void Bloom_compiles_and_builds_its_three_steps()
    {
        //Arrange
        gpu.RequireDevice();

        //Act
        using GpuShader shader = ShaderProof.Compile(gpu.Context, EffectShaders.Bloom, "bloom");

        //Assert
        foreach (string fragment in new[] { "fs_bright", "fs_down", "fs_up" }) ShaderProof.RenderEntries(gpu.Context, shader, "vs_main", fragment, TextureFormat.RGBA16Float);
    }

    [Fact]
    public void Particles_compiles_and_builds_its_step()
    {
        //Arrange
        gpu.RequireDevice();

        //Act
        using GpuShader shader = ShaderProof.Compile(gpu.Context, EffectShaders.Particles, "particles");

        //Assert
        ShaderProof.ComputeEntry(gpu.Context, shader, "step_particles");
    }
}
