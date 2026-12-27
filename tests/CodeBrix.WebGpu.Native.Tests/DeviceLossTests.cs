using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// The device-lost callback (wgpu-native-tools/patches/0027): it runs once per device, with the reason webgpu.h gives
/// for a destroyed, a released and a really lost device and for a released instance; the default handler and the fault
/// listeners hear every loss once too. Every test skips, with the reason, when the machine has no adapter.
/// </summary>
public unsafe class DeviceLossTests : IClassFixture<GpuFixture>
{
    private readonly GpuSession gpu;

    public DeviceLossTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    // One device with callbacks that write down what they hear.
    private sealed class Observed : IDisposable
    {
        private GCHandle self;

        public Observed() => self = GCHandle.Alloc(this);

        public Device Device { get; set; }

        public List<string> Events { get; } = new List<string>();

        public List<string> Messages { get; } = new List<string>();

        // Runs inside the device-lost callback.
        public Action OnLost { get; set; }

        public DeviceDescriptor Descriptor()
        {
            DeviceDescriptor descriptor = default;
            descriptor.DeviceLostCallbackInfo.Mode = CallbackMode.AllowProcessEvents;
            descriptor.DeviceLostCallbackInfo.Callback = &OnDeviceLost;
            descriptor.DeviceLostCallbackInfo.Userdata2 = (void*)GCHandle.ToIntPtr(self);
            descriptor.UncapturedErrorCallbackInfo.Callback = &OnUncapturedError;
            descriptor.UncapturedErrorCallbackInfo.Userdata1 = (void*)GCHandle.ToIntPtr(self);
            return descriptor;
        }

        public void Release()
        {
            Device device = Device;
            Device = Device.Null;
            WebGpu.DeviceRelease(device);
        }

        public void Dispose()
        {
            if (!Device.IsNull) Release();
            self.Free();
        }
    }

    private Observed RequestObserved(Instance instance, Adapter adapter)
    {
        Observed observed = new Observed();
        DeviceDescriptor descriptor = observed.Descriptor();
        observed.Device = GpuSession.RequestDevice(instance, adapter, &descriptor, out string message);
        Assert.False(observed.Device.IsNull, message);
        return observed;
    }

    private Observed RequestObserved()
    {
        RequireGpu();
        return RequestObserved(gpu.Instance, gpu.Adapter);
    }

