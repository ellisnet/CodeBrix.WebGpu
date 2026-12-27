using System;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// Render bundle encoders (wgpu-native-tools/patches/0026, 0030 and 0042): what is recorded may be released before the
/// bundle is finished, invalid commands, formats and sample counts are validation errors of the device, and a bundle may
/// be finished after the device is gone. Every test skips, with the reason, when the machine has no adapter.
/// </summary>
public unsafe class RenderBundleTests
{
    private const int Size = 4;

    // Fills the target with the uniform's colour: three vertices from a vertex buffer, through an index buffer.
    private const string Fill =
        "@group(0) @binding(0) var<uniform> color: vec4<f32>;\n"
        + "@vertex fn vs(@location(0) position: vec2<f32>) -> @builtin(position) vec4<f32> { return vec4<f32>(position, 0.0, 1.0); }\n"
        + "@fragment fn fs() -> @location(0) vec4<f32> { return color; }\n";

    private static GpuSession Session()
    {
        GpuSession session = GpuSession.CreateForThisPlatform();
        if (session.SkipReason != null)
        {
            string reason = session.SkipReason;
            session.Dispose();
            Assert.Skip(reason);
        }

        EngineProbe.RequirePatch("0026");
        return session;
    }

    private static Buffer CreateFilled<T>(GpuSession session, BufferUsage usage, ReadOnlySpan<T> data)
        where T : unmanaged
    {
        ulong bytes = (ulong)(data.Length * sizeof(T));
        Buffer buffer = session.CreateBuffer(usage | BufferUsage.CopyDst, bytes);
        fixed (T* source = data) WebGpu.QueueWriteBuffer(session.Queue, buffer, 0, source, (nuint)bytes);
        return buffer;
    }

    private static RenderPipeline CreatePipeline(GpuSession session)
    {
        ShaderModule module = session.CreateWgslModule(Fill);
        using WgpuUtf8String vertexEntry = new WgpuUtf8String("vs");
        using WgpuUtf8String fragmentEntry = new WgpuUtf8String("fs");
        VertexAttribute attribute = new VertexAttribute { Format = VertexFormat.Float32x2 };
        VertexBufferLayout layout = new VertexBufferLayout { StepMode = VertexStepMode.Vertex, ArrayStride = 8, AttributeCount = 1, Attributes = &attribute };
        ColorTargetState target = new ColorTargetState { Format = TextureFormat.RGBA8Unorm, WriteMask = ColorWriteMask.All };
        FragmentState fragment = new FragmentState { Module = module, EntryPoint = fragmentEntry.View, TargetCount = 1, Targets = &target };
        RenderPipelineDescriptor descriptor = new RenderPipelineDescriptor { Fragment = &fragment };
        descriptor.Vertex.Module = module;
        descriptor.Vertex.EntryPoint = vertexEntry.View;
        descriptor.Vertex.BufferCount = 1;
        descriptor.Vertex.Buffers = &layout;
        descriptor.Primitive.Topology = PrimitiveTopology.TriangleList;
        descriptor.Multisample.Count = 1;
        descriptor.Multisample.Mask = uint.MaxValue;
        RenderPipeline pipeline = WebGpu.DeviceCreateRenderPipeline(session.Device, &descriptor);
        WebGpu.ShaderModuleRelease(module);
        return pipeline;
    }

    private static RenderBundleEncoder CreateEncoder(GpuSession session)
    {
        TextureFormat format = TextureFormat.RGBA8Unorm;
        RenderBundleEncoderDescriptor descriptor = new RenderBundleEncoderDescriptor { ColorFormatCount = 1, ColorFormats = &format, SampleCount = 1 };
        return WebGpu.DeviceCreateRenderBundleEncoder(session.Device, &descriptor);
    }

