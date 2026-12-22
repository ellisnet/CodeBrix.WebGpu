using System;
using System.Linq;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// WGSL's float comparisons with a NaN on Vulkan: <c>!=</c> is true, as IEEE 754 defines it, and every other
/// comparison is false. Two patches make it so (wgpu-native-tools/patches): 0014, because the engine's SPIR-V writer
/// used the ordered not-equal instruction, which is false for a NaN, so <c>x != x</c> never found one; and 0015,
/// because Intel's Windows driver compiles as if no NaN existed unless the shader says otherwise. Skips, with the
/// reason, when the machine has no adapter or the device is not a Vulkan one (Metal has the opt-in of
/// <see cref="MetalPreciseMathTests" />; WGSL promises nothing about NaNs).
/// </summary>
public unsafe class NanComparisonTests : IClassFixture<GpuFixture>
{
    // The inputs, all read from the buffer so that nothing can fold them when the shader is compiled.
    private const int OtherZero = 11;
    private const int QuietNan = 12;
    private const int Infinity = 13;
    private const int OtherInfinity = 14;

    // The NaN's sources: 0/0 (which a compiler that ignores NaNs turns into 1), its bits, and a difference of infinities.
    private const string ZeroOverItself = "zero / zero";
    private const string ZeroOverOtherZero = "zero / bitcast<f32>(data[11])";
    private const string NanBits = "bitcast<f32>(data[12])";
    private const string InfinityMinusInfinity = "bitcast<f32>(data[13]) - bitcast<f32>(data[14])";

    private static readonly uint[] IeeeResults = { 1u, 1u, 1u, 0u, 1u, 1u, 0u, 1u, 0u, 0u };

    // data[0] = 0; one result per element from data[1] on. T is the float type under test.
    private const string Comparisons =
        "@group(0) @binding(0) var<storage, read_write> data: array<u32>;\n"
        + "@compute @workgroup_size(1)\n"
        + "fn main() {\n"
        + "    let zero = bitcast<f32>(data[0]); let nan = T(NAN); let one = T(zero + 1.0); let none = T(zero);\n"
        + "    data[1] = select(0u, 1u, nan != nan);\n"
        + "    data[2] = select(0u, 1u, nan != one);\n"
        + "    data[3] = select(0u, 1u, one != nan);\n"
        + "    let v = vec3<T>(one, nan, none) != vec3<T>(one, nan, one);\n"
        + "    data[4] = select(0u, 1u, v.x); data[5] = select(0u, 1u, v.y); data[6] = select(0u, 1u, v.z);\n"
        + "    data[7] = select(0u, 1u, one != one);\n"
        + "    data[8] = select(0u, 1u, one != none);\n"
        + "    data[9] = select(0u, 1u, nan == nan);\n"
        + "    data[10] = select(0u, 1u, nan < one || nan <= one || nan > one || nan >= one);\n"
        + "}\n";

    // A triangle over the whole target. Red and green are the fragment stage's nan != nan and nan == nan, blue and
    // alpha the vertex stage's.
    private const string Drawing =
        "@group(0) @binding(0) var<storage, read> data: array<u32>;\n"
        + "struct Varyings { @builtin(position) position: vec4<f32>, @location(0) @interpolate(flat) found: vec2<u32> }\n"
        + "@vertex fn vs(@builtin(vertex_index) index: u32) -> Varyings {\n"
        + "    let nan = bitcast<f32>(data[12]);\n"
        + "    let corner = vec2<f32>(f32((index << 1u) & 2u), f32(index & 2u));\n"
        + "    return Varyings(vec4<f32>(corner * 2.0 - 1.0, 0.0, 1.0), vec2<u32>(select(0u, 1u, nan != nan), select(0u, 1u, nan == nan)));\n"
        + "}\n"
        + "@fragment fn fs(input: Varyings) -> @location(0) vec4<f32> {\n"
        + "    let nan = bitcast<f32>(data[12]);\n"
        + "    return vec4<f32>(select(0.0, 1.0, nan != nan), select(0.0, 1.0, nan == nan), vec2<f32>(input.found));\n"
        + "}\n";

    private readonly GpuSession gpu;

