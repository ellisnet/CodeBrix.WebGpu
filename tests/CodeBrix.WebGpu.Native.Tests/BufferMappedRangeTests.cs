using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// A buffer's map state and the four mapped-range functions, their refusals included
/// (wgpu-native-tools/patches/0021). Every test skips, with the reason, when the machine has no adapter.
/// </summary>
public unsafe class BufferMappedRangeTests : IClassFixture<GpuFixture>
{
    private const int Size = 64;

    private readonly GpuSession gpu;

    public BufferMappedRangeTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    private void RequireGpu()
    {
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0021");
        gpu.ClearUncapturedErrors();
    }

    private Buffer CreateMapped(BufferUsage usage)
    {
        BufferDescriptor descriptor = new BufferDescriptor { Usage = usage, Size = Size, MappedAtCreation = 1 };
        return WebGpu.DeviceCreateBuffer(gpu.Device, &descriptor);
    }

    // Starts a map without waiting for it; the callback stores its status.
    private static void StartMap(Buffer buffer, MapMode mode, uint* status)
    {
        BufferMapCallbackInfo info = new BufferMapCallbackInfo { Mode = CallbackMode.AllowProcessEvents, Callback = &OnMapped, Userdata1 = status };
        WebGpu.BufferMapAsync(buffer, mode, 0, Size, info);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnMapped(MapAsyncStatus status, StringView message, void* userdata1, void* userdata2) => *(uint*)userdata1 = (uint)status;

    [Fact]
    public void BufferGetMapState_follows_a_map_from_request_to_unmap()
    {
        //Arrange
        RequireGpu();
        Buffer buffer = gpu.CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst, Size);
        uint status = 0;

        //Act
        BufferMapState before = WebGpu.BufferGetMapState(buffer);
        StartMap(buffer, MapMode.Read, &status);
        BufferMapState requested = WebGpu.BufferGetMapState(buffer);
        EngineProbe.Poll(gpu.Device);
        BufferMapState finished = WebGpu.BufferGetMapState(buffer);
        WebGpu.BufferUnmap(buffer);
        BufferMapState unmapped = WebGpu.BufferGetMapState(buffer);

        //Assert
        before.Should().Be(BufferMapState.Unmapped);
        requested.Should().Be(BufferMapState.Pending);
        ((MapAsyncStatus)status).Should().Be(MapAsyncStatus.Success);
        finished.Should().Be(BufferMapState.Mapped);
        unmapped.Should().Be(BufferMapState.Unmapped);
        WebGpu.BufferRelease(buffer);
    }

    [Fact]
    public void BufferGetMapState_after_a_cancelled_a_refused_and_a_second_map()
    {
        //Arrange
        RequireGpu();
        Buffer buffer = gpu.CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst, Size);
        Buffer unmappable = gpu.CreateBuffer(BufferUsage.CopyDst, Size);
        uint first = 0;
        uint second = 0;
        uint third = 0;
        uint refused = 0;

        //Act
        StartMap(buffer, MapMode.Read, &first);
        WebGpu.BufferUnmap(buffer);
        BufferMapState cancelled = WebGpu.BufferGetMapState(buffer);
        StartMap(buffer, MapMode.Read, &second);
        WebGpu.DevicePushErrorScope(gpu.Device, ErrorFilter.Validation);
        StartMap(buffer, MapMode.Read, &third);
        BufferMapState stillPending = WebGpu.BufferGetMapState(buffer);
        StartMap(unmappable, MapMode.Read, &refused);
        ErrorType captured = gpu.PopErrorScope().Type;
        BufferMapState refusedState = WebGpu.BufferGetMapState(unmappable);
        EngineProbe.Poll(gpu.Device);
        BufferMapState mapped = WebGpu.BufferGetMapState(buffer);
        WebGpu.BufferDestroy(buffer);
        BufferMapState destroyed = WebGpu.BufferGetMapState(buffer);