    // Records two draws (direct arguments and indirect ones) and releases everything they use at once.
    private static void RecordAndRelease(GpuSession session, RenderBundleEncoder encoder)
    {
        RenderPipeline pipeline = CreatePipeline(session);
        Buffer color = CreateFilled<float>(session, BufferUsage.Uniform, [1f, 0f, 0f, 1f]);
        Buffer vertices = CreateFilled<float>(session, BufferUsage.Vertex, [-1f, -1f, 3f, -1f, -1f, 3f]);
        Buffer indices = CreateFilled<uint>(session, BufferUsage.Index, [0u, 1u, 2u]);
        Buffer indirect = CreateFilled<uint>(session, BufferUsage.Indirect, [3u, 1u, 0u, 0u, 0u]);
        BindGroupLayout layout = WebGpu.RenderPipelineGetBindGroupLayout(pipeline, 0);
        BindGroupEntry entry = new BindGroupEntry { Buffer = color, Size = 16 };
        BindGroupDescriptor descriptor = new BindGroupDescriptor { Layout = layout, EntryCount = 1, Entries = &entry };
        BindGroup group = WebGpu.DeviceCreateBindGroup(session.Device, &descriptor);

        WebGpu.RenderBundleEncoderSetPipeline(encoder, pipeline);
        WebGpu.RenderBundleEncoderSetBindGroup(encoder, 0, group, 0, null);
        WebGpu.RenderBundleEncoderSetVertexBuffer(encoder, 0, vertices, 0, Constants.WholeSize);
        WebGpu.RenderBundleEncoderSetIndexBuffer(encoder, indices, IndexFormat.Uint32, 0, Constants.WholeSize);
        WebGpu.RenderBundleEncoderDrawIndexed(encoder, 3, 1, 0, 0, 0);
        WebGpu.RenderBundleEncoderDrawIndexedIndirect(encoder, indirect, 0);
        WebGpu.RenderBundleEncoderDrawIndirect(encoder, indirect, 0);

        WebGpu.BindGroupRelease(group);
        WebGpu.BindGroupLayoutRelease(layout);
        WebGpu.RenderPipelineRelease(pipeline);
        WebGpu.BufferRelease(color);
        WebGpu.BufferRelease(vertices);
        WebGpu.BufferRelease(indices);
        WebGpu.BufferRelease(indirect);
    }

    private static (nuint BindGroups, nuint Pipelines, nuint Buffers, nuint Bundles) Live(GpuSession session)
    {
        GlobalReport report = default;
        WebGpu.GenerateReport(session.Instance, &report);
        return (report.Hub.BindGroups.NumKeptFromUser, report.Hub.RenderPipelines.NumKeptFromUser, report.Hub.Buffers.NumKeptFromUser, report.Hub.RenderBundles.NumKeptFromUser);
    }

