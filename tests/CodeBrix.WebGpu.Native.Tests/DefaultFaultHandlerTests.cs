using System;
using System.Collections.Generic;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// A device without fault callbacks (wgpu-native-tools/patches/0016): its uncaptured errors and its loss are written
/// to the engine's log, the process lives, and fault listeners still hear both. Also the memory budget that loses a
/// device (patches/0025). Every test skips, with the reason, when the machine has no adapter.
/// </summary>
public unsafe class DefaultFaultHandlerTests : IClassFixture<GpuFixture>
{
    private readonly GpuSession gpu;

    public DefaultFaultHandlerTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    private void RequireGpu()
    {
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0016");
    }

    private Device RequestPlainDevice(bool withDescriptor)
    {
        DeviceDescriptor descriptor = default;
        Device device = GpuSession.RequestDevice(gpu.Instance, gpu.Adapter, withDescriptor ? &descriptor : null, out string message);
        Assert.False(device.IsNull, message);
        return device;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void an_uncaptured_error_without_a_callback_is_logged(bool withDescriptor)
    {
        //Arrange
        RequireGpu();
        string label = "uncaptured-without-callback-" + withDescriptor;
        Device device = RequestPlainDevice(withDescriptor);

        //Act
        EngineProbe.ProvokeValidationError(device, label);
        CodebrixPollResult poll = EngineProbe.Poll(device);

        //Assert
        EngineProbe.Logged("uncaptured error", label).Should().BeTrue();
        poll.Should().Be(CodebrixPollResult.QueueEmpty);
        WebGpu.DeviceRelease(device);
    }

    [Fact]
    public void an_uncaptured_error_of_an_adopted_device_is_logged()
    {
        //Arrange
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Adoption is exercised on Linux (Vulkan).");
        RequireGpu();
        Device device = EngineProbe.AdoptVulkanDevice(gpu, out Instance instance, out Adapter adapter);

        //Act
        EngineProbe.ProvokeValidationError(device, "uncaptured-on-adopted-device");

        //Assert
        EngineProbe.Logged("uncaptured error", "uncaptured-on-adopted-device").Should().BeTrue();
        WebGpu.DeviceRelease(device);
        WebGpu.AdapterRelease(adapter);
        WebGpu.InstanceRelease(instance);
    }

    [Fact]
    public void a_fault_listener_hears_an_error_before_the_default_handler_logs_it()
    {
        //Arrange
        RequireGpu();
        const string label = "uncaptured-with-listener";
        Device device = RequestPlainDevice(false);
        List<(ErrorType Type, string Message, bool LoggedThen)> seen = new List<(ErrorType, string, bool)>();

        //Act
        using (WebGpuFaultListener listener = WebGpuFaultListener.Attach(device))
        {
            listener.UncapturedError += (type, message) => seen.Add((type, message, EngineProbe.Logged("uncaptured error", label)));
            EngineProbe.ProvokeValidationError(device, label);
        }

        //Assert
        seen.Should().ContainSingle();
        seen[0].Type.Should().Be(ErrorType.Validation);
        seen[0].Message.Should().Contain(label);
        seen[0].LoggedThen.Should().BeFalse("listeners run before the default handler");
        EngineProbe.Logged("uncaptured error", label).Should().BeTrue();
        WebGpu.DeviceRelease(device);
    }

    [Fact]
    public void a_lost_device_without_a_callback_is_logged_heard_by_listeners_and_can_be_released()
    {
        //Arrange
        RequireGpu();
        EngineProbe.RequirePatch("0024");
        EngineProbe.RequirePatch("0025");
        EngineProbe.RequireMemoryBudget(gpu);
        Device device = EngineProbe.RequestDoomedDevice(null, out Instance instance, out Adapter adapter);
        Queue queue = WebGpu.DeviceGetQueue(device);
        int lost = 0;
        List<string> errors = new List<string>();

        //Act
        using (WebGpuFaultListener listener = WebGpuFaultListener.Attach(device))
        {
            listener.DeviceLost += (_, _) => lost++;
            listener.UncapturedError += (_, message) => errors.Add(message);
            WebGpu.QueueSubmit(queue, 0, null);   // over the budget: this submission loses the device
            WebGpu.QueueSubmit(queue, 0, null);   // an error of the lost device
            WebGpu.CommandEncoderRelease(WebGpu.DeviceCreateCommandEncoder(device, null));   // fails with the loss itself
        }

        WebGpu.QueueRelease(queue);
        WebGpu.DeviceRelease(device);

        //Assert
        errors.Should().NotBeEmpty();
        errors[0].Should().Contain("wgpuQueueSubmit");
        lost.Should().Be(1);
        EngineProbe.Logged("device lost").Should().BeTrue();
        WebGpu.AdapterRelease(adapter);
        WebGpu.InstanceRelease(instance);
    }
}
