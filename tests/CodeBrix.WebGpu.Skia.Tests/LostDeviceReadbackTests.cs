using System;
using System.Linq;
using System.Runtime.CompilerServices;
using CodeBrix.WebGpu.Native;
using CodeBrix.WebGpu.Skia.Interop;
using SilverAssertions;
using SkiaSharp;
using Xunit;
using Buffer = CodeBrix.WebGpu.Native.Buffer;

namespace CodeBrix.WebGpu.Skia.Tests;

/// <summary>
/// Read-backs whose device is lost after their buffer was mapped: the engine then has no mapped memory to give
/// (<c>wgpuBufferGetConstMappedRange</c> returns null), and the read-back must fail like one whose map failed.
/// </summary>
public unsafe class LostDeviceReadbackTests : IClassFixture<SkiaGpuFixture>
{
    private const int Width = 37;
    private const int Height = 9;
    private const int Bytes = Width * 4 * Height;
    private const byte Untouched = 0xAB;
    private readonly SkiaGpuFixture gpu;

    public LostDeviceReadbackTests(SkiaGpuFixture fixture)
    {
        gpu = fixture;
    }

    // A device of the test's own on the fixture's backend: the tests lose it.
    private WebGpuSkiaDevice CreateDevice()
    {
        gpu.RequireDevice();
        DeviceLossScript.RequireAbortedMaps();
        WebGpuSkiaDevice device = WebGpuSkiaDevice.Create(new WebGpuSkiaDeviceOptions { PreferredBackend = gpu.Device.Backend });
        Assert.True(device.IsAvailable, device.Reason);
        return device;
    }

    private static void Render(WebGpuSkiaTarget target, double r, double g, double b)
    {
        CommandEncoder encoder = target.BeginWebGpuPass();
        WebGpuWork.Clear(encoder, target.TextureView, r, g, b);
        target.EndWebGpuPass();
    }

    private static byte[] Destination()
    {
        byte[] pixels = new byte[Bytes];
        Array.Fill(pixels, Untouched);
        return pixels;
    }

    private void AssertAnotherDeviceStillReads()
    {
        byte[] pixels = Destination();
        using WebGpuSkiaDevice device = CreateDevice();
        using WebGpuSkiaTarget target = WebGpuSkiaTarget.CreateHeadless(device, Width, Height);
        Render(target, 0, 1, 0);
        target.EndReadPixels(target.BeginReadPixels(), pixels).Should().BeTrue(target.LastError);
        TestPixels.At(pixels, Width, 3, 3).Should().Be(TestPixels.Green);
        target.ReadPixels(pixels).Should().BeTrue(target.LastError);
    }

    [Fact]
    public void EndReadPixels_after_the_device_is_destroyed_fails_and_frees_the_slot()
    {
        //Arrange
        using WebGpuSkiaDevice device = CreateDevice();
        WebGpuSkiaTarget target = WebGpuSkiaTarget.CreateHeadless(device, Width, Height);
        byte[] pixels = Destination();
        Render(target, 1, 0, 0);
        WebGpuSkiaReadback readback = target.BeginReadPixels();
        Native.WebGpu.DeviceDestroy(device.Device);

        //Act - the wait ends the map, which the destruction aborts.
        bool ended = target.EndReadPixels(readback, pixels);
        Action again = () => target.EndReadPixels(readback, pixels);

        //Assert
        ended.Should().BeFalse();
        target.LastError.Should().Contain("Read-back #1").And.Contain("Aborted").And.Contain("lost");
        again.Should().Throw<ArgumentException>().WithMessage("*no longer pending*");
        target.PendingReadbackCount.Should().Be(0);
        target.ReadbackCount.Should().Be(0);
        pixels.Should().OnlyContain(value => value == Untouched);
        device.IsLost.Should().BeTrue();
        target.Dispose();
        AssertAnotherDeviceStillReads();
    }

