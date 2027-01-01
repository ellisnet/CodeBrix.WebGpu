using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// A wrapped VkImage keeps its contents (wgpu-native-tools/patches/0047). Most drivers keep them whatever the engine says,
/// so the barrier itself is looked at: the engine's calls go through the functions an adopted device is given.
/// </summary>
[Collection(nameof(RunAloneCollection))]
public unsafe class WrappedImageStateTests : IClassFixture<GpuFixture>
{
    private const uint Size = 64;

    private static readonly List<(ulong Image, int OldLayout, uint SourceStages)> Barriers = new List<(ulong, int, uint)>();
    private static delegate* unmanaged[Cdecl]<void*, byte*, void*> instanceFunction;
    private static delegate* unmanaged[Cdecl]<void*, byte*, void*> deviceFunction;
    private static delegate* unmanaged[Cdecl]<void*, uint, uint, uint, uint, void*, uint, void*, uint, ImageBarrier*, void> pipelineBarrier;

    private readonly GpuSession gpu;

    public WrappedImageStateTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ImageBarrier
    {
        public int Type;
        public void* Next;
        public uint SourceAccess;
        public uint DestinationAccess;
        public int OldLayout;
        public int NewLayout;
        public uint SourceFamily;
        public uint DestinationFamily;
        public ulong Image;
        public fixed uint Range[5];
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void* OnInstanceFunction(void* instance, byte* name)
    {
        void* found = instanceFunction(instance, name);
        if (found == null || Marshal.PtrToStringUTF8((nint)name) != "vkGetDeviceProcAddr") return found;
        deviceFunction = (delegate* unmanaged[Cdecl]<void*, byte*, void*>)found;
        return (delegate* unmanaged[Cdecl]<void*, byte*, void*>)&OnDeviceFunction;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void* OnDeviceFunction(void* device, byte* name)
    {
        void* found = deviceFunction(device, name);
        if (found == null || Marshal.PtrToStringUTF8((nint)name) != "vkCmdPipelineBarrier") return found;
        pipelineBarrier = (delegate* unmanaged[Cdecl]<void*, uint, uint, uint, uint, void*, uint, void*, uint, ImageBarrier*, void>)found;
        return (delegate* unmanaged[Cdecl]<void*, uint, uint, uint, uint, void*, uint, void*, uint, ImageBarrier*, void>)&OnBarrier;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnBarrier(void* commands, uint source, uint destination, uint flags, uint memories, void* memory, uint buffers, void* buffer, uint images, ImageBarrier* image)
    {
        lock (Barriers)
        {
            for (uint index = 0; index < images; index++) Barriers.Add((image[index].Image, image[index].OldLayout, source));
        }

        pipelineBarrier(commands, source, destination, flags, memories, memory, buffers, buffer, images, image);
    }

    private static TextureDescriptor Descriptor() => new TextureDescriptor
    {
        Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc,
        Dimension = TextureDimension.Dimension2D,
        Size = new Extent3D { Width = Size, Height = Size, DepthOrArrayLayers = 1 },
        Format = TextureFormat.RGBA8Unorm,
        MipLevelCount = 1,
        SampleCount = 1,
    };

    private static void Submit(Device device, CommandEncoder encoder)
    {
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        Queue queue = WebGpu.DeviceGetQueue(device);
        WebGpu.QueueSubmit(queue, 1, &commands);
        WebGpu.QueueRelease(queue);
        WebGpu.CommandBufferRelease(commands);
        WebGpu.CommandEncoderRelease(encoder);
    }

    /// <param name="state">What the application declares.</param>
    /// <param name="layout">The VkImageLayout the engine's first barrier has to start from.</param>
    [Theory]
    [InlineData(CodebrixTextureState.Undefined, 0)]
    [InlineData(CodebrixTextureState.ShaderResource, 5)]
    [InlineData(CodebrixTextureState.CopySrc, 6)]
    [InlineData(CodebrixTextureState.ColorTarget, 2)]
    public void the_first_use_of_a_wrapped_image_starts_from_the_declared_state(CodebrixTextureState state, int layout)
    {
        //Arrange
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The Vulkan extras are exercised on Linux.");
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0047");
        CodebrixVulkanDeviceInfo info = default;
        WebGpu.CodebrixDeviceGetVulkanInfo(gpu.Device, &info).Should().Be(Status.Success);
        instanceFunction = (delegate* unmanaged[Cdecl]<void*, byte*, void*>)info.GetInstanceProcAddr;
        InstanceExtras extras = new InstanceExtras { Backends = InstanceBackend.Vulkan };
        extras.Chain.SType = InstanceExtras.StructType;
        InstanceDescriptor instanceDescriptor = new InstanceDescriptor { NextInChain = &extras.Chain };
        Instance instance = WebGpu.CreateInstance(&instanceDescriptor);
        Adapter adapter = default;
        Device device = default;
        CodebrixVulkanAdoptDescriptor adopt = new CodebrixVulkanAdoptDescriptor
        {
            Instance = info.Instance,
            PhysicalDevice = info.PhysicalDevice,
            Device = info.Device,
            QueueFamilyIndex = info.QueueFamilyIndex,
            QueueIndex = info.QueueIndex,
            InstanceApiVersion = info.InstanceApiVersion,
            GetInstanceProcAddr = (void*)(delegate* unmanaged[Cdecl]<void*, byte*, void*>)&OnInstanceFunction,
            EnabledInstanceExtensionCount = info.EnabledInstanceExtensionCount,
            EnabledInstanceExtensions = info.EnabledInstanceExtensions,
            EnabledDeviceExtensionCount = info.EnabledDeviceExtensionCount,
            EnabledDeviceExtensions = info.EnabledDeviceExtensions,
        };
        WebGpu.CodebrixInstanceAdoptVulkanDevice(instance, &adopt, &adapter, &device).Should().Be(Status.Success);

        // The other renderer: fills the image and leaves it in the declared state.
        TextureDescriptor descriptor = Descriptor();
        Texture owner = WebGpu.DeviceCreateTexture(gpu.Device, &descriptor);
        TextureView view = WebGpu.TextureCreateView(owner, null);
        RenderPassColorAttachment attachment = new RenderPassColorAttachment
        {
            View = view, DepthSlice = Constants.DepthSliceUndefined, LoadOp = LoadOp.Clear, StoreOp = StoreOp.Store, ClearValue = new Color { R = 1, G = 0, B = 1, A = 1 },
        };
        RenderPassDescriptor pass = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &attachment };
        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(gpu.Device, null);
        RenderPassEncoder clear = WebGpu.CommandEncoderBeginRenderPass(encoder, &pass);
        WebGpu.RenderPassEncoderEnd(clear);
        WebGpu.RenderPassEncoderRelease(clear);
        if (state != CodebrixTextureState.Undefined) WebGpu.CodebrixCommandEncoderTransitionTexture(encoder, owner, state).Should().Be(Status.Success);
        Submit(gpu.Device, encoder);
        WebGpu.DevicePoll(gpu.Device, 1, null);
        CodebrixVulkanTextureInfo image = default;
        WebGpu.CodebrixTextureGetVulkanInfo(owner, &image).Should().Be(Status.Success);
        lock (Barriers) Barriers.Clear();

        //Act
        Texture wrapped = WebGpu.CodebrixDeviceCreateTextureFromVulkanImage(device, image.Image, &descriptor, state);
        BufferDescriptor bufferDescriptor = new BufferDescriptor { Usage = BufferUsage.MapRead | BufferUsage.CopyDst, Size = 256 };
        Buffer readback = WebGpu.DeviceCreateBuffer(device, &bufferDescriptor);
        TexelCopyTextureInfo source = new TexelCopyTextureInfo { Texture = wrapped, Origin = new Origin3D { X = Size - 1, Y = Size - 1 }, Aspect = TextureAspect.All };
        TexelCopyBufferInfo destination = new TexelCopyBufferInfo { Buffer = readback, Layout = new TexelCopyBufferLayout { BytesPerRow = 256, RowsPerImage = 1 } };
        Extent3D one = new Extent3D { Width = 1, Height = 1, DepthOrArrayLayers = 1 };
        encoder = WebGpu.DeviceCreateCommandEncoder(device, null);
        WebGpu.CommandEncoderCopyTextureToBuffer(encoder, &source, &destination, &one);
        Submit(device, encoder);
        uint pixel = GpuSession.MapRead(device, readback, 256) == MapAsyncStatus.Success ? *(uint*)WebGpu.BufferGetConstMappedRange(readback, 0, 4) : 0;

        //Assert
        (ulong Image, int OldLayout, uint SourceStages)[] seen;
        ulong handle = (ulong)image.Image;
        lock (Barriers) seen = Barriers.FindAll(barrier => barrier.Image == handle).ToArray();
        seen.Should().HaveCount(1);
        seen[0].OldLayout.Should().Be(layout);
        if (state != CodebrixTextureState.Undefined)
        {
            (seen[0].SourceStages & 0x10000).Should().NotBe(0u, "nobody knows which stage wrote the image");
            pixel.Should().Be(0xFFFF00FFu);
        }

        //Cleanup
        WebGpu.BufferRelease(readback);
        WebGpu.TextureRelease(wrapped);
        WebGpu.DeviceRelease(device);
        WebGpu.AdapterRelease(adapter);
        WebGpu.InstanceRelease(instance);
        WebGpu.TextureViewRelease(view);
        WebGpu.TextureRelease(owner);
    }
}
