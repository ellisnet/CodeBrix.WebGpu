using System;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// Submissions WebGPU refuses (wgpu-native-tools/patches/0024): the failure is an error of the device, the process
/// lives and the next good submission works. Every test skips, with the reason, when the machine has no adapter.
/// </summary>
public unsafe class QueueSubmitTests : IClassFixture<GpuFixture>
{
    private const ulong Size = 64;

    private readonly GpuSession gpu;

    public QueueSubmitTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    private void RequireGpu()
    {
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0024");
        gpu.ClearUncapturedErrors();
    }

    private static CommandBuffer Record(GpuSession session, Buffer source, Buffer destination)
    {
        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(session.Device, null);
        WebGpu.CommandEncoderCopyBufferToBuffer(encoder, source, 0, destination, 0, Size);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        WebGpu.CommandEncoderRelease(encoder);
        return commands;
    }

    // Submits, releases the command buffer and returns what a validation scope caught.
    private (ErrorType Type, string Message) SubmitInScope(CommandBuffer commands)
    {
        WebGpu.DevicePushErrorScope(gpu.Device, ErrorFilter.Validation);
        WebGpu.QueueSubmit(gpu.Queue, 1, &commands);
        (PopErrorScopeStatus _, ErrorType type, string message) = gpu.PopErrorScope();
        WebGpu.CommandBufferRelease(commands);
        return (type, message);
    }

