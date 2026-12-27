using System;
using System.Linq;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// Colour targets of every kind that wgpu-native-tools/patches/0032 touches (on Vulkan they can also be input
/// attachments, which Skia's Graphite renderer needs) and the multisampled ones it leaves alone: they can be created,
/// drawn to and read. The usage itself shows only to Skia and to Vulkan's validation layer. Every test skips, with the
/// reason, when the machine has no adapter.
/// </summary>
public class ColorTargetTests : IClassFixture<GpuFixture>
{
    // Red is 1, green 0, blue 0, alpha 1 everywhere.
    private const string Red =
        "@vertex fn vs(@builtin(vertex_index) index: u32) -> @builtin(position) vec4f {\n"
        + "    return vec4f(f32((index << 1u) & 2u) * 2.0 - 1.0, f32(index & 2u) * 2.0 - 1.0, 0.0, 1.0);\n"
        + "}\n"
        + "@fragment fn fs() -> @location(0) vec4f { return vec4f(1.0, 0.0, 0.0, 1.0); }\n";

    private readonly GpuSession gpu;

    public ColorTargetTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    private void RequireGpu()
    {
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0032");
        gpu.ClearUncapturedErrors();
    }

    private void ShouldBe(byte[] pixels, params byte[] pixel)
    {
        gpu.UncapturedErrors.Should().BeEmpty();
        pixels.Chunk(pixel.Length).Should().OnlyContain(found => Enumerable.SequenceEqual(found, pixel));
    }

    [Theory]
    [InlineData(TextureFormat.R8Unorm, new byte[] { 255 })]
    [InlineData(TextureFormat.RGBA8Unorm, new byte[] { 255, 0, 0, 255 })]
    [InlineData(TextureFormat.RGBA8UnormSrgb, new byte[] { 255, 0, 0, 255 })]
    [InlineData(TextureFormat.BGRA8Unorm, new byte[] { 0, 0, 255, 255 })]
    [InlineData(TextureFormat.RGBA16Float, new byte[] { 0, 0x3C, 0, 0, 0, 0, 0, 0x3C })]
    public void a_target_of_any_format_is_drawn_to_and_read(TextureFormat format, byte[] pixel)
    {
        //Arrange
        RequireGpu();

        //Act
        byte[] pixels = ColorTargets.Draw(gpu, Red, format, 256u / (uint)pixel.Length, 16, 256);

        //Assert
        ShouldBe(pixels, pixel);
    }

    [Fact]
    public void one_level_of_one_layer_is_drawn_to_and_read()
    {
        //Arrange
        RequireGpu();

        //Act
        byte[] pixels = ColorTargets.Draw(gpu, Red, TextureFormat.RGBA8Unorm, 64, 16, 256, usage: TextureUsage.TextureBinding, mipLevel: 2, layer: 1);

        //Assert
        ShouldBe(pixels, 255, 0, 0, 255);
    }

    [Fact]
    public void a_target_that_is_a_storage_texture_too_is_drawn_to_and_read()
    {
        //Arrange
        RequireGpu();

        //Act
        byte[] pixels = ColorTargets.Draw(
            gpu, Red, TextureFormat.RGBA8Unorm, 64, 16, 256, usage: TextureUsage.TextureBinding | TextureUsage.StorageBinding | TextureUsage.CopyDst);

        //Assert
        ShouldBe(pixels, 255, 0, 0, 255);
    }

    [Fact]
    public void a_multisampled_target_is_resolved_into_one_that_is_not()
    {
        //Arrange
        RequireGpu();

        //Act
        byte[] pixels = ColorTargets.Draw(gpu, Red, TextureFormat.RGBA8Unorm, 64, 16, 256, samples: 4);

        //Assert
        ShouldBe(pixels, 255, 0, 0, 255);
    }
}
