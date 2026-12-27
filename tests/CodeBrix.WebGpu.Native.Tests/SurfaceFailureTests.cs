using System;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// Surfaces that fail without ending the process (wgpu-native-tools/patches/0028 and 0029): no surface for handles that
/// cannot be used, a device error for a refused configuration, an error status for a frame that cannot be had, and a
/// surface that goes before its texture. The tests of a real surface use an Xlib window that is never shown: Linux with
/// an X display only, skipped elsewhere. Not covered: a driver that refuses to create a surface (patches/0029).
/// </summary>
[Collection(nameof(SurfaceCollection))]
public unsafe class SurfaceFailureTests
{
    private const uint Size = 64;

    private static GpuSession Session()
    {
        GpuSession session = GpuSession.CreateForThisPlatform();
        if (session.SkipReason != null)
        {
            string reason = session.SkipReason;
            session.Dispose();
            Assert.Skip(reason);
        }

        EngineProbe.RequirePatch("0028");
        return session;
    }

    private static SurfaceConfiguration Configuration(GpuSession session, uint width, uint height) => new SurfaceConfiguration
    {
        Device = session.Device,
        Format = TextureFormat.BGRA8Unorm,
        Usage = TextureUsage.RenderAttachment,
        Width = width,
        Height = height,
        AlphaMode = CompositeAlphaMode.Auto,
        PresentMode = PresentMode.Fifo,
    };

    private static void Configure(GpuSession session, Surface surface)
    {
        SurfaceConfiguration configuration = Configuration(session, Size, Size);
        WebGpu.SurfaceConfigure(surface, &configuration);
    }

    private static SurfaceTexture Acquire(Surface surface)
    {
        SurfaceTexture texture = new SurfaceTexture { Texture = new Texture(1), Status = SurfaceGetCurrentTextureStatus.SuccessOptimal };
        WebGpu.SurfaceGetCurrentTexture(surface, &texture);
        return texture;
    }

    private static void ShouldBeAnError(SurfaceTexture texture)
    {
        texture.Status.Should().Be(SurfaceGetCurrentTextureStatus.Error);
        texture.Texture.IsNull.Should().BeTrue();
    }

    private static void ShouldBeAFrame(SurfaceTexture texture)
    {
        texture.Status.Should().BeOneOf(SurfaceGetCurrentTextureStatus.SuccessOptimal, SurfaceGetCurrentTextureStatus.SuccessSuboptimal);
        texture.Texture.IsNull.Should().BeFalse();
    }

