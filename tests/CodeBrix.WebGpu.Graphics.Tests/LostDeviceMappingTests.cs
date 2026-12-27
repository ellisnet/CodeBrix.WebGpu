using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.WebGpu.Graphics.Interop;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Buffer = CodeBrix.WebGpu.Native.Buffer;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Buffers whose device is lost after they were mapped: the engine then has no mapped memory to give
/// (<c>wgpuBufferGetMappedRange</c> returns null), and everything that reads or writes mapped memory must fail with a
/// <see cref="GraphicsException" />. Every test loses a device of its own.
/// </summary>
public unsafe class LostDeviceMappingTests : IClassFixture<GraphicsGpuFixture>
{
    private const byte Untouched = 0xAB;
    private readonly GraphicsGpuFixture gpu;

    public LostDeviceMappingTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    private GraphicsContext CreateContext(params FeatureName[] features)
    {
        gpu.RequireDevice();
        DeviceLossScript.RequireAbortedMaps();
        return GraphicsContext.Create(new GraphicsContextOptions { RequiredFeatures = features });
    }

    private static byte[] Destination(int size)
    {
        byte[] bytes = new byte[size];
        Array.Fill(bytes, Untouched);
        return bytes;
    }

    [Fact]
    public void Read_with_the_device_lost_while_it_waits_throws_GraphicsException()
    {
        //Arrange
        using GraphicsContext context = CreateContext();
        using GpuBuffer buffer = context.CreateStorageBuffer(4096);
        byte[] bytes = Destination(4096);
        using DeviceLossScript loss = DeviceLossScript.Arm(context.Device, context.Queue);

        //Act
        Action read = () => buffer.Read<byte>(bytes);

        //Assert
        read.Should().Throw<GraphicsException>().WithMessage("*mapped*lost*");
        loss.Fired.Should().BeTrue();
        bytes.Should().OnlyContain(value => value == Untouched);
        context.IsLost.Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Texture_readback_with_the_device_lost_while_it_waits_throws_GraphicsException(bool region)
    {
        //Arrange
        using GraphicsContext context = CreateContext();
        using GpuTexture texture = context.CreateTexture2D(64, 64, TextureFormat.RGBA8Unorm, TextureUsage.CopySrc | TextureUsage.CopyDst);
        byte[] pixels = Destination(64 * 64 * 4);
        using DeviceLossScript loss = DeviceLossScript.Arm(context.Device, context.Queue);

        //Act
        Action read = () =>
        {
            if (region) texture.ReadRegion(TextureRegion.Whole(texture), pixels);
            else texture.ReadPixels(pixels);
        };

        //Assert
        read.Should().Throw<GraphicsException>().WithMessage("*mapped*lost*");
        loss.Fired.Should().BeTrue();
        pixels.Should().OnlyContain(value => value == Untouched);
    }

    [Theory]
    [InlineData(MapMode.Read, BufferUsage.MapRead | BufferUsage.CopyDst)]
    [InlineData(MapMode.Write, BufferUsage.MapWrite | BufferUsage.CopySrc)]
    public void Map_with_the_device_lost_while_it_waits_throws_and_leaves_the_buffer_unmapped(MapMode mode, BufferUsage usage)
    {
        //Arrange
        using GraphicsContext context = CreateContext();
        using GpuBuffer buffer = context.CreateBuffer(4096, usage);
        using DeviceLossScript loss = DeviceLossScript.Arm(context.Device, context.Queue, 0);

        //Act
        Action map = () => buffer.Map(mode);

        //Assert
        map.Should().Throw<GraphicsException>().WithMessage("*mapped*lost*");
        loss.Fired.Should().BeTrue();
        buffer.MapState.Should().Be(BufferMapState.Unmapped);
        buffer.MappedSize.Should().Be(0UL);
    }

    // MapAsync polls on a pool thread at once, so the map can complete before the device is destroyed: then the next
    // device tries again. Whichever comes first, the task ends and the state is right.
    [Fact]
    public void MapAsync_pending_when_the_device_is_destroyed_faults_and_leaves_the_buffer_unmapped()
    {
        //Arrange
        Exception aborted = null;

        //Act
        for (int attempt = 0; attempt < 50 && aborted == null; attempt++)
        {
            using GraphicsContext context = CreateContext();
            using GpuBuffer buffer = context.CreateBuffer(4096, BufferUsage.MapRead | BufferUsage.CopyDst);
            Task mapping = buffer.MapAsync(MapMode.Read);
            Native.WebGpu.DeviceDestroy(context.Device);
            Ended(mapping).Should().BeTrue();
            buffer.MapState.Should().Be(mapping.IsCompletedSuccessfully ? BufferMapState.Mapped : BufferMapState.Unmapped);
            aborted = mapping.Exception?.InnerException;
        }

        //Assert
        aborted.Should().BeOfType<GraphicsException>();
        aborted.Message.Should().Contain("Aborted").And.Contain("lost");
    }

    [Fact]
    public void WhenSubmittedWorkDoneAsync_completes_when_the_device_is_destroyed_meanwhile()
    {
        //Arrange
        using GraphicsContext context = CreateContext();
        using GpuBuffer source = context.CreateStorageBuffer(4096);
        using GpuBuffer target = context.CreateStorageBuffer(4096);
        using (GraphicsFrame frame = context.BeginFrame())
        {
            frame.CopyBuffer(source, 0, target, 0, 4096);
            frame.Submit();
        }

        //Act
        Task done = context.WhenSubmittedWorkDoneAsync();
        context.DestroyDevice();
        bool ended = Ended(done);

        //Assert
        ended.Should().BeTrue();
        done.IsCompletedSuccessfully.Should().BeTrue("the submitted work of a destroyed device still finishes");
    }

    private static bool Ended(Task task) => ((IAsyncResult)task).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(20));

