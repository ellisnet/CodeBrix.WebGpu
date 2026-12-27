using System;
using SilverAssertions;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>Draws a triangle with a shader's <c>vs</c> and <c>fs</c> entry points into a colour target and reads it back.</summary>
internal static unsafe class ColorTargets
{
    /// <summary>Draws into a texture of its own and gives its bytes.</summary>
    /// <param name="gpu">The session.</param>
    /// <param name="source">The WGSL source; its entry points are <c>vs</c> and <c>fs</c>.</param>
    /// <param name="format">The target's format.</param>
    /// <param name="width">The width of the picture.</param>
    /// <param name="height">The height of the picture.</param>
    /// <param name="bytesPerRow">The bytes of a row, a multiple of 256; all of them must belong to pixels.</param>
    /// <param name="samples">1, or 4 for a multisampled target that is resolved into the texture.</param>
    /// <param name="usage">What the texture can do beside being drawn to and copied from.</param>
    /// <param name="mipLevel">The mip level to draw into; the texture is that much larger.</param>
    /// <param name="layer">The array layer to draw into.</param>
    /// <returns>The pixels.</returns>
    public static byte[] Draw(
        GpuSession gpu, string source, TextureFormat format, uint width, uint height, uint bytesPerRow,
        uint samples = 1, TextureUsage usage = TextureUsage.None, uint mipLevel = 0, uint layer = 0)
    {
        ulong size = bytesPerRow * height;
        ShaderModule module = gpu.CreateWgslModule(source);
        RenderPipeline pipeline = CreatePipeline(gpu, module, format, samples);
        Extent3D extent = new Extent3D { Width = width, Height = height, DepthOrArrayLayers = 1 };
        Extent3D whole = new Extent3D { Width = width << (int)mipLevel, Height = height << (int)mipLevel, DepthOrArrayLayers = layer + 1 };
        Texture texture = CreateTexture(gpu, format, whole, mipLevel + 1, 1, TextureUsage.RenderAttachment | TextureUsage.CopySrc | usage);
        TextureViewDescriptor viewDescriptor = new TextureViewDescriptor
        {
            Format = format,
            Dimension = TextureViewDimension.Dimension2D,
            BaseMipLevel = mipLevel,
            MipLevelCount = 1,
            BaseArrayLayer = layer,
            ArrayLayerCount = 1,
            Aspect = TextureAspect.All,
        };
        TextureView view = WebGpu.TextureCreateView(texture, &viewDescriptor);
        Texture multisampled = samples > 1 ? CreateTexture(gpu, format, extent, 1, samples, TextureUsage.RenderAttachment) : Texture.Null;
        TextureView multisampledView = multisampled.IsNull ? TextureView.Null : WebGpu.TextureCreateView(multisampled, null);
        Buffer readback = gpu.CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst, size);

        RenderPassColorAttachment attachment = new RenderPassColorAttachment
        {
            View = samples > 1 ? multisampledView : view,
            ResolveTarget = samples > 1 ? view : TextureView.Null,
            DepthSlice = Constants.DepthSliceUndefined,
            LoadOp = LoadOp.Clear,
            StoreOp = StoreOp.Store,
        };
        RenderPassDescriptor passDescriptor = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &attachment };
        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(gpu.Device, null);
        RenderPassEncoder pass = WebGpu.CommandEncoderBeginRenderPass(encoder, &passDescriptor);
        WebGpu.RenderPassEncoderSetPipeline(pass, pipeline);
        WebGpu.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
        WebGpu.RenderPassEncoderEnd(pass);
        TexelCopyTextureInfo from = new TexelCopyTextureInfo { Texture = texture, MipLevel = mipLevel, Aspect = TextureAspect.All };
        from.Origin.Z = layer;
        TexelCopyBufferInfo to = new TexelCopyBufferInfo
        {
            Buffer = readback,
            Layout = new TexelCopyBufferLayout { BytesPerRow = bytesPerRow, RowsPerImage = height },
        };
        WebGpu.CommandEncoderCopyTextureToBuffer(encoder, &from, &to, &extent);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        WebGpu.QueueSubmit(gpu.Queue, 1, &commands);
        GpuSession.MapRead(gpu.Device, readback, (nuint)size).Should().Be(MapAsyncStatus.Success, string.Join("; ", gpu.UncapturedErrors));
        byte[] pixels = new ReadOnlySpan<byte>(WebGpu.BufferGetConstMappedRange(readback, 0, (nuint)size), (int)size).ToArray();
        WebGpu.BufferUnmap(readback);

        WebGpu.CommandBufferRelease(commands);
        WebGpu.RenderPassEncoderRelease(pass);
        WebGpu.CommandEncoderRelease(encoder);
        WebGpu.BufferRelease(readback);
        if (!multisampled.IsNull)
        {
            WebGpu.TextureViewRelease(multisampledView);
            WebGpu.TextureRelease(multisampled);
        }

        WebGpu.TextureViewRelease(view);
        WebGpu.TextureRelease(texture);
        WebGpu.RenderPipelineRelease(pipeline);
        WebGpu.ShaderModuleRelease(module);
        return pixels;
    }

    private static Texture CreateTexture(GpuSession gpu, TextureFormat format, Extent3D size, uint mipLevels, uint samples, TextureUsage usage)
    {
        TextureDescriptor descriptor = new TextureDescriptor
        {
            Usage = usage,
            Dimension = TextureDimension.Dimension2D,
            Size = size,
            Format = format,
            MipLevelCount = mipLevels,
            SampleCount = samples,
        };
        return WebGpu.DeviceCreateTexture(gpu.Device, &descriptor);
    }

    private static RenderPipeline CreatePipeline(GpuSession gpu, ShaderModule module, TextureFormat format, uint samples)
    {
        using WgpuUtf8String vertexEntry = new WgpuUtf8String("vs");
        using WgpuUtf8String fragmentEntry = new WgpuUtf8String("fs");
        ColorTargetState target = new ColorTargetState { Format = format, WriteMask = ColorWriteMask.All };
        FragmentState fragment = new FragmentState { Module = module, EntryPoint = fragmentEntry.View, TargetCount = 1, Targets = &target };
        RenderPipelineDescriptor descriptor = default;
        descriptor.Vertex.Module = module;
        descriptor.Vertex.EntryPoint = vertexEntry.View;
        descriptor.Primitive.Topology = PrimitiveTopology.TriangleList;
        descriptor.Multisample.Count = samples;
        descriptor.Multisample.Mask = uint.MaxValue;
        descriptor.Fragment = &fragment;
        return WebGpu.DeviceCreateRenderPipeline(gpu.Device, &descriptor);
    }
}