    private void RequireGpu()
    {
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0027");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void a_destroyed_device_is_reported_once(bool boundedPoll)
    {
        //Arrange
        using Observed observed = RequestObserved();

        //Act
        WebGpu.DeviceDestroy(observed.Device);
        WebGpu.DeviceDestroy(observed.Device);
        for (int round = 0; round < 3; round++)
        {
            if (boundedPoll) EngineProbe.Poll(observed.Device);
            else WebGpu.InstanceProcessEvents(gpu.Instance);
        }

        List<string> polled = new List<string>(observed.Events);
        observed.Release();

        //Assert
        polled.Should().Equal("lost Destroyed device");
        observed.Messages.Should().ContainSingle().Which.Should().NotBeNullOrEmpty();
        observed.Events.Should().Equal(polled);
    }

    [Fact]
    public void releasing_a_device_destroys_it_and_reports_that_without_a_device()
    {
        //Arrange
        using Observed observed = RequestObserved();
        Queue queue = WebGpu.DeviceGetQueue(observed.Device);

        //Act
        observed.Release();
        List<string> released = new List<string>(observed.Events);
        WebGpu.QueueSubmit(queue, 0, null);   // the queue has lost its device
        WebGpu.InstanceProcessEvents(gpu.Instance);
        WebGpu.QueueRelease(queue);

        //Assert
        released.Should().Equal("lost Destroyed null");
        observed.Events.Should().Equal(released, "no callback runs after the device-lost callback");
    }

    [Fact]
    public void only_the_destroyed_device_of_an_instance_is_reported()
    {
        //Arrange
        using Observed destroyed = RequestObserved();
        using Observed other = RequestObserved();

        //Act
        WebGpu.DeviceDestroy(destroyed.Device);
        WebGpu.InstanceProcessEvents(gpu.Instance);
        CodebrixPollResult poll = EngineProbe.Poll(other.Device);

        //Assert
        destroyed.Events.Should().ContainSingle();
        other.Events.Should().BeEmpty();
        poll.Should().Be(CodebrixPollResult.QueueEmpty);
    }

    [Fact]
    public void a_real_loss_is_reported_once_with_its_reason_and_the_callback_may_use_the_engine()
    {
        //Arrange
        RequireGpu();
        EngineProbe.RequireMemoryBudget(gpu);
        using Observed observed = new Observed();
        DeviceDescriptor descriptor = observed.Descriptor();
        observed.Device = EngineProbe.RequestDoomedDevice(&descriptor, out Instance instance, out Adapter adapter);
        Queue queue = WebGpu.DeviceGetQueue(observed.Device);
        BufferDescriptor bufferDescriptor = new BufferDescriptor { Usage = BufferUsage.CopyDst, Size = 16 };
        Buffer buffer = WebGpu.DeviceCreateBuffer(observed.Device, &bufferDescriptor);
        observed.OnLost = () =>
        {
            WebGpu.BufferDestroy(buffer);
            WebGpu.BufferRelease(buffer);
            WebGpu.InstanceProcessEvents(instance);
        };

        //Act
        WebGpu.QueueSubmit(queue, 0, null);   // over the budget: this submission loses the device
        List<string> lost = new List<string>(observed.Events);
        WebGpu.QueueSubmit(queue, 0, null);
        WebGpu.CommandEncoderRelease(WebGpu.DeviceCreateCommandEncoder(observed.Device, null));
        EngineProbe.ProvokeValidationError(observed.Device, "error-of-a-lost-device");
        EngineProbe.Poll(observed.Device);
        WebGpu.InstanceProcessEvents(instance);
        observed.Release();

        //Assert
        lost.Should().Equal("lost Unknown device");
        observed.Messages[0].Should().NotBeNullOrEmpty();
        observed.Events.Should().Equal(lost, "no callback runs after the device-lost callback");
        EngineProbe.Logged("error of a lost device").Should().BeTrue();
        WebGpu.QueueRelease(queue);
        WebGpu.AdapterRelease(adapter);
        WebGpu.InstanceRelease(instance);
    }

    [Fact]
    public void releasing_the_instance_first_cancels_the_callback_for_good()
    {
        //Arrange
        RequireGpu();
        GpuSession owner = GpuSession.CreateForThisPlatform();
        Instance instance = owner.Instance;
        using Observed observed = RequestObserved(instance, owner.Adapter);

        //Act
        owner.Dispose();   // the last reference of the instance
        List<string> cancelled = new List<string>(observed.Events);
        WebGpu.DeviceDestroy(observed.Device);
        WebGpu.DevicePoll(observed.Device, 1, null);
        observed.Release();

        //Assert
        cancelled.Should().Equal("lost CallbackCancelled device");
        observed.Events.Should().Equal(cancelled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void a_fault_listener_hears_the_loss_once_after_the_callback(bool instanceReleasedFirst)
    {
        //Arrange
        RequireGpu();
        GpuSession owner = GpuSession.CreateForThisPlatform();
        using Observed observed = RequestObserved(owner.Instance, owner.Adapter);
        string first = "lost Destroyed device";

        //Act
        using (WebGpuFaultListener listener = WebGpuFaultListener.Attach(observed.Device))
        {
            listener.DeviceLost += (reason, _) => observed.Events.Add("listener " + reason);
            if (instanceReleasedFirst)
            {
                owner.Dispose();
                first = "lost CallbackCancelled device";
            }

            WebGpu.DeviceDestroy(observed.Device);
            EngineProbe.Poll(observed.Device);
            EngineProbe.Poll(observed.Device);
        }

        observed.Release();
        if (!instanceReleasedFirst) owner.Dispose();

        //Assert
        observed.Events.Should().Equal(first, "listener Destroyed");
    }

    [Fact]
    public void a_fault_listener_still_hears_the_errors_of_a_lost_device()
    {
        //Arrange
        using Observed observed = RequestObserved();
        WebGpu.DeviceDestroy(observed.Device);

        //Act
        using (WebGpuFaultListener listener = WebGpuFaultListener.Attach(observed.Device))
        {
            listener.UncapturedError += (type, _) => observed.Events.Add("listener " + type);
            WebGpu.InstanceProcessEvents(gpu.Instance);
            EngineProbe.ProvokeValidationError(observed.Device, "error-after-the-loss");
        }

        //Assert
        observed.Events.Should().Equal("lost Destroyed device", "listener Validation");
    }

    [Fact]
    public void the_loss_of_an_adopted_device_reaches_a_fault_listener_once()
    {
        //Arrange
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Adoption is exercised on Linux (Vulkan).");
        RequireGpu();
        Device device = EngineProbe.AdoptVulkanDevice(gpu, out Instance instance, out Adapter adapter);
        List<DeviceLostReason> lost = new List<DeviceLostReason>();

        //Act
        using (WebGpuFaultListener listener = WebGpuFaultListener.Attach(device))
        {
            listener.DeviceLost += (reason, _) => lost.Add(reason);
            WebGpu.DeviceDestroy(device);
            WebGpu.InstanceProcessEvents(instance);
            WebGpu.InstanceProcessEvents(instance);
        }

        WebGpu.DeviceRelease(device);
        WebGpu.AdapterRelease(adapter);
        WebGpu.InstanceRelease(instance);

        //Assert
        lost.Should().Equal(DeviceLostReason.Destroyed);
        EngineProbe.Poll(gpu.Device).Should().Be(CodebrixPollResult.QueueEmpty, "the VkDevice is still its owner's");
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnDeviceLost(Device* device, DeviceLostReason reason, StringView message, void* userdata1, void* userdata2)
    {
        Observed observed = (Observed)GCHandle.FromIntPtr((IntPtr)userdata2).Target;
        string about = device->IsNull ? "null" : *device == observed.Device ? "device" : "another device";
        observed.Events.Add("lost " + reason + " " + about);
        observed.Messages.Add(WgpuString.ToManaged(message));
        observed.OnLost?.Invoke();
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnUncapturedError(Device* device, ErrorType type, StringView message, void* userdata1, void* userdata2)
        => ((Observed)GCHandle.FromIntPtr((IntPtr)userdata1).Target).Events.Add("error " + type);
}
