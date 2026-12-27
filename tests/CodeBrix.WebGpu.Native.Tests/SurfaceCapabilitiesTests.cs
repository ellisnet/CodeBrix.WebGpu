using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// <c>SurfaceGetCapabilities</c> reports the usages the backend offers with their own bits
/// (wgpu-native-tools/patches/0008: CopyDst was reported as CopySrc, StorageBinding and TransientAttachment were
/// dropped). Uses a real (unmapped) Xlib window: Linux with an X display only, skipped elsewhere.
/// </summary>
public unsafe class SurfaceCapabilitiesTests : IClassFixture<GpuFixture>
{
    private readonly GpuSession gpu;

    public SurfaceCapabilitiesTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    [Fact]
    public void SurfaceGetCapabilities_on_an_X11_window_reports_CopyDst_as_CopyDst()
    {
        //Arrange
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        using XlibWindow window = XlibWindow.OpenOrSkip();
        SurfaceCapabilities capabilities = default;

        //Act
        Surface surface = window.CreateSurface(gpu.Instance);
        Status status = WebGpu.SurfaceGetCapabilities(surface, gpu.Adapter, &capabilities);
        TextureUsage usages = capabilities.Usages;
        if (status == Status.Success) WebGpu.SurfaceCapabilitiesFreeMembers(capabilities);
        WebGpu.SurfaceRelease(surface);

        //Assert
        surface.IsNull.Should().BeFalse();
        status.Should().Be(Status.Success);
        usages.HasFlag(TextureUsage.RenderAttachment).Should().BeTrue();
        // Vulkan swapchains on this class of driver offer TRANSFER_DST; wgpu maps it to COPY_DST.
        usages.HasFlag(TextureUsage.CopyDst).Should().BeTrue(usages.ToString());
    }
}