    // Executes a bundle in a pass that clears to black and returns the first pixel.
    private static uint Render(GpuSession session, RenderBundle bundle)
    {
        TextureDescriptor descriptor = new TextureDescriptor
        {
            Usage = TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            Dimension = TextureDimension.Dimension2D,
            Size = new Extent3D { Width = Size, Height = Size, DepthOrArrayLayers = 1 },
            Format = TextureFormat.RGBA8Unorm,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        Texture texture = WebGpu.DeviceCreateTexture(session.Device, &descriptor);
        TextureView view = WebGpu.TextureCreateView(texture, null);
        Buffer readback = session.CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst, 256 * Size);
        RenderPassColorAttachment attachment = new RenderPassColorAttachment
        {
            View = view,
            DepthSlice = Constants.DepthSliceUndefined,
            LoadOp = LoadOp.Clear,
            StoreOp = StoreOp.Store,
            ClearValue = new Color { A = 1 },
        };
        RenderPassDescriptor passDescriptor = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &attachment };
        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(session.Device, null);
        RenderPassEncoder pass = WebGpu.CommandEncoderBeginRenderPass(encoder, &passDescriptor);
        WebGpu.RenderPassEncoderExecuteBundles(pass, 1, &bundle);
        WebGpu.RenderPassEncoderEnd(pass);
        WebGpu.RenderPassEncoderRelease(pass);
        TexelCopyTextureInfo source = new TexelCopyTextureInfo { Texture = texture, Aspect = TextureAspect.All };
        TexelCopyBufferInfo destination = new TexelCopyBufferInfo { Buffer = readback, Layout = new TexelCopyBufferLayout { BytesPerRow = 256, RowsPerImage = Size } };
        Extent3D size = descriptor.Size;
        WebGpu.CommandEncoderCopyTextureToBuffer(encoder, &source, &destination, &size);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        WebGpu.QueueSubmit(session.Queue, 1, &commands);
        uint pixel = GpuSession.MapRead(session.Device, readback, 256 * Size) == MapAsyncStatus.Success
            ? *(uint*)WebGpu.BufferGetConstMappedRange(readback, 0, 4)
            : 0;
        WebGpu.CommandBufferRelease(commands);
        WebGpu.CommandEncoderRelease(encoder);
        WebGpu.BufferRelease(readback);
        WebGpu.TextureViewRelease(view);
        WebGpu.TextureRelease(texture);
        return pixel;
    }

    [Fact]
    public void recorded_objects_can_be_released_before_the_bundle_is_finished()
    {
        //Arrange
        using GpuSession session = Session();
        RenderBundleEncoder encoder = CreateEncoder(session);

        //Act
        RecordAndRelease(session, encoder);
        RenderBundle bundle = WebGpu.RenderBundleEncoderFinish(encoder, null);
        (nuint BindGroups, nuint Pipelines, nuint Buffers, nuint Bundles) finished = Live(session);
        uint pixel = Render(session, bundle);
        WebGpu.RenderBundleEncoderRelease(encoder);
        WebGpu.RenderBundleRelease(bundle);

        //Assert
        session.UncapturedErrors.Should().BeEmpty();
        pixel.Should().Be(0xFF0000FFu, "the bundle fills the target with opaque red");
        finished.Should().Be(((nuint)0, (nuint)0, (nuint)0, (nuint)1), "the finished bundle keeps what it needs itself");
    }

    [Fact]
    public void an_encoder_released_without_finish_frees_what_it_recorded()
    {
        //Arrange
        using GpuSession session = Session();
        RenderBundleEncoder encoder = CreateEncoder(session);
        RecordAndRelease(session, encoder);
        (nuint BindGroups, nuint Pipelines, nuint Buffers, nuint Bundles) recorded = Live(session);

        //Act
        WebGpu.RenderBundleEncoderRelease(encoder);

        //Assert
        recorded.Should().Be(((nuint)1, (nuint)1, (nuint)3, (nuint)0), "the uniform buffer is the bind group's to keep");
        Live(session).Should().Be(((nuint)0, (nuint)0, (nuint)0, (nuint)0));
        session.UncapturedErrors.Should().BeEmpty();
    }

    [Fact]
    public void invalid_commands_are_a_validation_error_at_finish_and_the_bundle_cannot_be_used()
    {
        //Arrange
        using GpuSession session = Session();
        RenderBundleEncoder encoder = CreateEncoder(session);
        WebGpu.RenderBundleEncoderDraw(encoder, 3, 1, 0, 0);   // no pipeline is set

        //Act
        WebGpu.DevicePushErrorScope(session.Device, ErrorFilter.Validation);
        RenderBundle bundle = WebGpu.RenderBundleEncoderFinish(encoder, null);
        (PopErrorScopeStatus _, ErrorType type, string message) = session.PopErrorScope();
        WebGpu.DevicePushErrorScope(session.Device, ErrorFilter.Validation);
        Render(session, bundle);
        ErrorType used = session.PopErrorScope().Type;

        //Assert
        type.Should().Be(ErrorType.Validation);
        message.Should().Contain("wgpuRenderBundleEncoderFinish");
        bundle.IsNull.Should().BeFalse();
        used.Should().Be(ErrorType.Validation);
        session.UncapturedErrors.Should().BeEmpty();
        WebGpu.RenderBundleRelease(bundle);
        WebGpu.RenderBundleEncoderRelease(encoder);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void finishing_after_the_device_is_gone_gives_an_invalid_bundle_and_logs_why(bool released)
    {
        //Arrange
        using GpuSession session = Session();
        EngineProbe.RequirePatch("0042");
        Device device = GpuSession.RequestDevice(session.Instance, session.Adapter, null, out string _);
        TextureFormat format = TextureFormat.RGBA8Unorm;
        RenderBundleEncoderDescriptor descriptor = new RenderBundleEncoderDescriptor { ColorFormatCount = 1, ColorFormats = &format, SampleCount = 1 };
        RenderBundleEncoder encoder = WebGpu.DeviceCreateRenderBundleEncoder(device, &descriptor);
        RenderBundleEncoder unfinished = WebGpu.DeviceCreateRenderBundleEncoder(device, &descriptor);
        BufferDescriptor vertices = new BufferDescriptor { Usage = BufferUsage.Vertex, Size = 24 };
        Buffer buffer = WebGpu.DeviceCreateBuffer(device, &vertices);
        WebGpu.RenderBundleEncoderSetVertexBuffer(encoder, 0, buffer, 0, Constants.WholeSize);
        WebGpu.BufferRelease(buffer);
        using WgpuUtf8String label = new WgpuUtf8String("late-bundle-" + released);
        RenderBundleDescriptor finish = new RenderBundleDescriptor { Label = label.View };
        nuint devicesBefore = Devices(session);

        //Act
        if (released) WebGpu.DeviceRelease(device);
        else WebGpu.DeviceDestroy(device);
        WebGpu.RenderBundleEncoderDraw(encoder, 3, 1, 0, 0);
        RenderBundle bundle = WebGpu.RenderBundleEncoderFinish(encoder, &finish);
        (nuint BindGroups, nuint Pipelines, nuint Buffers, nuint Bundles) finished = Live(session);
        bool isNull = bundle.IsNull;
        WebGpu.RenderBundleRelease(bundle);
        WebGpu.RenderBundleEncoderRelease(encoder);
        WebGpu.RenderBundleEncoderRelease(unfinished);
        if (!released) WebGpu.DeviceRelease(device);

        //Assert
        isNull.Should().BeFalse();
        EngineProbe.Logged("wgpuRenderBundleEncoderFinish", "late-bundle-" + released, "device is lost").Should().BeTrue();
        finished.Buffers.Should().Be((nuint)0, "the encoder keeps nothing after its finish");
        devicesBefore.Should().Be((nuint)2);
        Devices(session).Should().Be((nuint)1, "the encoders were the last to hold the device");
        session.UncapturedErrors.Should().BeEmpty();
    }

    private static nuint Devices(GpuSession session)
    {
        GlobalReport report = default;
        WebGpu.GenerateReport(session.Instance, &report);
        return report.Hub.Devices.NumKeptFromUser;
    }

    [Theory]
    [InlineData(TextureFormat.Depth32Float, 1, TextureFormat.Undefined, 1u)]
    [InlineData((TextureFormat)0x7000, 1, TextureFormat.Undefined, 1u)]
    [InlineData(TextureFormat.RGBA8Unorm, 9, TextureFormat.Undefined, 1u)]
    [InlineData(TextureFormat.RGBA8Unorm, 1, TextureFormat.RGBA8Unorm, 1u)]
    [InlineData(TextureFormat.RGBA8Unorm, 1, TextureFormat.Undefined, 0u)]
    [InlineData(TextureFormat.RGBA8Unorm, 1, TextureFormat.Undefined, 3u)]
    public void an_impossible_encoder_is_a_validation_error_and_can_be_used_without_harm(TextureFormat color, int colorCount, TextureFormat depth, uint samples)
    {
        //Arrange
        using GpuSession session = Session();
        EngineProbe.RequirePatch("0030");
        TextureFormat* colors = stackalloc TextureFormat[colorCount];
        new Span<TextureFormat>(colors, colorCount).Fill(color);
        RenderBundleEncoderDescriptor descriptor = new RenderBundleEncoderDescriptor { ColorFormatCount = (nuint)colorCount, ColorFormats = colors, DepthStencilFormat = depth, SampleCount = samples };

        //Act
        WebGpu.DevicePushErrorScope(session.Device, ErrorFilter.Validation);
        RenderBundleEncoder encoder = WebGpu.DeviceCreateRenderBundleEncoder(session.Device, &descriptor);
        (PopErrorScopeStatus _, ErrorType type, string message) = session.PopErrorScope();
        WebGpu.DevicePushErrorScope(session.Device, ErrorFilter.Validation);
        RecordAndRelease(session, encoder);
        RenderBundle bundle = WebGpu.RenderBundleEncoderFinish(encoder, null);
        Render(session, bundle);
        ErrorType used = session.PopErrorScope().Type;

        //Assert
        type.Should().Be(ErrorType.Validation);
        message.Should().Contain("wgpuDeviceCreateRenderBundleEncoder");
        encoder.IsNull.Should().BeFalse();
        used.Should().Be(ErrorType.Validation);
        session.UncapturedErrors.Should().BeEmpty();
        WebGpu.RenderBundleRelease(bundle);
        WebGpu.RenderBundleEncoderRelease(encoder);
    }
}