    // Clears the frame's texture, which a texture that was destroyed cannot do.
    private static void Clear(GpuSession session, Texture texture)
    {
        TextureView view = WebGpu.TextureCreateView(texture, null);
        RenderPassColorAttachment attachment = new RenderPassColorAttachment
        {
            View = view,
            DepthSlice = Constants.DepthSliceUndefined,
            LoadOp = LoadOp.Clear,
            StoreOp = StoreOp.Store,
        };
        RenderPassDescriptor descriptor = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &attachment };
        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(session.Device, null);
        RenderPassEncoder pass = WebGpu.CommandEncoderBeginRenderPass(encoder, &descriptor);
        WebGpu.RenderPassEncoderEnd(pass);
        WebGpu.RenderPassEncoderRelease(pass);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        WebGpu.QueueSubmit(session.Queue, 1, &commands);
        WebGpu.CommandBufferRelease(commands);
        WebGpu.CommandEncoderRelease(encoder);
        WebGpu.TextureViewRelease(view);
    }

    [Fact]
    public void a_surface_without_a_usable_window_is_null_and_logged()
    {
        //Arrange
        using GpuSession session = Session();
        SurfaceDescriptor nothing = default;
        SurfaceSourceXlibWindow noDisplay = new SurfaceSourceXlibWindow { Window = 1 };
        noDisplay.Chain.SType = SurfaceSourceXlibWindow.StructType;
        SurfaceDescriptor xlib = new SurfaceDescriptor { NextInChain = &noDisplay.Chain };
        SurfaceSourceWaylandSurface noSurface = new SurfaceSourceWaylandSurface { Display = &nothing };
        noSurface.Chain.SType = SurfaceSourceWaylandSurface.StructType;
        SurfaceDescriptor wayland = new SurfaceDescriptor { NextInChain = &noSurface.Chain };
        SurfaceSourceAndroidNativeWindow noWindow = default;
        noWindow.Chain.SType = SurfaceSourceAndroidNativeWindow.StructType;
        SurfaceDescriptor android = new SurfaceDescriptor { NextInChain = &noWindow.Chain };

        //Act
        Surface[] surfaces =
        [
            WebGpu.InstanceCreateSurface(session.Instance, &nothing),
            WebGpu.InstanceCreateSurface(session.Instance, &xlib),
            WebGpu.InstanceCreateSurface(session.Instance, &wayland),
            WebGpu.InstanceCreateSurface(session.Instance, &android),
        ];

        //Assert
        surfaces.Should().AllSatisfy(surface => surface.IsNull.Should().BeTrue());
        EngineProbe.Logged("wgpuInstanceCreateSurface", "chains no window").Should().BeTrue();
        EngineProbe.Logged("wgpuInstanceCreateSurface", "Xlib display is NULL").Should().BeTrue();
        EngineProbe.Logged("wgpuInstanceCreateSurface", "Wayland surface is NULL").Should().BeTrue();
        EngineProbe.Logged("wgpuInstanceCreateSurface", "ANativeWindow is NULL").Should().BeTrue();
    }

    [Fact]
    public void a_window_of_another_platform_or_display_is_null_and_logged()
    {
        //Arrange
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Uses window kinds Linux does not have.");
        using GpuSession session = Session();
        int handle = 0;
        SurfaceSourceWindowsHWND hwnd = new SurfaceSourceWindowsHWND { Hinstance = &handle, Hwnd = &handle };
        hwnd.Chain.SType = SurfaceSourceWindowsHWND.StructType;
        SurfaceDescriptor windows = new SurfaceDescriptor { NextInChain = &hwnd.Chain };
        SurfaceSourceAndroidNativeWindow nativeWindow = new SurfaceSourceAndroidNativeWindow { Window = &handle };
        nativeWindow.Chain.SType = SurfaceSourceAndroidNativeWindow.StructType;
        SurfaceDescriptor android = new SurfaceDescriptor { NextInChain = &nativeWindow.Chain };

        //Act
        Surface first = WebGpu.InstanceCreateSurface(session.Instance, &windows);
        Surface second = WebGpu.InstanceCreateSurface(session.Instance, &android);

        //Assert
        first.IsNull.Should().BeTrue();
        second.IsNull.Should().BeTrue();
        EngineProbe.Logged("wgpuInstanceCreateSurface", "Failed to create surface for any enabled backend").Should().BeTrue();
    }

    [Theory]
    [InlineData(0u, Size, TextureFormat.BGRA8Unorm, PresentMode.Fifo, TextureUsage.RenderAttachment)]
    [InlineData(Size, 1u << 20, TextureFormat.BGRA8Unorm, PresentMode.Fifo, TextureUsage.RenderAttachment)]
    [InlineData(Size, Size, TextureFormat.Depth32Float, PresentMode.Fifo, TextureUsage.RenderAttachment)]
    [InlineData(Size, Size, TextureFormat.Undefined, PresentMode.Fifo, TextureUsage.RenderAttachment)]
    [InlineData(Size, Size, (TextureFormat)0x7000, PresentMode.Fifo, TextureUsage.RenderAttachment)]
    public void a_refused_configuration_is_a_device_error_and_leaves_the_surface_unconfigured(uint width, uint height, TextureFormat format, PresentMode presentMode, TextureUsage usage)
    {
        //Arrange
        using GpuSession session = Session();
        using XlibWindow window = XlibWindow.OpenOrSkip();
        Surface surface = window.CreateSurface(session.Instance);
        Configure(session, surface);
        SurfaceConfiguration refused = Configuration(session, width, height);
        refused.Format = format;
        refused.PresentMode = presentMode;
        refused.Usage = usage;

        //Act
        WebGpu.DevicePushErrorScope(session.Device, ErrorFilter.Validation);
        WebGpu.SurfaceConfigure(surface, &refused);
        (PopErrorScopeStatus _, ErrorType type, string message) = session.PopErrorScope();
        SurfaceTexture unconfigured = Acquire(surface);
        Configure(session, surface);
        SurfaceTexture configured = Acquire(surface);

        //Assert
        type.Should().Be(ErrorType.Validation);
        message.Should().Contain("wgpuSurfaceConfigure");
        ShouldBeAnError(unconfigured);
        ShouldBeAFrame(configured);
        session.UncapturedErrors.Should().BeEmpty();
        WebGpu.TextureRelease(configured.Texture);
        WebGpu.SurfaceRelease(surface);
    }

    [Fact]
    public void a_configuration_without_a_device_or_with_one_of_another_instance_is_refused()
    {
        //Arrange
        using GpuSession session = Session();
        using GpuSession stranger = Session();
        using XlibWindow window = XlibWindow.OpenOrSkip();
        Surface surface = window.CreateSurface(session.Instance);
        SurfaceConfiguration configuration = Configuration(session, Size, Size);
        SurfaceCapabilities capabilities = default;

        //Act
        configuration.Device = Device.Null;
        WebGpu.SurfaceConfigure(surface, &configuration);
        configuration.Device = stranger.Device;
        WebGpu.SurfaceConfigure(surface, &configuration);
        Status status = WebGpu.SurfaceGetCapabilities(surface, stranger.Adapter, &capabilities);

        //Assert
        EngineProbe.Logged("wgpuSurfaceConfigure", "no device").Should().BeTrue();
        stranger.UncapturedErrors.Should().ContainSingle().Which.Message.Should().Contain("different instances");
        status.Should().Be(Status.Error);
        WebGpu.SurfaceRelease(surface);
    }

    [Fact]
    public void a_frame_of_an_unconfigured_surface_is_an_error_status()
    {
        //Arrange
        using GpuSession session = Session();
        using XlibWindow window = XlibWindow.OpenOrSkip();
        Surface surface = window.CreateSurface(session.Instance);

        //Act
        SurfaceTexture never = Acquire(surface);
        Configure(session, surface);
        WebGpu.SurfaceUnconfigure(surface);
        SurfaceTexture after = Acquire(surface);
        Status presented = WebGpu.SurfacePresent(surface);

        //Assert
        ShouldBeAnError(never);
        ShouldBeAnError(after);
        presented.Should().Be(Status.Error);
        EngineProbe.Logged("wgpuSurfaceGetCurrentTexture", "not configured").Should().BeTrue();
        session.UncapturedErrors.Should().BeEmpty();
        WebGpu.SurfaceRelease(surface);
    }

    [Fact]
    public void a_second_frame_before_the_first_is_presented_is_an_error_status()
    {
        //Arrange
        using GpuSession session = Session();
        using XlibWindow window = XlibWindow.OpenOrSkip();
        Surface surface = window.CreateSurface(session.Instance);
        Configure(session, surface);

        //Act
        SurfaceTexture first = Acquire(surface);
        SurfaceTexture second = Acquire(surface);
        Clear(session, first.Texture);
        Status presented = WebGpu.SurfacePresent(surface);
        SurfaceTexture third = Acquire(surface);

        //Assert
        ShouldBeAFrame(first);
        ShouldBeAnError(second);
        presented.Should().Be(Status.Success);
        ShouldBeAFrame(third);
        session.UncapturedErrors.Should().BeEmpty();
        WebGpu.TextureRelease(first.Texture);
        WebGpu.TextureRelease(third.Texture);
        WebGpu.SurfaceRelease(surface);
    }

    [Fact]
    public void configuring_with_a_frame_in_hand_destroys_it_and_its_late_release_spares_the_next()
    {
        //Arrange
        using GpuSession session = Session();
        using XlibWindow window = XlibWindow.OpenOrSkip();
        Surface surface = window.CreateSurface(session.Instance);
        Configure(session, surface);
        SurfaceTexture old = Acquire(surface);

        //Act
        Configure(session, surface);
        Configure(session, surface);
        SurfaceTexture next = Acquire(surface);
        WebGpu.TextureRelease(old.Texture);
        Clear(session, next.Texture);
        Status presented = WebGpu.SurfacePresent(surface);

        //Assert
        ShouldBeAFrame(old);
        ShouldBeAFrame(next);
        presented.Should().Be(Status.Success);
        session.UncapturedErrors.Should().BeEmpty();
        WebGpu.TextureRelease(next.Texture);
        WebGpu.SurfaceRelease(surface);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void a_surface_can_be_released_before_its_frame(bool deviceDestroyed)
    {
        //Arrange
        using GpuSession session = Session();
        using XlibWindow window = XlibWindow.OpenOrSkip();
        Surface surface = window.CreateSurface(session.Instance);
        Configure(session, surface);
        SurfaceTexture frame = Acquire(surface);

        //Act
        if (deviceDestroyed) WebGpu.DeviceDestroy(session.Device);
        WebGpu.SurfaceRelease(surface);
        WebGpu.TextureRelease(frame.Texture);

        //Assert (reaching this line is the point: the process is alive)
        ShouldBeAFrame(frame);
        session.UncapturedErrors.Should().BeEmpty();
    }

    [Fact]
    public void a_surface_of_a_destroyed_device_answers_with_errors_and_takes_a_new_device()
    {
        //Arrange
        using GpuSession session = Session();
        using XlibWindow window = XlibWindow.OpenOrSkip();
        Surface surface = window.CreateSurface(session.Instance);
        Configure(session, surface);
        SurfaceTexture frame = Acquire(surface);

        //Act
        WebGpu.DeviceDestroy(session.Device);
        Status presented = WebGpu.SurfacePresent(surface);
        WebGpu.TextureRelease(frame.Texture);
        SurfaceTexture lost = Acquire(surface);
        Configure(session, surface);
        SurfaceTexture unconfigured = Acquire(surface);
        Device device = GpuSession.RequestDevice(session.Instance, session.Adapter, null, out string _);
        SurfaceConfiguration configuration = Configuration(session, Size, Size);
        configuration.Device = device;
        WebGpu.SurfaceConfigure(surface, &configuration);
        SurfaceTexture recovered = Acquire(surface);

        //Assert
        presented.Should().Be(Status.Error);
        ShouldBeAnError(lost);
        ShouldBeAnError(unconfigured);
        ShouldBeAFrame(recovered);
        WebGpu.TextureRelease(recovered.Texture);
        WebGpu.SurfaceRelease(surface);
        WebGpu.DeviceRelease(device);
    }
}
