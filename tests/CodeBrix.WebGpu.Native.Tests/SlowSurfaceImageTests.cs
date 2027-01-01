using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// A surface image that is slow to become ready (wgpu-native-tools/patches/0044). The engine gets a vkWaitForFences that
/// answers "not yet" to every wait with a limit, as a GPU does that is busy for longer: on an adopted device, whose Vulkan
/// functions come from the test. Linux with an X display only.
/// </summary>
[Collection(nameof(SurfaceCollection))]
public unsafe class SlowSurfaceImageTests
{
    private const int VkTimeout = 2;
    private static delegate* unmanaged[Cdecl]<void*, byte*, void*> instanceProc;
    private static delegate* unmanaged[Cdecl]<void*, byte*, void*> deviceProc;
    private static delegate* unmanaged[Cdecl]<void*, uint, ulong*, uint, ulong, int> waitForFences;
    private static int limitedWaits;
    private static int unlimitedWaits;

    [Fact]
    public void an_image_that_is_not_ready_in_time_is_waited_for_and_the_device_stays()
    {
        //Arrange
        using XlibWindow window = XlibWindow.OpenOrSkip();
        using GpuSession session = GpuSession.CreateForThisPlatform();
        Assert.SkipWhen(session.SkipReason != null, session.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0044");
        Device device = AdoptWithSlowFences(session.Device, out Instance instance, out Adapter adapter);
        Surface surface = window.CreateSurface(instance);
        SurfaceConfiguration configuration = new SurfaceConfiguration
        {
            Device = device,
            Format = TextureFormat.BGRA8Unorm,
            Usage = TextureUsage.RenderAttachment,
            Width = 64,
            Height = 64,
            AlphaMode = CompositeAlphaMode.Auto,
            PresentMode = PresentMode.Fifo,
        };
        WebGpu.SurfaceConfigure(surface, &configuration);
        limitedWaits = 0;
        unlimitedWaits = 0;

        //Act
        SurfaceTexture texture = default;
        WebGpu.SurfaceGetCurrentTexture(surface, &texture);
        int limited = limitedWaits;
        int unlimited = unlimitedWaits;

        //Assert
        texture.Status.Should().BeOneOf(SurfaceGetCurrentTextureStatus.SuccessOptimal, SurfaceGetCurrentTextureStatus.SuccessSuboptimal);
        texture.Texture.IsNull.Should().BeFalse();
        unlimited.Should().BeGreaterThan(0, "the engine has to wait through the test's function, or the test proves nothing");
        limited.Should().Be(0);

        //Cleanup
        WebGpu.TextureRelease(texture.Texture);
        WebGpu.SurfaceUnconfigure(surface);
        WebGpu.SurfaceRelease(surface);
        WebGpu.DeviceRelease(device);
        WebGpu.AdapterRelease(adapter);
        WebGpu.InstanceRelease(instance);
    }

    private static Device AdoptWithSlowFences(Device owner, out Instance instance, out Adapter adapter)
    {
        CodebrixVulkanDeviceInfo source = default;
        Assert.Equal(Status.Success, WebGpu.CodebrixDeviceGetVulkanInfo(owner, &source));
        instanceProc = (delegate* unmanaged[Cdecl]<void*, byte*, void*>)source.GetInstanceProcAddr;
        fixed (byte* name = "vkGetDeviceProcAddr"u8) deviceProc = (delegate* unmanaged[Cdecl]<void*, byte*, void*>)instanceProc(source.Instance, name);
        delegate* unmanaged[Cdecl]<void*, byte*, void*> own = &GetInstanceProc;
        return EngineProbe.AdoptVulkanDevice(owner, out instance, out adapter, own);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void* GetInstanceProc(void* instance, byte* name)
    {
        if (!MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name).SequenceEqual("vkGetDeviceProcAddr"u8)) return instanceProc(instance, name);
        delegate* unmanaged[Cdecl]<void*, byte*, void*> own = &GetDeviceProc;
        return own;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void* GetDeviceProc(void* device, byte* name)
    {
        void* function = deviceProc(device, name);
        if (!MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name).SequenceEqual("vkWaitForFences"u8)) return function;
        waitForFences = (delegate* unmanaged[Cdecl]<void*, uint, ulong*, uint, ulong, int>)function;
        delegate* unmanaged[Cdecl]<void*, uint, ulong*, uint, ulong, int> own = &WaitForFences;
        return own;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int WaitForFences(void* device, uint count, ulong* fences, uint waitAll, ulong timeout)
    {
        if (timeout == ulong.MaxValue)
        {
            Interlocked.Increment(ref unlimitedWaits);
            return waitForFences(device, count, fences, waitAll, timeout);
        }

        Interlocked.Increment(ref limitedWaits);
        return VkTimeout;
    }
}
