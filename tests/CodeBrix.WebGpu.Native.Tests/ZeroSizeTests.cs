using System;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// Sizes, counts and strides of 0 and other values of a zeroed descriptor (wgpu-native-tools/patches/0031): a validation
/// error or webgpu.h's default, never the end of the process. Every test skips, with the reason, when the machine has no
/// adapter.
/// </summary>
public unsafe class ZeroSizeTests : IClassFixture<GpuFixture>
{
    private const string Shader =
        "@vertex fn vs() -> @builtin(position) vec4<f32> { return vec4<f32>(0.0); }\n"
        + "@fragment fn fs() -> @location(0) vec4<f32> { return vec4<f32>(1.0); }\n";

    private readonly GpuSession gpu;

    public ZeroSizeTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    private (ErrorType Type, string Message) Scoped(Action action)
    {
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0031");
        WebGpu.DevicePushErrorScope(gpu.Device, ErrorFilter.Validation);
        action();
        (PopErrorScopeStatus _, ErrorType type, string message) = gpu.PopErrorScope();
        return (type, message);
    }

    private Texture CreateTexture()
    {
        TextureDescriptor descriptor = new TextureDescriptor
        {
            Usage = TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopyDst,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D { Width = 4, Height = 4, DepthOrArrayLayers = 1 },
            Format = TextureFormat.RGBA8Unorm,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        return WebGpu.DeviceCreateTexture(gpu.Device, &descriptor);
    }

    private void Record(Action<CommandEncoder> record)
    {
        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(gpu.Device, null);
        record(encoder);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        WebGpu.CommandBufferRelease(commands);
        WebGpu.CommandEncoderRelease(encoder);
    }

    [Fact]
    public void clearing_0_bytes_of_a_buffer_is_no_error()
    {
        //Act
        (ErrorType type, string message) = Scoped(() =>
        {
            Buffer buffer = gpu.CreateBuffer(BufferUsage.CopyDst, 16);
            Record(encoder => WebGpu.CommandEncoderClearBuffer(encoder, buffer, 0, 0));
            WebGpu.BufferRelease(buffer);
        });

        //Assert
        type.Should().Be(ErrorType.NoError, message);
    }

    [Theory]
    [InlineData(0u, 1u)]
    [InlineData(1u, 0u)]
    public void a_view_of_0_levels_or_layers_is_a_validation_error(uint levels, uint layers)
    {
        //Act
        (ErrorType type, string message) = Scoped(() =>
        {
            Texture texture = CreateTexture();
            TextureViewDescriptor descriptor = new TextureViewDescriptor
            {
                Format = TextureFormat.RGBA8Unorm,
                Dimension = TextureViewDimension.Dimension2D,
                MipLevelCount = levels,
                ArrayLayerCount = layers,
                Aspect = TextureAspect.All,
            };
            WebGpu.TextureViewRelease(WebGpu.TextureCreateView(texture, &descriptor));
            WebGpu.TextureRelease(texture);
        });

        //Assert
        type.Should().Be(ErrorType.Validation);
        message.Should().Contain("wgpuTextureCreateView");
    }

    [Theory]
    [InlineData(0u, 4u)]
    [InlineData(16u, 0u)]
    public void a_stride_of_0_is_a_validation_error(uint bytesPerRow, uint rowsPerImage)
    {
        //Act
        (ErrorType type, string message) = Scoped(() =>
        {
            Texture texture = CreateTexture();
            byte* pixels = stackalloc byte[64];
            TexelCopyTextureInfo destination = new TexelCopyTextureInfo { Texture = texture, Aspect = TextureAspect.All };
            TexelCopyBufferLayout layout = new TexelCopyBufferLayout { BytesPerRow = bytesPerRow, RowsPerImage = rowsPerImage };
            Extent3D size = new Extent3D { Width = 4, Height = 4, DepthOrArrayLayers = 1 };
            WebGpu.QueueWriteTexture(gpu.Queue, &destination, pixels, 64, &layout, &size);
            WebGpu.TextureRelease(texture);
        });

        //Assert
        type.Should().Be(ErrorType.Validation);
        message.Should().Contain("wgpuQueueWriteTexture");
    }

    [Fact]
    public void a_buffer_binding_of_0_bytes_is_a_validation_error()
    {
        //Act
        (ErrorType type, string message) = Scoped(() =>
        {
            Buffer buffer = gpu.CreateBuffer(BufferUsage.Uniform, 16);
            BindGroupLayoutEntry layoutEntry = new BindGroupLayoutEntry { Visibility = ShaderStage.Compute };
            layoutEntry.Buffer.Type = BufferBindingType.Uniform;
            BindGroupLayoutDescriptor layoutDescriptor = new BindGroupLayoutDescriptor { EntryCount = 1, Entries = &layoutEntry };
            BindGroupLayout layout = WebGpu.DeviceCreateBindGroupLayout(gpu.Device, &layoutDescriptor);
            BindGroupEntry entry = new BindGroupEntry { Buffer = buffer, Size = 0 };
            BindGroupDescriptor descriptor = new BindGroupDescriptor { Layout = layout, EntryCount = 1, Entries = &entry };
            WebGpu.BindGroupRelease(WebGpu.DeviceCreateBindGroup(gpu.Device, &descriptor));
            WebGpu.BindGroupLayoutRelease(layout);
            WebGpu.BufferRelease(buffer);
        });

        //Assert
        type.Should().Be(ErrorType.Validation);
        message.Should().Contain("binding size is zero");
    }

    [Theory]
    [InlineData("wgpuRenderPassEncoderSetVertexBuffer")]
    [InlineData("wgpuRenderPassEncoderSetIndexBuffer")]
    [InlineData("wgpuRenderBundleEncoderSetVertexBuffer")]
    [InlineData("wgpuRenderBundleEncoderSetIndexBuffer")]
    public void binding_0_bytes_of_a_vertex_or_index_buffer_is_a_validation_error(string function)
    {
        //Act
        (ErrorType type, string message) = Scoped(() =>
        {
            Buffer buffer = gpu.CreateBuffer(BufferUsage.Vertex | BufferUsage.Index, 16);
            TextureFormat format = TextureFormat.RGBA8Unorm;
            RenderBundleEncoderDescriptor bundleDescriptor = new RenderBundleEncoderDescriptor { ColorFormatCount = 1, ColorFormats = &format, SampleCount = 1 };
            RenderBundleEncoder bundle = WebGpu.DeviceCreateRenderBundleEncoder(gpu.Device, &bundleDescriptor);
            Texture texture = CreateTexture();
            TextureView view = WebGpu.TextureCreateView(texture, null);
            Record(encoder =>
            {
                RenderPassColorAttachment attachment = new RenderPassColorAttachment { View = view, DepthSlice = Constants.DepthSliceUndefined, LoadOp = LoadOp.Clear, StoreOp = StoreOp.Store };
                RenderPassDescriptor descriptor = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &attachment };
                RenderPassEncoder pass = WebGpu.CommandEncoderBeginRenderPass(encoder, &descriptor);
                switch (function)
                {
                    case "wgpuRenderPassEncoderSetVertexBuffer":
                        WebGpu.RenderPassEncoderSetVertexBuffer(pass, 0, buffer, 0, 0);
                        break;
                    case "wgpuRenderPassEncoderSetIndexBuffer":
                        WebGpu.RenderPassEncoderSetIndexBuffer(pass, buffer, IndexFormat.Uint16, 0, 0);
                        break;
                    case "wgpuRenderBundleEncoderSetVertexBuffer":
                        WebGpu.RenderBundleEncoderSetVertexBuffer(bundle, 0, buffer, 0, 0);
                        break;
                    default:
                        WebGpu.RenderBundleEncoderSetIndexBuffer(bundle, buffer, IndexFormat.Uint16, 0, 0);
                        break;
                }

                WebGpu.RenderPassEncoderEnd(pass);
                WebGpu.RenderPassEncoderRelease(pass);
            });
            WebGpu.RenderBundleEncoderRelease(bundle);
            WebGpu.TextureViewRelease(view);
            WebGpu.TextureRelease(texture);
            WebGpu.BufferRelease(buffer);
        });

        //Assert
        type.Should().Be(ErrorType.Validation);
        message.Should().Contain(function);
    }