    [Fact]
    public void Mapped_memory_is_refused_once_the_device_is_gone()
    {
        //Arrange
        using GraphicsContext context = CreateContext();
        using GpuBuffer reading = context.CreateBuffer(4096, BufferUsage.MapRead | BufferUsage.CopyDst);
        using GpuBuffer writing = context.CreateMappedBuffer(4096, BufferUsage.CopySrc);
        reading.Map(MapMode.Read);
        byte[] bytes = Destination(4096);

        //Act
        DeviceLossScript.Destroy(context.Device);
        Action range = () => reading.GetMappedRange(0);
        Action span = () => reading.GetMappedSpan<uint>();
        Action read = () => reading.ReadMapped<byte>(bytes, 0);
        Action write = () => writing.WriteMapped<byte>(bytes, 0);

        //Assert
        range.Should().Throw<GraphicsException>().WithMessage("*lost*");
        span.Should().Throw<GraphicsException>();
        read.Should().Throw<GraphicsException>();
        write.Should().Throw<GraphicsException>();
        bytes.Should().OnlyContain(value => value == Untouched);
        reading.Unmap();
        writing.Unmap();
        reading.MapState.Should().Be(BufferMapState.Unmapped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Buffers_mapped_at_creation_are_refused_on_a_destroyed_device(bool polled)
    {
        //Arrange
        using GraphicsContext context = CreateContext();
        using GpuTexture texture = context.CreateTexture2D(64, 64, TextureFormat.RGBA8Unorm, TextureUsage.CopySrc | TextureUsage.CopyDst);
        using GraphicsFrame frame = context.BeginFrame();
        byte[] bytes = Destination(64 * 64 * 4);
        if (polled) DeviceLossScript.Destroy(context.Device);
        else Native.WebGpu.DeviceDestroy(context.Device);

        //Act
        Action mapped = () => context.CreateMappedBuffer(4096, BufferUsage.CopySrc);
        Action initialized = () => context.CreateInitializedBuffer<byte>(bytes, BufferUsage.Vertex);
        Action upload = () => frame.UploadTexture(texture, TextureRegion.Whole(texture), bytes);

        //Assert
        mapped.Should().Throw<GraphicsException>();
        initialized.Should().Throw<GraphicsException>();
        upload.Should().Throw<GraphicsException>();
    }

    [Fact]
    public void Timers_survive_the_loss_of_their_device()
    {
        //Arrange
        gpu.RequireDevice();
        Assert.SkipUnless(gpu.Context.AdapterHasFeature(FeatureName.TimestampQuery), "The GPU lacks timestamp queries.");
        using GraphicsContext context = CreateContext(FeatureName.TimestampQuery);
        using FrameTimer frameTimer = context.CreateFrameTimer();
        using GpuTimer timer = context.CreateTimer(1);
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(16, 16, withDepth: false);
        frameTimer.BeginFrame();
        using (GraphicsFrame frame = context.BeginFrame())
        {
            RenderPassOptions options = new RenderPassOptions { Timestamps = frameTimer.Pass("scene") };
            using (frame.BeginRenderPass(target.View, Color4.Black, null, in options))
            {
            }

            ComputePassOptions compute = new ComputePassOptions { Timestamps = timer.Pass(0) };
            using (frame.BeginComputePass(in compute))
            {
            }

            timer.Resolve(frame);
            frameTimer.EndFrame(frame);
            frame.Submit();
        }

        frameTimer.BeginFrame();   // asks for the map
        for (int attempt = 0; attempt < 5; attempt++)
        {
            context.Poll(true);
            Thread.Sleep(20);   // the map completes on a pool thread
        }

        //Act
        DeviceLossScript.Destroy(context.Device);
        frameTimer.BeginFrame();   // the results are mapped, their memory is gone
        Action read = () => timer.ReadMilliseconds();

        //Assert
        frameTimer.Timings.GpuFrame.Should().BeNull();
        frameTimer.Timings.Frame.Should().Be(1);
        read.Should().Throw<GraphicsException>();
    }

    // Two maps finish in one poll, and the callback of the first disposes the buffer of the second, whose callback then
    // finds no buffer any more.
    [Fact]
    public void A_buffer_disposed_while_its_map_completes_hands_out_nothing()
    {
        //Arrange
        gpu.RequireDevice();
        using GraphicsContext context = CreateContext();
        GpuBuffer second = context.CreateBuffer(64, BufferUsage.MapRead | BufferUsage.CopyDst);
        BufferDescriptor descriptor = new BufferDescriptor { Usage = BufferUsage.MapRead | BufferUsage.CopyDst, Size = 64 };
        Buffer first = Native.WebGpu.DeviceCreateBuffer(context.Device, &descriptor);
        GCHandle handle = GCHandle.Alloc(second);
        BufferMapCallbackInfo info = new BufferMapCallbackInfo { Mode = CallbackMode.AllowSpontaneous, Callback = &DisposeAnotherBuffer, Userdata1 = (void*)GCHandle.ToIntPtr(handle) };

        //Act
        Native.WebGpu.BufferMapAsync(first, MapMode.Read, 0, 64, info);
        Task mapping = second.MapAsync(MapMode.Read);
        context.Poll(true);
        bool ended = Ended(mapping);

        //Assert
        ended.Should().BeTrue();
        second.IsDisposed.Should().BeTrue();
        (mapping.IsCompletedSuccessfully || mapping.Exception.InnerException is GraphicsException).Should().BeTrue();
        Native.WebGpu.BufferRelease(first);
        handle.Free();
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void DisposeAnotherBuffer(MapAsyncStatus status, StringView message, void* userdata1, void* userdata2)
        => ((GpuBuffer)GCHandle.FromIntPtr((IntPtr)userdata1).Target).Dispose();

    // A driver that has really lost its device never lets a wait succeed, so the map callback comes only when the buffer
    // is released, long after the wait gave up. Polling another device gives the same order without breaking a GPU.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_map_callback_that_comes_after_the_wait_gave_up_writes_nowhere(bool lostMeanwhile)
    {
        //Arrange
        using GraphicsContext context = CreateContext();
        using GraphicsContext other = CreateContext();
        BufferDescriptor descriptor = new BufferDescriptor { Usage = BufferUsage.MapRead | BufferUsage.CopyDst, Size = 64 };
        Buffer buffer = Native.WebGpu.DeviceCreateBuffer(context.Device, &descriptor);
        using DeviceLossScript loss = lostMeanwhile ? DeviceLossScript.Arm(context.Device, other.Queue, 0, false) : null;

        //Act
        bool mapped = MapReadDeeperInTheStack(other.Device, buffer, out string message);
        int changed = StackBytesChangedByRelease(buffer);

        //Assert
        (loss?.Fired ?? false).Should().Be(lostMeanwhile);
        mapped.Should().BeFalse();
        message.Should().Contain("did not complete");
        changed.Should().Be(0);
    }

    // The padding keeps the call's variables inside the range StackBytesChangedByRelease looks at.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool MapReadDeeperInTheStack(Device device, Buffer buffer, out string message)
    {
        Span<byte> padding = stackalloc byte[1024];
        padding.Fill(Untouched);
        bool mapped = GpuRequests.MapRead(device, buffer, 64, out message);
        return mapped && padding[0] == Untouched;
    }

    // Fills the stack where the finished call had its variables, releases the buffer (its map callback runs inside)
    // and counts the bytes that changed.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int StackBytesChangedByRelease(Buffer buffer)
    {
        Span<byte> stack = stackalloc byte[4096];
        stack.Fill(Untouched);
        Native.WebGpu.BufferRelease(buffer);
        return stack.Length - stack.ToArray().Count(value => value == Untouched);
    }
}
