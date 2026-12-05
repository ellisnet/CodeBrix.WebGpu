using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>The frame figures of the model renderer (host tests ported from the WebPlatform graphics crate's model_renderer.rs stats and pair tests).</summary>
public class ModelRenderStatsTests
{
    /// <summary>What recording one draw adds: a draw call, and its instances unless it is the back faces of a two-pass part.</summary>
    private static void Record(ref ModelRenderStats stats, int count, bool backFaces)
    {
        stats.DrawCalls++;
        if (!backFaces) stats.Instances += count;
    }

    [Fact]
    public void CountHalf_counts_the_draws_per_half_and_the_totals_are_their_sums()
    {
        //Arrange
        ModelRenderStats stats = default;

        //Act - pair 1: three opaque draws of 4, 1 and 2 instances; a blended two-pass part of 3 instances (two draws, counted once) and one blended draw of 1
        (int, int) before = (stats.DrawCalls, stats.Instances);
        Record(ref stats, 4, false);
        Record(ref stats, 1, false);
        Record(ref stats, 2, false);
        stats.CountHalf(false, before.Item1, before.Item2);
        before = (stats.DrawCalls, stats.Instances);
        Record(ref stats, 3, true);
        Record(ref stats, 3, false);
        Record(ref stats, 1, false);
        stats.CountHalf(true, before.Item1, before.Item2);
        (int, int, int, int) firstPair = (stats.OpaqueDrawCalls, stats.OpaqueInstances, stats.BlendedDrawCalls, stats.BlendedInstances);

        // pair 2: blended only (EndBlended without EndOpaque), then an empty opaque half of pair 3
        before = (stats.DrawCalls, stats.Instances);
        Record(ref stats, 5, false);
        stats.CountHalf(true, before.Item1, before.Item2);
        before = (stats.DrawCalls, stats.Instances);
        stats.CountHalf(false, before.Item1, before.Item2);

        //Assert
        firstPair.Should().Be((3, 7, 3, 4));
        (stats.OpaqueDrawCalls, stats.BlendedDrawCalls, stats.BlendedInstances).Should().Be((3, 4, 9));
        stats.DrawCalls.Should().Be(stats.OpaqueDrawCalls + stats.BlendedDrawCalls);
        stats.Instances.Should().Be(stats.OpaqueInstances + stats.BlendedInstances);
        (stats.DrawCalls, stats.Instances).Should().Be((7, 16));
    }

    [Fact]
    public void CountLights_keeps_the_most_any_pair_chose()
    {
        //Arrange
        ModelRenderStats stats = default;

        //Act
        stats.CountLights(16, 4);
        stats.CountLights(3, 1);
        stats.CountLights(0, 0);

        //Assert
        (stats.LocalLights, stats.ShadowedSpotlights).Should().Be((16, 4), "a later pair with fewer lights does not lower them");
    }
}
