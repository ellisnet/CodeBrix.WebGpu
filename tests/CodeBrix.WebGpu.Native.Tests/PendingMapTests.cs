using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// Buffer maps whose device goes away (wgpu-native-tools/patches/0041): one that is still pending is aborted, however the
/// device is lost; one that has completed keeps its result, without its memory. Every test skips, with the reason, when
/// the machine has no adapter.
/// </summary>
public unsafe class PendingMapTests : IClassFixture<GpuFixture>
{
    private const int Size = 64;

    private readonly GpuSession gpu;

    public PendingMapTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    // A device, a buffer the GPU writes and one it does not, and what their callbacks said.
    private sealed class Scene : IDisposable
    {
        private GCHandle self;

        public Scene(Device device)
        {
            self = GCHandle.Alloc(this);
            Device = device;
            Queue = WebGpu.DeviceGetQueue(device);
            Written = CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst);
            Idle = CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst);
        }

        public Device Device { get; private set; }

        public Queue Queue { get; }

        public Buffer Written { get; }

        public Buffer Idle { get; }

        public List<string> Events { get; } = new List<string>();

        public List<string> Messages { get; } = new List<string>();

        private void* Userdata => (void*)GCHandle.ToIntPtr(self);

        private Buffer CreateBuffer(BufferUsage usage)
        {
            BufferDescriptor descriptor = new BufferDescriptor { Usage = usage, Size = Size };
            return WebGpu.DeviceCreateBuffer(Device, &descriptor);
        }

        public void Submit()
        {
            Buffer source = CreateBuffer(BufferUsage.CopySrc);
            CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(Device, null);
            WebGpu.CommandEncoderCopyBufferToBuffer(encoder, source, 0, Written, 0, Size);
            CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
            WebGpu.QueueSubmit(Queue, 1, &commands);
            WebGpu.CommandBufferRelease(commands);
            WebGpu.CommandEncoderRelease(encoder);
            WebGpu.BufferRelease(source);
        }

        public void Map(Buffer buffer)
        {
            BufferMapCallbackInfo info = new BufferMapCallbackInfo { Mode = CallbackMode.AllowProcessEvents, Callback = &OnMapped, Userdata1 = Userdata };
            WebGpu.BufferMapAsync(buffer, MapMode.Read, 0, Size, info);
        }

        public void AskForWorkDone()
        {
            QueueWorkDoneCallbackInfo info = new QueueWorkDoneCallbackInfo { Mode = CallbackMode.AllowProcessEvents, Callback = &OnWorkDone, Userdata1 = Userdata };
            WebGpu.QueueOnSubmittedWorkDone(Queue, info);
        }

        public void ReleaseDevice()
        {
            Device device = Device;
            Device = Device.Null;
            WebGpu.DeviceRelease(device);
        }

        public void Dispose()
        {
            WebGpu.BufferRelease(Written);
            WebGpu.BufferRelease(Idle);
            WebGpu.QueueRelease(Queue);
            if (!Device.IsNull) ReleaseDevice();
            self.Free();
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void OnMapped(MapAsyncStatus status, StringView message, void* userdata1, void* userdata2)
        {
            Scene scene = (Scene)GCHandle.FromIntPtr((IntPtr)userdata1).Target;
            scene.Events.Add("map " + status);
            scene.Messages.Add(WgpuString.ToManaged(message) ?? string.Empty);
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void OnWorkDone(QueueWorkDoneStatus status, StringView message, void* userdata1, void* userdata2)
            => ((Scene)GCHandle.FromIntPtr((IntPtr)userdata1).Target).Events.Add("work done " + status);
    }

    private void RequireGpu()
    {
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0041");
    }

    private Scene CreateScene()
    {
        RequireGpu();
        Device device = GpuSession.RequestDevice(gpu.Instance, gpu.Adapter, null, out string message);
        Assert.False(device.IsNull, message);
        return new Scene(device);
    }

    private static IntPtr Range(Buffer buffer) => (IntPtr)WebGpu.BufferGetConstMappedRange(buffer, 0, Size);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void a_map_pending_when_the_device_is_destroyed_is_aborted(bool byTheLastRelease)
    {
        //Arrange
        using Scene scene = CreateScene();
        scene.Submit();
        scene.Map(scene.Idle);
        scene.Map(scene.Written);
        scene.AskForWorkDone();

        //Act
        if (byTheLastRelease)
        {
            scene.ReleaseDevice();
        }
        else
        {
            WebGpu.DeviceDestroy(scene.Device);
            EngineProbe.Poll(scene.Device);
        }

        //Assert
        scene.Events.Should().Equal("map Aborted", "map Aborted", "work done Success");
        scene.Messages.Should().OnlyContain(message => message.Contains("destroyed or lost"));
        WebGpu.BufferGetMapState(scene.Idle).Should().Be(BufferMapState.Unmapped);
        WebGpu.BufferGetMapState(scene.Written).Should().Be(BufferMapState.Unmapped);
        Range(scene.Idle).Should().Be(IntPtr.Zero);
    }

    [Fact]
    public void a_map_pending_at_a_real_loss_is_aborted()
    {
        //Arrange
        RequireGpu();
        EngineProbe.RequireMemoryBudget(gpu);
        Device device = EngineProbe.RequestDoomedDevice(null, out Instance instance, out Adapter adapter);
        Scene scene = new Scene(device);
        scene.Map(scene.Idle);

        //Act
        EngineProbe.Poll(device);   // over the budget: this poll loses the device
        EngineProbe.Poll(device);

        //Assert
        scene.Events.Should().Equal("map Aborted");
        WebGpu.BufferGetMapState(scene.Idle).Should().Be(BufferMapState.Unmapped);
        scene.Dispose();
        WebGpu.AdapterRelease(adapter);
        WebGpu.InstanceRelease(instance);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void a_map_that_completed_before_the_loss_keeps_its_result_but_not_its_memory(bool byTheLastRelease)
    {
        //Arrange
        using Scene scene = CreateScene();
        scene.Submit();
        scene.Map(scene.Written);
        EngineProbe.Poll(scene.Device);
        IntPtr before = Range(scene.Written);

        //Act
        if (byTheLastRelease)
        {
            scene.ReleaseDevice();
        }
        else
        {
            WebGpu.DeviceDestroy(scene.Device);
            EngineProbe.Poll(scene.Device);
        }

        //Assert
        before.Should().NotBe(IntPtr.Zero);
        scene.Events.Should().Equal("map Success");
        scene.Messages.Should().Equal(string.Empty);
        Range(scene.Written).Should().Be(IntPtr.Zero);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void a_map_ended_by_unmap_or_release_is_aborted_once(bool byRelease)
    {
        //Arrange
        using Scene scene = CreateScene();
        BufferDescriptor descriptor = new BufferDescriptor { Usage = BufferUsage.MapRead | BufferUsage.CopyDst, Size = Size };
        Buffer buffer = WebGpu.DeviceCreateBuffer(scene.Device, &descriptor);
        scene.Map(buffer);

        //Act
        if (!byRelease) WebGpu.BufferUnmap(buffer);
        List<string> unmapped = new List<string>(scene.Events);
        WebGpu.BufferRelease(buffer);
        List<string> released = new List<string>(scene.Events);
        scene.ReleaseDevice();

        //Assert
        unmapped.Should().Equal(byRelease ? [] : ["map Aborted"]);
        released.Should().Equal("map Aborted");
        scene.Events.Should().Equal(released);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void a_map_asked_for_after_the_loss_is_refused_inside_the_call(bool afterTheLastRelease)
    {
        //Arrange
        using Scene scene = CreateScene();
        if (afterTheLastRelease) scene.ReleaseDevice();
        else WebGpu.DeviceDestroy(scene.Device);

        //Act
        scene.Map(scene.Idle);

        //Assert
        scene.Events.Should().Equal("map Error");
        scene.Messages[0].Should().Contain("lost");
        WebGpu.BufferGetMapState(scene.Idle).Should().Be(BufferMapState.Unmapped);
    }
}