    [Fact]
    public void clearing_0_levels_of_a_texture_does_not_end_the_process()
    {
        //Act
        Scoped(() =>
        {
            Texture texture = CreateTexture();
            Record(encoder =>
            {
                ImageSubresourceRange range = new ImageSubresourceRange { Aspect = TextureAspect.All, MipLevelCount = 0, ArrayLayerCount = 0 };
                WebGpu.CommandEncoderClearTexture(encoder, texture, &range);
            });
            WebGpu.TextureRelease(texture);
        });

        //Assert (an error without the ClearTexture feature, nothing with it; the process is alive)
        EngineProbe.Poll(gpu.Device).Should().Be(CodebrixPollResult.QueueEmpty);
    }

    [Fact]
    public void the_view_dimension_of_a_texture_layout_is_2D_by_default()
    {
        //Act
        (ErrorType type, string message) = Scoped(() =>
        {
            Texture texture = CreateTexture();
            TextureView view = WebGpu.TextureCreateView(texture, null);
            BindGroupLayoutEntry* entries = stackalloc BindGroupLayoutEntry[2];
            entries[0] = new BindGroupLayoutEntry { Binding = 0, Visibility = ShaderStage.Compute };
            entries[0].Texture.SampleType = TextureSampleType.Float;
            entries[1] = new BindGroupLayoutEntry { Binding = 1, Visibility = ShaderStage.Compute };
            entries[1].StorageTexture.Access = StorageTextureAccess.WriteOnly;
            entries[1].StorageTexture.Format = TextureFormat.RGBA8Unorm;
            BindGroupLayoutDescriptor descriptor = new BindGroupLayoutDescriptor { EntryCount = 2, Entries = entries };
            WebGpu.BindGroupLayoutRelease(WebGpu.DeviceCreateBindGroupLayout(gpu.Device, &descriptor));
            descriptor.EntryCount = 1;
            BindGroupLayout layout = WebGpu.DeviceCreateBindGroupLayout(gpu.Device, &descriptor);
            BindGroupEntry entry = new BindGroupEntry { TextureView = view };
            BindGroupDescriptor groupDescriptor = new BindGroupDescriptor { Layout = layout, EntryCount = 1, Entries = &entry };
            WebGpu.BindGroupRelease(WebGpu.DeviceCreateBindGroup(gpu.Device, &groupDescriptor));
            WebGpu.BindGroupLayoutRelease(layout);
            WebGpu.TextureViewRelease(view);
            WebGpu.TextureRelease(texture);
        });

        //Assert
        type.Should().Be(ErrorType.NoError, message);
    }

