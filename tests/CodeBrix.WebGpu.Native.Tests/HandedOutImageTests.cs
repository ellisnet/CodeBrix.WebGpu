using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// The Vulkan image of a texture that the application asked for (<c>wgpuCodebrixTextureGetVulkanInfo</c>) survives the
/// loss of the device until the texture's last release (wgpu-native-tools/patches/0043); every other texture is freed at
/// the loss. The tests look at the GPU memory of the whole process, so no other test runs beside them. Linux with Vulkan.
/// </summary>
[Collection(nameof(RunAloneCollection))]
public unsafe class HandedOutImageTests
{
    // 256 MiB: the engine's allocator gives a texture of this size memory of its own.
    private const uint Size = 8192;
    private const long TextureMiB = Size * Size * 4L / 1048576;

    private static GpuSession Session()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The images are looked at through Vulkan on Linux.");
        GpuSession session = GpuSession.CreateForThisPlatform();
        if (session.SkipReason != null)
        {
            string reason = session.SkipReason;
            session.Dispose();
            Assert.Skip(reason);
        }

        EngineProbe.RequirePatch("0043");
        return session;
    }

    private static Texture CreateTexture(Device device)
    {
        TextureDescriptor descriptor = Descriptor();
        return WebGpu.DeviceCreateTexture(device, &descriptor);
    }

    private static TextureDescriptor Descriptor() => new TextureDescriptor
    {
        Usage = TextureUsage.RenderAttachment | TextureUsage.CopySrc,
        Dimension = TextureDimension.Dimension2D,
        Size = new Extent3D { Width = Size, Height = Size, DepthOrArrayLayers = 1 },
        Format = TextureFormat.RGBA8Unorm,
        MipLevelCount = 1,
        SampleCount = 1,
    };

    // Clears a VkImage through another WebGPU device on the same VkDevice and reads one pixel back.
    private static uint ClearAndRead(Device device, void* image)
    {
        TextureDescriptor descriptor = Descriptor();
        Texture texture = WebGpu.CodebrixDeviceCreateTextureFromVulkanImage(device, image, &descriptor, CodebrixTextureState.Undefined);
        TextureView view = WebGpu.TextureCreateView(texture, null);
        BufferDescriptor bufferDescriptor = new BufferDescriptor { Usage = BufferUsage.MapRead | BufferUsage.CopyDst, Size = 256 };
        Buffer readback = WebGpu.DeviceCreateBuffer(device, &bufferDescriptor);
        RenderPassColorAttachment attachment = new RenderPassColorAttachment
        {
            View = view,
            DepthSlice = Constants.DepthSliceUndefined,
            LoadOp = LoadOp.Clear,
            StoreOp = StoreOp.Store,
            ClearValue = new Color { R = 1, G = 0, B = 1, A = 1 },
        };
        RenderPassDescriptor pass = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &attachment };
        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(device, null);
        RenderPassEncoder clear = WebGpu.CommandEncoderBeginRenderPass(encoder, &pass);
        WebGpu.RenderPassEncoderEnd(clear);
        WebGpu.RenderPassEncoderRelease(clear);
        TexelCopyTextureInfo source = new TexelCopyTextureInfo { Texture = texture, Origin = new Origin3D { X = Size - 1, Y = Size - 1 }, Aspect = TextureAspect.All };
        TexelCopyBufferInfo destination = new TexelCopyBufferInfo { Buffer = readback, Layout = new TexelCopyBufferLayout { BytesPerRow = 256, RowsPerImage = 1 } };
        Extent3D one = new Extent3D { Width = 1, Height = 1, DepthOrArrayLayers = 1 };
        WebGpu.CommandEncoderCopyTextureToBuffer(encoder, &source, &destination, &one);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        Queue queue = WebGpu.DeviceGetQueue(device);
        WebGpu.QueueSubmit(queue, 1, &commands);
        uint pixel = GpuSession.MapRead(device, readback, 256) == MapAsyncStatus.Success ? *(uint*)WebGpu.BufferGetConstMappedRange(readback, 0, 4) : 0;
        WebGpu.CommandBufferRelease(commands);
        WebGpu.CommandEncoderRelease(encoder);
        WebGpu.QueueRelease(queue);
        WebGpu.BufferRelease(readback);
        WebGpu.TextureViewRelease(view);
        WebGpu.TextureRelease(texture);
        EngineProbe.Poll(device);
        return pixel;
    }

    // The GPU memory of this process in MiB, from the kernel (i915 and other drivers that report drm-total-*), or null.
    private static long? GpuMemory()
    {
        if (!OperatingSystem.IsLinux()) return null;
        Dictionary<string, long> clients = new Dictionary<string, long>();
        foreach (string file in Directory.GetFiles("/proc/self/fdinfo"))
        {
            string[] lines;
            try
            {
                lines = File.ReadAllLines(file);
            }
            catch (IOException)
            {
                continue;   // closed meanwhile
            }

            string client = lines.FirstOrDefault(line => line.StartsWith("drm-client-id:", StringComparison.Ordinal));
            if (client == null) continue;
            long bytes = 0;
            foreach (string line in lines.Where(line => line.StartsWith("drm-total-", StringComparison.Ordinal)))
            {
                string[] parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                long unit = parts.Length < 3 ? 1 : parts[2] == "KiB" ? 1024 : parts[2] == "MiB" ? 1048576 : 1;
                bytes += long.Parse(parts[1]) * unit;
            }

            clients[client] = bytes;   // one client has several descriptors
        }

        long total = clients.Values.Sum() / 1048576;
        return total == 0 ? null : total;
    }

    private static void AssertFreed(long? before, long? after, long textures)
    {
        if (before == null) return;   // the driver does not report its memory
        long freed = before.Value - (after ?? 0);
        freed.Should().BeInRange((textures * TextureMiB) - 16, (textures * TextureMiB) + (TextureMiB / 2), textures + " texture(s) of " + TextureMiB + " MiB");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void only_the_image_that_was_handed_out_survives_the_loss_until_its_last_release(bool byTheLastRelease)
    {
        //Arrange
        using GpuSession session = Session();
        Device device = GpuSession.RequestDevice(session.Instance, session.Adapter, null, out string message);
        Assert.False(device.IsNull, message);
        Device other = EngineProbe.AdoptVulkanDevice(device, out Instance otherInstance, out Adapter otherAdapter);
        Texture handedOut = CreateTexture(device);
        Texture ordinary = CreateTexture(device);
        CodebrixVulkanTextureInfo info = default;
        Status asked = WebGpu.CodebrixTextureGetVulkanInfo(handedOut, &info);
        long? before = GpuMemory();

        //Act
        if (byTheLastRelease)
        {
            WebGpu.DeviceRelease(device);
        }
        else
        {
            WebGpu.DeviceDestroy(device);
            EngineProbe.Poll(device);
        }

        long? lost = GpuMemory();
        CodebrixVulkanTextureInfo again = default;
        Status askedAgain = WebGpu.CodebrixTextureGetVulkanInfo(handedOut, &again);
        uint pixel = ClearAndRead(other, info.Image);
        long? used = GpuMemory();
        WebGpu.TextureRelease(handedOut);
        long? released = GpuMemory();

        //Assert
        asked.Should().Be(Status.Success);
        AssertFreed(before, lost, 1);
        askedAgain.Should().Be(Status.Error, "for WebGPU the texture is as dead as every other");
        pixel.Should().Be(0xFFFF00FFu, "the image is still there");
        AssertFreed(used, released, 1);
        WebGpu.DeviceRelease(other);   // before the last object of the device whose VkDevice it uses
        WebGpu.AdapterRelease(otherAdapter);
        WebGpu.InstanceRelease(otherInstance);
        WebGpu.TextureRelease(ordinary);
        if (!byTheLastRelease) WebGpu.DeviceRelease(device);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void a_handed_out_image_goes_with_its_texture_while_the_device_lives(bool byDestroy)
    {
        //Arrange
        using GpuSession session = Session();
        Texture texture = CreateTexture(session.Device);
        CodebrixVulkanTextureInfo info = default;
        Status asked = WebGpu.CodebrixTextureGetVulkanInfo(texture, &info);
        asked = asked == Status.Success ? WebGpu.CodebrixTextureGetVulkanInfo(texture, &info) : asked;   // twice is once
        long? before = GpuMemory();

        //Act
        if (byDestroy) WebGpu.TextureDestroy(texture);
        else WebGpu.TextureRelease(texture);
        EngineProbe.Poll(session.Device);
        long? after = GpuMemory();

        //Assert
        asked.Should().Be(Status.Success);
        AssertFreed(before, after, 1);
        session.UncapturedErrors.Should().BeEmpty();
        if (byDestroy) WebGpu.TextureRelease(texture);
    }

    // The holder keeps the VkDevice and the allocator, so the texture may be the very last thing to go.
    [Fact]
    public void a_handed_out_image_can_be_the_last_thing_released()
    {
        //Arrange
        long? start = GpuMemory();
        GpuSession session = Session();
        Device device = GpuSession.RequestDevice(session.Instance, session.Adapter, null, out string _);
        Texture texture = CreateTexture(device);
        CodebrixVulkanTextureInfo info = default;
        Status asked = WebGpu.CodebrixTextureGetVulkanInfo(texture, &info);

        //Act
        WebGpu.DeviceRelease(device);
        session.Dispose();
        long? kept = GpuMemory();
        WebGpu.TextureRelease(texture);
        long? end = GpuMemory();

        //Assert
        asked.Should().Be(Status.Success);
        if (kept != null)
        {
            (kept.Value - (start ?? 0)).Should().BeGreaterThanOrEqualTo(TextureMiB);
            (end ?? 0).Should().BeLessThanOrEqualTo((start ?? 0) + 1, "nothing is left");
        }
    }
}