    private void AssertTheQueueStillWorks()
    {
        Buffer source = gpu.CreateBuffer(BufferUsage.CopySrc | BufferUsage.CopyDst, Size);
        Buffer readback = gpu.CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst, Size);
        ulong value = 0x0123456789ABCDEF;
        WebGpu.QueueWriteBuffer(gpu.Queue, source, 0, &value, sizeof(ulong));
        (ErrorType type, string message) = SubmitInScope(Record(gpu, source, readback));
        MapAsyncStatus mapped = GpuSession.MapRead(gpu.Device, readback, (nuint)Size);
        ulong read = 0;
        if (mapped == MapAsyncStatus.Success) read = *(ulong*)WebGpu.BufferGetConstMappedRange(readback, 0, sizeof(ulong));
        WebGpu.BufferRelease(readback);
        WebGpu.BufferRelease(source);
        type.Should().Be(ErrorType.NoError, message);
        mapped.Should().Be(MapAsyncStatus.Success);
        read.Should().Be(value);
    }

    [Fact]
    public void an_invalid_command_buffer_is_a_validation_error()
    {
        //Arrange
        RequireGpu();
        Buffer source = gpu.CreateBuffer(BufferUsage.CopySrc, Size);
        Buffer notACopyTarget = gpu.CreateBuffer(BufferUsage.CopySrc, Size);
        WebGpu.DevicePushErrorScope(gpu.Device, ErrorFilter.Validation);
        CommandBuffer invalid = Record(gpu, source, notACopyTarget);
        ErrorType finished = gpu.PopErrorScope().Type;

        //Act
        (ErrorType type, string message) = SubmitInScope(invalid);

        //Assert
        finished.Should().Be(ErrorType.Validation);
        type.Should().Be(ErrorType.Validation);
        message.Should().Contain("wgpuQueueSubmit");
        gpu.UncapturedErrors.Should().BeEmpty();
        AssertTheQueueStillWorks();
        WebGpu.BufferRelease(source);
        WebGpu.BufferRelease(notACopyTarget);
    }

    [Fact]
    public void a_command_buffer_submitted_twice_is_a_validation_error()
    {
        //Arrange
        RequireGpu();
        Buffer source = gpu.CreateBuffer(BufferUsage.CopySrc, Size);
        Buffer destination = gpu.CreateBuffer(BufferUsage.CopyDst, Size);
        CommandBuffer commands = Record(gpu, source, destination);
        WebGpu.QueueSubmit(gpu.Queue, 1, &commands);

        //Act
        (ErrorType type, string _) = SubmitInScope(commands);

        //Assert
        type.Should().Be(ErrorType.Validation);
        gpu.UncapturedErrors.Should().BeEmpty();
        AssertTheQueueStillWorks();
        WebGpu.BufferRelease(source);
        WebGpu.BufferRelease(destination);
    }

    [Theory]
    [InlineData("mapped")]
    [InlineData("destroyed")]
    public void work_on_a_mapped_or_destroyed_buffer_is_a_validation_error(string state)
    {
        //Arrange
        RequireGpu();
        Buffer source = gpu.CreateBuffer(BufferUsage.CopySrc, Size);
        Buffer destination = gpu.CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst, Size);
        CommandBuffer commands = Record(gpu, source, destination);
        if (state == "mapped") GpuSession.MapRead(gpu.Device, destination, (nuint)Size).Should().Be(MapAsyncStatus.Success);
        else WebGpu.BufferDestroy(destination);

        //Act
        (ErrorType type, string message) = SubmitInScope(commands);

        //Assert
        type.Should().Be(ErrorType.Validation);
        message.Should().Contain(state);
        gpu.UncapturedErrors.Should().BeEmpty();
        AssertTheQueueStillWorks();
        WebGpu.BufferRelease(source);
        WebGpu.BufferRelease(destination);
    }

    [Fact]
    public void work_on_a_destroyed_texture_is_a_validation_error()
    {
        //Arrange
        RequireGpu();
        TextureDescriptor descriptor = new TextureDescriptor
        {
            Usage = TextureUsage.CopySrc | TextureUsage.CopyDst,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D { Width = 4, Height = 4, DepthOrArrayLayers = 1 },
            Format = TextureFormat.RGBA8Unorm,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        Texture first = WebGpu.DeviceCreateTexture(gpu.Device, &descriptor);
        Texture second = WebGpu.DeviceCreateTexture(gpu.Device, &descriptor);
        TexelCopyTextureInfo source = new TexelCopyTextureInfo { Texture = first, Aspect = TextureAspect.All };
        TexelCopyTextureInfo destination = new TexelCopyTextureInfo { Texture = second, Aspect = TextureAspect.All };
        Extent3D size = descriptor.Size;
        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(gpu.Device, null);
        WebGpu.CommandEncoderCopyTextureToTexture(encoder, &source, &destination, &size);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        WebGpu.CommandEncoderRelease(encoder);
        WebGpu.TextureDestroy(second);

        //Act
        (ErrorType type, string message) = SubmitInScope(commands);

        //Assert
        type.Should().Be(ErrorType.Validation);
        message.Should().Contain("destroyed");
        gpu.UncapturedErrors.Should().BeEmpty();
        AssertTheQueueStillWorks();
        WebGpu.TextureRelease(first);
        WebGpu.TextureRelease(second);
    }

    [Fact]
    public void QueueSubmitForIndex_reports_the_failure_and_its_index_is_one_no_wait_accepts()
    {
        //Arrange
        RequireGpu();
        Buffer source = gpu.CreateBuffer(BufferUsage.CopySrc, Size);
        Buffer destination = gpu.CreateBuffer(BufferUsage.CopyDst, Size);
        CommandBuffer commands = Record(gpu, source, destination);
        WebGpu.BufferDestroy(destination);

        //Act
        ulong index = WebGpu.QueueSubmitForIndex(gpu.Queue, 1, &commands);
        int reported = gpu.UncapturedErrors.Count;
        CodebrixPollResult waited = default;
        WebGpu.CodebrixDevicePoll(gpu.Device, 1, 0, &index, &waited);
        ulong next = WebGpu.QueueSubmitForIndex(gpu.Queue, 0, null);
        CodebrixPollResult waitedForNext = default;
        WebGpu.CodebrixDevicePoll(gpu.Device, 1, 10_000_000_000, &next, &waitedForNext);

        //Assert
        reported.Should().Be(1, "without an error scope the uncaptured-error callback hears it");
        waited.Should().Be(CodebrixPollResult.InvalidSubmissionIndex);
        next.Should().BeGreaterThan(index);
        waitedForNext.Should().Be(CodebrixPollResult.QueueEmpty);
        WebGpu.CommandBufferRelease(commands);
        WebGpu.BufferRelease(source);
        WebGpu.BufferRelease(destination);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void a_released_command_buffer_is_freed_submitted_or_not(bool submit)
    {
        //Arrange
        using GpuSession session = GpuSession.CreateForThisPlatform();
        Assert.SkipWhen(session.SkipReason != null, session.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0024");
        Buffer source = session.CreateBuffer(BufferUsage.CopySrc, Size);
        Buffer destination = session.CreateBuffer(BufferUsage.CopyDst, Size);
        CommandBuffer commands = Record(session, source, destination);

        //Act
        if (submit) WebGpu.QueueSubmit(session.Queue, 1, &commands);
        WebGpu.CommandBufferRelease(commands);
        GlobalReport report = default;
        WebGpu.GenerateReport(session.Instance, &report);

        //Assert
        report.Hub.CommandBuffers.NumKeptFromUser.Should().Be((nuint)0);
        WebGpu.BufferRelease(source);
        WebGpu.BufferRelease(destination);
    }
}