    public NanComparisonTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    [Theory]
    [InlineData(ZeroOverItself)]
    [InlineData(ZeroOverOtherZero)]
    [InlineData(NanBits)]
    [InlineData(InfinityMinusInfinity)]
    public void not_equal_is_true_for_a_nan_and_every_other_comparison_is_false(string nan)
    {
        //Arrange
        RequireVulkan(gpu);

        //Act
        uint[] output = Run(gpu, Comparisons.Replace("NAN", nan).Replace("T(", "f32(").Replace("<T>", "<f32>"));

        //Assert
        output.Should().Equal(IeeeResults);
        gpu.UncapturedErrors.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ZeroOverItself)]
    [InlineData(NanBits)]
    public void half_floats_compare_with_a_nan_in_the_same_way(string nan)
    {
        //Arrange
        using GpuSession half = GpuSession.CreateWithFeatures(FeatureName.ShaderF16);
        RequireVulkan(half);

        //Act
        uint[] output = Run(half, "enable f16;\n" + Comparisons.Replace("NAN", nan).Replace("T(", "f16(").Replace("<T>", "<f16>"));

        //Assert
        output.Should().Equal(IeeeResults);
        half.UncapturedErrors.Should().BeEmpty();
    }

    [Fact]
    public void vertex_and_fragment_shaders_see_a_nan_too()
    {
        //Arrange
        RequireVulkan(gpu);

        //Act
        byte[] pixel = Draw(gpu, Drawing);

        //Assert
        pixel.Should().Equal(255, 0, 255, 0);
        gpu.UncapturedErrors.Should().BeEmpty();
    }

    private static void RequireVulkan(GpuSession session)
    {
        Assert.SkipWhen(session.SkipReason != null, session.SkipReason ?? string.Empty);
        Assert.SkipUnless(WebGpu.CodebrixDeviceGetBackend(session.Device) == BackendType.Vulkan, "Vulkan only (the SPIR-V the engine writes).");
        session.ClearUncapturedErrors();
    }

    private static uint[] CreateInput()
    {
        uint[] input = Enumerable.Repeat(7u, OtherInfinity + 1).ToArray();
        input[0] = 0u;
        input[OtherZero] = 0u;
        input[QuietNan] = 0x7FC00000u;
        input[Infinity] = 0x7F800000u;
        input[OtherInfinity] = 0x7F800000u;
        return input;
    }

    private static Buffer CreateInputBuffer(GpuSession session, out ulong size)
    {
        uint[] input = CreateInput();
        size = (ulong)input.Length * sizeof(uint);
        Buffer storage = session.CreateBuffer(BufferUsage.Storage | BufferUsage.CopySrc | BufferUsage.CopyDst, size);
        fixed (uint* data = input) WebGpu.QueueWriteBuffer(session.Queue, storage, 0, data, (nuint)size);
        return storage;
    }

    private static BindGroup CreateGroup(GpuSession session, BindGroupLayout layout, Buffer storage, ulong size)
    {
        BindGroupEntry entry = new BindGroupEntry { Binding = 0, Buffer = storage, Size = size };
        BindGroupDescriptor descriptor = new BindGroupDescriptor { Layout = layout, EntryCount = 1, Entries = &entry };
        return WebGpu.DeviceCreateBindGroup(session.Device, &descriptor);
    }

    private static uint[] Run(GpuSession gpu, string source)
    {
        ShaderModule module = gpu.CreateWgslModule(source);
        ComputePipeline pipeline = gpu.CreateComputePipeline(module, PipelineLayout.Null);
        Buffer storage = CreateInputBuffer(gpu, out ulong size);
        Buffer readback = gpu.CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst, size);
        BindGroupLayout layout = WebGpu.ComputePipelineGetBindGroupLayout(pipeline, 0);
        BindGroup group = CreateGroup(gpu, layout, storage, size);

        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(gpu.Device, null);
        ComputePassEncoder pass = WebGpu.CommandEncoderBeginComputePass(encoder, null);
        WebGpu.ComputePassEncoderSetPipeline(pass, pipeline);
        WebGpu.ComputePassEncoderSetBindGroup(pass, 0, group, 0, null);
        WebGpu.ComputePassEncoderDispatchWorkgroups(pass, 1, 1, 1);
        WebGpu.ComputePassEncoderEnd(pass);
        WebGpu.CommandEncoderCopyBufferToBuffer(encoder, storage, 0, readback, 0, size);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        WebGpu.QueueSubmit(gpu.Queue, 1, &commands);
        GpuSession.MapRead(gpu.Device, readback, (nuint)size).Should().Be(MapAsyncStatus.Success);
        uint[] output = new ReadOnlySpan<uint>(WebGpu.BufferGetConstMappedRange(readback, 0, (nuint)size), IeeeResults.Length + 1).Slice(1).ToArray();
        WebGpu.BufferUnmap(readback);

        WebGpu.CommandBufferRelease(commands);
        WebGpu.ComputePassEncoderRelease(pass);
        WebGpu.CommandEncoderRelease(encoder);
        WebGpu.BindGroupRelease(group);
        WebGpu.BindGroupLayoutRelease(layout);
        WebGpu.BufferRelease(readback);
        WebGpu.BufferRelease(storage);
        WebGpu.ComputePipelineRelease(pipeline);
        WebGpu.ShaderModuleRelease(module);
        return output;
    }

    // Draws the triangle into one RGBA8 pixel and reads it back.
    private static byte[] Draw(GpuSession gpu, string source)
    {
        const uint BytesPerRow = 256;
        ShaderModule module = gpu.CreateWgslModule(source);
        RenderPipeline pipeline = CreateRenderPipeline(gpu, module);
        Buffer storage = CreateInputBuffer(gpu, out ulong size);
        Buffer readback = gpu.CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst, BytesPerRow);
        BindGroupLayout layout = WebGpu.RenderPipelineGetBindGroupLayout(pipeline, 0);
        BindGroup group = CreateGroup(gpu, layout, storage, size);
        Extent3D extent = new Extent3D { Width = 1, Height = 1, DepthOrArrayLayers = 1 };
        TextureDescriptor textureDescriptor = new TextureDescriptor
        {
            Usage = TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            Dimension = TextureDimension.Dimension2D,
            Size = extent,
            Format = TextureFormat.RGBA8Unorm,
            MipLevelCount = 1,
            SampleCount = 1,
        };
        Texture texture = WebGpu.DeviceCreateTexture(gpu.Device, &textureDescriptor);
        TextureView view = WebGpu.TextureCreateView(texture, null);

        RenderPassColorAttachment attachment = new RenderPassColorAttachment
        {
            View = view,
            DepthSlice = Constants.DepthSliceUndefined,
            LoadOp = LoadOp.Clear,
            StoreOp = StoreOp.Store,
        };
        RenderPassDescriptor passDescriptor = new RenderPassDescriptor { ColorAttachmentCount = 1, ColorAttachments = &attachment };
        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(gpu.Device, null);
        RenderPassEncoder pass = WebGpu.CommandEncoderBeginRenderPass(encoder, &passDescriptor);
        WebGpu.RenderPassEncoderSetPipeline(pass, pipeline);
        WebGpu.RenderPassEncoderSetBindGroup(pass, 0, group, 0, null);
        WebGpu.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
        WebGpu.RenderPassEncoderEnd(pass);
        TexelCopyTextureInfo from = new TexelCopyTextureInfo { Texture = texture, Aspect = TextureAspect.All };
        TexelCopyBufferInfo to = new TexelCopyBufferInfo
        {
            Buffer = readback,
            Layout = new TexelCopyBufferLayout { BytesPerRow = BytesPerRow, RowsPerImage = 1 },
        };
        WebGpu.CommandEncoderCopyTextureToBuffer(encoder, &from, &to, &extent);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        WebGpu.QueueSubmit(gpu.Queue, 1, &commands);
        GpuSession.MapRead(gpu.Device, readback, (nuint)BytesPerRow).Should().Be(MapAsyncStatus.Success);
        byte[] pixel = new ReadOnlySpan<byte>(WebGpu.BufferGetConstMappedRange(readback, 0, (nuint)BytesPerRow), 4).ToArray();
        WebGpu.BufferUnmap(readback);

        WebGpu.CommandBufferRelease(commands);
        WebGpu.RenderPassEncoderRelease(pass);
        WebGpu.CommandEncoderRelease(encoder);
        WebGpu.TextureViewRelease(view);
        WebGpu.TextureRelease(texture);
        WebGpu.BindGroupRelease(group);
        WebGpu.BindGroupLayoutRelease(layout);
        WebGpu.BufferRelease(readback);
        WebGpu.BufferRelease(storage);
        WebGpu.RenderPipelineRelease(pipeline);
        WebGpu.ShaderModuleRelease(module);
        return pixel;
    }

    private static RenderPipeline CreateRenderPipeline(GpuSession gpu, ShaderModule module)
    {
        byte[] vs = "vs"u8.ToArray();
        byte[] fs = "fs"u8.ToArray();
        fixed (byte* vertexEntry = vs)
        fixed (byte* fragmentEntry = fs)
        {
            ColorTargetState target = new ColorTargetState { Format = TextureFormat.RGBA8Unorm, WriteMask = ColorWriteMask.All };
            FragmentState fragment = new FragmentState
            {
                Module = module,
                EntryPoint = WgpuString.FromPinned(fragmentEntry, fs.Length),
                TargetCount = 1,
                Targets = &target,
            };
            RenderPipelineDescriptor descriptor = default;
            descriptor.Vertex.Module = module;
            descriptor.Vertex.EntryPoint = WgpuString.FromPinned(vertexEntry, vs.Length);
            descriptor.Primitive.Topology = PrimitiveTopology.TriangleList;
            descriptor.Multisample.Count = 1;
            descriptor.Multisample.Mask = uint.MaxValue;
            descriptor.Fragment = &fragment;
            return WebGpu.DeviceCreateRenderPipeline(gpu.Device, &descriptor);
        }
    }
}