    [Theory]
    [InlineData(TextureFormat.Depth32Float, OptionalBool.Undefined)]
    [InlineData(TextureFormat.Stencil8, OptionalBool.True)]
    public void a_depth_write_that_does_not_fit_the_format_is_a_validation_error(TextureFormat format, OptionalBool depthWrite)
    {
        //Act
        (ErrorType type, string message) = Scoped(() =>
        {
            ShaderModule module = gpu.CreateWgslModule(Shader);
            using WgpuUtf8String vertexEntry = new WgpuUtf8String("vs");
            using WgpuUtf8String fragmentEntry = new WgpuUtf8String("fs");
            ColorTargetState target = new ColorTargetState { Format = TextureFormat.RGBA8Unorm, WriteMask = ColorWriteMask.All };
            FragmentState fragment = new FragmentState { Module = module, EntryPoint = fragmentEntry.View, TargetCount = 1, Targets = &target };
            DepthStencilState depth = new DepthStencilState { Format = format, DepthWriteEnabled = depthWrite, DepthCompare = CompareFunction.Always };
            depth.StencilFront.Compare = CompareFunction.Always;
            depth.StencilBack.Compare = CompareFunction.Always;
            RenderPipelineDescriptor descriptor = new RenderPipelineDescriptor { Fragment = &fragment, DepthStencil = &depth };
            descriptor.Vertex.Module = module;
            descriptor.Vertex.EntryPoint = vertexEntry.View;
            descriptor.Primitive.Topology = PrimitiveTopology.TriangleList;
            descriptor.Multisample.Count = 1;
            descriptor.Multisample.Mask = uint.MaxValue;
            WebGpu.RenderPipelineRelease(WebGpu.DeviceCreateRenderPipeline(gpu.Device, &descriptor));
            WebGpu.ShaderModuleRelease(module);
        });

        //Assert
        type.Should().Be(ErrorType.Validation);
        message.Should().Contain("wgpuDeviceCreateRenderPipeline");
    }
}
