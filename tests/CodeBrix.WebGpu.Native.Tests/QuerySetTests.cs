using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// <c>QuerySetDestroy</c> followed by the normal release (wgpu-native-tools/patches/0018). Every test skips, with the
/// reason, when the machine has no adapter.
/// </summary>
public unsafe class QuerySetTests
{
    private static nuint LiveQuerySets(GpuSession session)
    {
        GlobalReport report = default;
        WebGpu.GenerateReport(session.Instance, &report);
        return report.Hub.QuerySets.NumKeptFromUser;
    }

    [Fact]
    public void a_destroyed_query_set_can_be_released_and_is_freed_then()
    {
        //Arrange
        using GpuSession session = GpuSession.CreateForThisPlatform();
        Assert.SkipWhen(session.SkipReason != null, session.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0018");
        QuerySetDescriptor descriptor = new QuerySetDescriptor { Type = QueryType.Occlusion, Count = 4 };
        QuerySet querySet = WebGpu.DeviceCreateQuerySet(session.Device, &descriptor);
        nuint created = LiveQuerySets(session);

        //Act
        WebGpu.QuerySetDestroy(querySet);
        WebGpu.QuerySetDestroy(querySet);
        uint count = WebGpu.QuerySetGetCount(querySet);
        WebGpu.QuerySetRelease(querySet);

        //Assert
        created.Should().Be((nuint)1);
        count.Should().Be(4u);
        LiveQuerySets(session).Should().Be((nuint)0);
        session.UncapturedErrors.Should().BeEmpty();
    }

    [Fact]
    public void a_destroyed_query_set_used_in_a_command_does_not_end_the_process()
    {
        //Arrange
        using GpuSession session = GpuSession.CreateForThisPlatform();
        Assert.SkipWhen(session.SkipReason != null, session.SkipReason ?? string.Empty);
        EngineProbe.RequirePatch("0018");
        QuerySetDescriptor descriptor = new QuerySetDescriptor { Type = QueryType.Occlusion, Count = 1 };
        QuerySet querySet = WebGpu.DeviceCreateQuerySet(session.Device, &descriptor);
        Buffer resolved = session.CreateBuffer(BufferUsage.QueryResolve | BufferUsage.CopySrc, 256);
        WebGpu.QuerySetDestroy(querySet);

        //Act
        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(session.Device, null);
        WebGpu.CommandEncoderResolveQuerySet(encoder, querySet, 0, 1, resolved, 0);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        WebGpu.CommandBufferRelease(commands);
        WebGpu.CommandEncoderRelease(encoder);
        WebGpu.QuerySetRelease(querySet);
        WebGpu.BufferRelease(resolved);

        //Assert
        LiveQuerySets(session).Should().Be((nuint)0);
    }
}
