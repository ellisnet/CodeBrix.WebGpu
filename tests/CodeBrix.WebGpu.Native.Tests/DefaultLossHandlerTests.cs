using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// The default device-lost handler (wgpu-native-tools/patches/0027). The test turns the log level of the process up and
/// counts messages that name no device, so it runs alone: every other test that releases a device would add to them.
/// </summary>
[Collection(nameof(RunAloneCollection))]
public unsafe class DefaultLossHandlerTests : IClassFixture<GpuFixture>
{
    private readonly GpuSession gpu;

    public DefaultLossHandlerTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    [Fact]
    public void the_default_handler_logs_a_destroyed_device_once_as_information()
    {
        //Arrange
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0027");
        Device device = GpuSession.RequestDevice(gpu.Instance, gpu.Adapter, null, out string _);
        WebGpu.SetLogLevel(LogLevel.Info);
        int before = EngineProbe.CountLogged("wgpu device destroyed");

        //Act
        WebGpu.DeviceDestroy(device);
        EngineProbe.Poll(device);
        EngineProbe.Poll(device);
        WebGpu.DeviceRelease(device);
        int after = EngineProbe.CountLogged("wgpu device destroyed");
        WebGpu.SetLogLevel(LogLevel.Warn);

        //Assert
        (after - before).Should().Be(1);
    }
}