    [Fact]
    public void EndReadPixels_after_a_ready_readback_lost_its_device_fails_for_every_slot()
    {
        //Arrange
        using WebGpuSkiaDevice device = CreateDevice();
        WebGpuSkiaTarget target = WebGpuSkiaTarget.CreateHeadless(device, Width, Height, new WebGpuSkiaTargetOptions { ReadbackSlots = 3 });
        byte[] pixels = Destination();
        Render(target, 1, 0, 0);
        WebGpuSkiaReadback first = target.BeginReadPixels();
        WebGpuSkiaReadback second = target.BeginReadPixels();
        WebGpuSkiaReadback third = target.BeginReadPixels();
        Native.WebGpu.DevicePoll(device.Device, 1, null);
        bool ready = target.IsReadbackReady(first);
        DeviceLossScript.Destroy(device.Device);

        //Act
        bool endedFirst = target.EndReadPixels(first, pixels);
        int pendingAfterFirst = target.PendingReadbackCount;
        bool endedSecond = target.EndReadPixels(second, pixels, Width * 4, TimeSpan.FromSeconds(10));
        target.CancelReadPixels(third);

        //Assert
        ready.Should().BeTrue();
        endedFirst.Should().BeFalse();
        pendingAfterFirst.Should().Be(2);
        endedSecond.Should().BeFalse();
        target.LastError.Should().Contain("Read-back #2").And.Contain("lost");
        target.PendingReadbackCount.Should().Be(0);
        target.ReadbackCount.Should().Be(0);
        pixels.Should().OnlyContain(value => value == Untouched);
        target.Dispose();
        AssertAnotherDeviceStillReads();
    }

    [Fact]
    public void ReadPixels_with_the_device_lost_while_it_waits_fails_and_copies_nothing()
    {
        //Arrange
        using WebGpuSkiaDevice device = CreateDevice();
        WebGpuSkiaTarget target = WebGpuSkiaTarget.CreateHeadless(device, Width, Height);
        byte[] pixels = Destination();
        Render(target, 1, 0, 0);
        using DeviceLossScript loss = DeviceLossScript.Arm(device.Device, device.Queue);

        //Act
        bool read = target.ReadPixels(pixels);
        string error = target.LastError;
        bool readAgain = target.ReadPixels(pixels);

        //Assert
        loss.Fired.Should().BeTrue();
        read.Should().BeFalse();
        error.Should().Contain("mapped").And.Contain("lost");
        readAgain.Should().BeFalse();
        target.ReadbackCount.Should().Be(0);
        pixels.Should().OnlyContain(value => value == Untouched);
        target.Dispose();
        AssertAnotherDeviceStillReads();
    }

