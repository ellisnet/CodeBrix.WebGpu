using System;
using System.Linq;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// WGSL's float comparisons with a NaN on Vulkan (wgpu-native-tools/patches/0014): <c>!=</c> is true, as IEEE 754
/// defines it, and every other comparison is false. The engine's SPIR-V writer used the ordered not-equal
/// instruction, which is false for a NaN, so <c>x != x</c> never found one. Skips, with the reason, when the
/// machine has no adapter or the device is not a Vulkan one (Metal has the opt-in of
/// <see cref="MetalPreciseMathTests" />; WGSL promises nothing about NaNs).
/// </summary>
public unsafe class NanComparisonTests : IClassFixture<GpuFixture>
{
    // data[0] = 0: the NaN is 0/0 of a buffer value, so nothing can fold it; one result per element from data[1] on.
    private const string Comparisons =
        "@group(0) @binding(0) var<storage, read_write> data: array<u32>;\n"
        + "@compute @workgroup_size(1)\n"
        + "fn main() {\n"
        + "    let zero = bitcast<f32>(data[0]); let nan = zero / zero; let one = zero + 1.0;\n"
        + "    data[1] = select(0u, 1u, nan != nan);\n"
        + "    data[2] = select(0u, 1u, nan != one);\n"
        + "    data[3] = select(0u, 1u, one != nan);\n"
        + "    let v = vec3<f32>(one, nan, zero) != vec3<f32>(one, nan, one);\n"
        + "    data[4] = select(0u, 1u, v.x); data[5] = select(0u, 1u, v.y); data[6] = select(0u, 1u, v.z);\n"
        + "    data[7] = select(0u, 1u, one != one);\n"
        + "    data[8] = select(0u, 1u, one != zero);\n"
        + "    data[9] = select(0u, 1u, nan == nan);\n"
        + "    data[10] = select(0u, 1u, nan < one || nan <= one || nan > one || nan >= one);\n"
        + "}\n";

    private readonly GpuSession gpu;

    public NanComparisonTests(GpuFixture fixture)
    {
        gpu = fixture.Session;
    }

    [Fact]
    public void not_equal_is_true_for_a_nan_and_every_other_comparison_is_false()
    {
        //Arrange
        Assert.SkipWhen(gpu.SkipReason != null, gpu.SkipReason ?? string.Empty);
        Assert.SkipUnless(WebGpu.CodebrixDeviceGetBackend(gpu.Device) == BackendType.Vulkan, "Vulkan only (the SPIR-V the engine writes).");
        gpu.ClearUncapturedErrors();
        uint[] input = Enumerable.Repeat(7u, 11).ToArray();
        input[0] = 0u;

        //Act
        uint[] output = Run(input);

        //Assert
        output.Skip(1).Should().Equal(1u, 1u, 1u, 0u, 1u, 1u, 0u, 1u, 0u, 0u);
        gpu.UncapturedErrors.Should().BeEmpty();
    }

    private uint[] Run(uint[] input)
    {
        ulong size = (ulong)input.Length * sizeof(uint);
        ShaderModule module = gpu.CreateWgslModule(Comparisons);
        ComputePipeline pipeline = gpu.CreateComputePipeline(module, PipelineLayout.Null);
        Buffer storage = gpu.CreateBuffer(BufferUsage.Storage | BufferUsage.CopySrc | BufferUsage.CopyDst, size);
        Buffer readback = gpu.CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst, size);
        fixed (uint* data = input) WebGpu.QueueWriteBuffer(gpu.Queue, storage, 0, data, (nuint)size);
        BindGroupLayout layout = WebGpu.ComputePipelineGetBindGroupLayout(pipeline, 0);
        BindGroupEntry entry = new BindGroupEntry { Binding = 0, Buffer = storage, Size = size };
        BindGroupDescriptor descriptor = new BindGroupDescriptor { Layout = layout, EntryCount = 1, Entries = &entry };
        BindGroup group = WebGpu.DeviceCreateBindGroup(gpu.Device, &descriptor);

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
        uint[] output = new ReadOnlySpan<uint>(WebGpu.BufferGetConstMappedRange(readback, 0, (nuint)size), input.Length).ToArray();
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
}