        //Assert
        ((MapAsyncStatus)first).Should().Be(MapAsyncStatus.Aborted);
        cancelled.Should().Be(BufferMapState.Unmapped);
        ((MapAsyncStatus)third).Should().Be(MapAsyncStatus.Error);
        stillPending.Should().Be(BufferMapState.Pending);
        ((MapAsyncStatus)refused).Should().Be(MapAsyncStatus.Error);
        refusedState.Should().Be(BufferMapState.Unmapped);
        captured.Should().Be(ErrorType.Validation);
        ((MapAsyncStatus)second).Should().Be(MapAsyncStatus.Success);
        mapped.Should().Be(BufferMapState.Mapped);
        destroyed.Should().Be(BufferMapState.Unmapped);
        WebGpu.BufferRelease(unmappable);
        WebGpu.BufferRelease(buffer);
    }

    [Fact]
    public void the_mapped_range_functions_refuse_a_buffer_that_is_not_mapped()
    {
        //Arrange
        RequireGpu();
        Buffer buffer = gpu.CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst, Size);
        ulong data = 0;

        //Act
        IntPtr range = (IntPtr)WebGpu.BufferGetMappedRange(buffer, 0, Size);
        IntPtr constRange = (IntPtr)WebGpu.BufferGetConstMappedRange(buffer, 0, Constants.WholeMapSize);
        Status read = WebGpu.BufferReadMappedRange(buffer, 0, &data, sizeof(ulong));
        Status write = WebGpu.BufferWriteMappedRange(buffer, 0, &data, sizeof(ulong));

        //Assert
        range.Should().Be(IntPtr.Zero);
        constRange.Should().Be(IntPtr.Zero);
        read.Should().Be(Status.Error);
        write.Should().Be(Status.Error);
        gpu.UncapturedErrors.Should().BeEmpty("webgpu.h: a refused range is logged, it is not a device error");
        EngineProbe.Logged("wgpuBufferGetMappedRange", "not mapped").Should().BeTrue();
        EngineProbe.Logged("wgpuBufferGetConstMappedRange", "not mapped").Should().BeTrue();
        WebGpu.BufferRelease(buffer);
    }

    [Theory]
    [InlineData(4, 4)]
    [InlineData(0, 6)]
    [InlineData(0, Size + 4)]
    [InlineData(Size + 8, 4)]
    public void the_mapped_range_functions_refuse_a_misaligned_or_outside_range(int offset, int size)
    {
        //Arrange
        RequireGpu();
        Buffer buffer = CreateMapped(BufferUsage.CopySrc);
        byte* data = stackalloc byte[Size + 8];

        //Act
        IntPtr range = (IntPtr)WebGpu.BufferGetMappedRange(buffer, (nuint)offset, (nuint)size);
        IntPtr constRange = (IntPtr)WebGpu.BufferGetConstMappedRange(buffer, (nuint)offset, (nuint)size);
        Status read = WebGpu.BufferReadMappedRange(buffer, (nuint)offset, data, (nuint)size);
        Status write = WebGpu.BufferWriteMappedRange(buffer, (nuint)offset, data, (nuint)size);

        //Assert
        range.Should().Be(IntPtr.Zero);
        constRange.Should().Be(IntPtr.Zero);
        read.Should().Be(Status.Error);
        write.Should().Be(Status.Error);
        WebGpu.BufferRelease(buffer);
    }

    [Fact]
    public void BufferWriteMappedRange_and_BufferReadMappedRange_copy_the_data()
    {
        //Arrange
        RequireGpu();
        byte[] written = Enumerable.Range(0, Size).Select(i => (byte)(i * 3)).ToArray();
        byte[] read = new byte[Size - 8];
        byte[] own = new byte[Size];
        Buffer upload = CreateMapped(BufferUsage.CopySrc);
        Buffer readback = gpu.CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst, Size);
        BufferMapState atCreation = WebGpu.BufferGetMapState(upload);

        //Act
        Status writeStatus;
        Status ownStatus;
        Status wholeStatus;
        fixed (byte* source = written)
        fixed (byte* target = own)
        {
            writeStatus = WebGpu.BufferWriteMappedRange(upload, 0, source, Size);
            ownStatus = WebGpu.BufferReadMappedRange(upload, 0, target, Size);
            wholeStatus = WebGpu.BufferReadMappedRange(upload, 0, target, Constants.WholeMapSize);
        }

        WebGpu.BufferUnmap(upload);
        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(gpu.Device, null);
        WebGpu.CommandEncoderCopyBufferToBuffer(encoder, upload, 0, readback, 0, Size);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        WebGpu.QueueSubmit(gpu.Queue, 1, &commands);
        MapAsyncStatus mapped = GpuSession.MapRead(gpu.Device, readback, Size);
        Status readStatus;
        Status refusedWrite;
        fixed (byte* target = read)
        {
            readStatus = WebGpu.BufferReadMappedRange(readback, 8, target, Size - 8);
            refusedWrite = WebGpu.BufferWriteMappedRange(readback, 8, target, Size - 8);
        }

        //Assert
        atCreation.Should().Be(BufferMapState.Mapped);
        writeStatus.Should().Be(Status.Success);
        ownStatus.Should().Be(Status.Success);
        own.Should().Equal(written);
        wholeStatus.Should().Be(Status.Error, "webgpu.h does not accept WGPU_WHOLE_MAP_SIZE here");
        mapped.Should().Be(MapAsyncStatus.Success);
        readStatus.Should().Be(Status.Success);
        read.Should().Equal(written.Skip(8));
        refusedWrite.Should().Be(Status.Error, "the buffer is mapped for reading");
        gpu.UncapturedErrors.Should().BeEmpty();
        WebGpu.CommandBufferRelease(commands);
        WebGpu.CommandEncoderRelease(encoder);
        WebGpu.BufferRelease(readback);
        WebGpu.BufferRelease(upload);
    }
}