    [Fact]
    public void ReadBitmap_with_the_device_lost_while_it_waits_returns_null()
    {
        //Arrange
        using WebGpuSkiaDevice device = CreateDevice();
        using WebGpuSkiaTarget target = WebGpuSkiaTarget.CreateHeadless(device, Width, Height);
        Render(target, 1, 0, 0);
        using DeviceLossScript loss = DeviceLossScript.Arm(device.Device, device.Queue);

        //Act
        using SKBitmap bitmap = target.ReadBitmap();

        //Assert
        loss.Fired.Should().BeTrue();
        bitmap.Should().BeNull();
        target.LastError.Should().Contain("lost");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EndWebGpuPass_on_a_readback_target_that_loses_its_device_leaves_the_surface_as_it_was(bool canvasOnly)
    {
        //Arrange
        using WebGpuSkiaDevice device = CreateDevice();
        using SKBitmap bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using SKCanvas canvas = new SKCanvas(bitmap);
        using SKSurface surface = SKSurface.Create(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes);
        canvas.Clear(TestPixels.Blue);
        WebGpuSkiaTarget target = canvasOnly ? WebGpuSkiaTarget.Create(device, canvas) : WebGpuSkiaTarget.Create(device, surface);
        using DeviceLossScript loss = DeviceLossScript.Arm(device.Device, device.Queue);

        //Act
        Render(target, 1, 0, 0);

        //Assert
        target.Tier.Should().Be(WebGpuSkiaTier.Readback);
        loss.Fired.Should().BeTrue();
        target.LastError.Should().Contain("mapped").And.Contain("lost");
        target.ReadbackCount.Should().Be(0);
        target.IsInWebGpuPass.Should().BeFalse();
        bitmap.GetPixel(3, 3).Should().Be(TestPixels.Blue);

        Action nextFrame = () => Render(target, 1, 0, 0);
        nextFrame.Should().Throw<WebGpuSkiaValidationException>("the engine refuses the commands of a lost device");
        bitmap.GetPixel(3, 3).Should().Be(TestPixels.Blue);
        target.Dispose();
        AssertAnotherDeviceStillReads();
    }

    // Skia's drawing onto a texture of the lost device was recorded but not submitted. Submitting it would end the
    // process in the GPU driver, because the engine has freed the texture.
    [Theory]
    [InlineData(WebGpuSkiaTier.ZeroCopy, false)]
    [InlineData(WebGpuSkiaTier.GpuCopy, false)]
    [InlineData(WebGpuSkiaTier.GpuCopy, true)]
    public void Skia_drawing_pending_when_the_device_is_lost_is_dropped(WebGpuSkiaTier tier, bool preserveSurfaceContent)
    {
        //Arrange
        gpu.RequireGrContext();
        using WebGpuSkiaDevice device = CreateDevice();
        GRContext context = device.CreateGrContext();
        using SKSurface own = SKSurface.Create(context, true, new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using WebGpuSkiaTarget target = tier == WebGpuSkiaTier.ZeroCopy
            ? WebGpuSkiaTarget.Create(device, context, Width, Height)
            : WebGpuSkiaTarget.Create(device, own, new WebGpuSkiaTargetOptions { PreserveSurfaceContent = preserveSurfaceContent });
        using SKPaint blue = new SKPaint { Color = TestPixels.Blue };
        Render(target, 1, 0, 0);
        target.Surface.Canvas.DrawRect(0, 0, 10, Height, blue);

        //Act
        DeviceLossScript.Destroy(device.Device);
        Action nextFrame = () => Render(target, 0, 1, 0);

        //Assert
        target.Tier.Should().Be(tier);
        device.IsLost.Should().BeTrue();
        nextFrame.Should().Throw<WebGpuSkiaValidationException>();
        target.ReadPixels(Destination()).Should().BeFalse();
        context.IsAbandoned.Should().BeTrue();
        target.Dispose();
        own.Dispose();
        device.Dispose();
        AssertAnotherDeviceStillReads();
    }

    [Fact]
    public void A_target_and_its_device_can_be_disposed_with_skia_drawing_pending_after_the_loss()
    {
        //Arrange
        gpu.RequireGrContext();
        WebGpuSkiaDevice device = CreateDevice();
        WebGpuSkiaTarget target = WebGpuSkiaTarget.Create(device, device.CreateGrContext(), Width, Height);
        using SKPaint blue = new SKPaint { Color = TestPixels.Blue };
        Render(target, 1, 0, 0);
        target.Surface.Canvas.DrawRect(0, 0, 10, Height, blue);

        //Act
        DeviceLossScript.Destroy(device.Device);
        target.Dispose();
        device.Dispose();

        //Assert
        target.IsAvailable.Should().BeFalse();
        AssertAnotherDeviceStillReads();
    }

    // A driver that has really lost its device never lets a wait succeed, so the map callback comes only when the buffer
    // is released, long after the wait gave up. Polling another device gives the same order without breaking a GPU.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_map_callback_that_comes_after_the_wait_gave_up_writes_nowhere(bool lostMeanwhile)
    {
        //Arrange
        using WebGpuSkiaDevice device = CreateDevice();
        BufferDescriptor descriptor = new BufferDescriptor { Usage = BufferUsage.MapRead | BufferUsage.CopyDst, Size = 64 };
        Buffer buffer = Native.WebGpu.DeviceCreateBuffer(device.Device, &descriptor);

        //Act
        using WebGpuSkiaDevice other = CreateDevice();
        using DeviceLossScript loss = lostMeanwhile ? DeviceLossScript.Arm(device.Device, other.Queue, 0, false) : null;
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
        bool mapped = WgpuRequests.MapRead(device, buffer, 64, out message);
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
