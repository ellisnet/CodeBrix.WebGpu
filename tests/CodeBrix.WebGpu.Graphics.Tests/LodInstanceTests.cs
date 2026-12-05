using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Lighting;
using CodeBrix.WebGpu.Graphics.Models;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The level-of-detail choice on the CPU (ported from the WebPlatform graphics crate's lod_tests.rs): which levels at which
/// distance, the fade bands, the hysteresis, the quality scale, the cut-off, sets of instances, what is reported as shown,
/// and culling first.
/// </summary>
public class LodInstanceTests
{
    private const float Inf = float.PositiveInfinity;

    /// <summary>Levels with these maximum distances and no instances.</summary>
    private static LodInstance Lod(params float[] distances) => new LodInstance(Matrix4x4.Identity, distances.Select(d => new LodLevel(Array.Empty<ModelInstance>(), d)));

    private static LodState At(float[] levels, float band, float scale, float distance) => LodInstance.ChooseLevels(levels, band, scale, distance);

    /// <summary>The draws of a state for levels of these sizes: (level, instance, code) for every instance of every shown level.</summary>
    private static List<(int Level, int Instance, uint Code)> LodDraws(LodState state, params int[] sizes)
    {
        List<(int, int, uint)> draws = new List<(int, int, uint)>();
        (int first, uint firstCode, int second, uint secondCode) = state.Draws();
        foreach ((int level, uint code) in new[] { (first, firstCode), (second, secondCode) })
        {
            if (level < 0 || level >= sizes.Length) continue;
            for (int instance = 0; instance < sizes[level]; instance++) draws.Add((level, instance, code));
        }

        return draws;
    }

    [Fact]
    public void ChooseLevels_uses_each_level_out_to_its_distance()
    {
        //Arrange
        float[] levels = { 10f, 50f, Inf };

        //Act / Assert
        At(levels, 0f, 1f, 0f).Should().Be(LodState.Whole(0));
        At(levels, 0f, 1f, 9.99f).Should().Be(LodState.Whole(0));
        At(levels, 0f, 1f, 10f).Should().Be(LodState.Whole(1));
        At(levels, 0f, 1f, 49f).Should().Be(LodState.Whole(1));
        At(levels, 0f, 1f, 50f).Should().Be(LodState.Whole(2));
        At(levels, 0f, 1f, 1e9f).Should().Be(LodState.Whole(2));
    }

    [Fact]
    public void ChooseLevels_draws_both_levels_with_complementary_patterns_inside_a_fade_band()
    {
        //Arrange - level 0 out to 100 m, band 0.1: from 90 m to 100 m level 0 fades out as level 1 fades in
        float[] levels = { 100f, Inf };

        //Act / Assert
        At(levels, 0.1f, 1f, 89.9f).Should().Be(LodState.Whole(0));
        At(levels, 0.1f, 1f, 90f).Should().Be(LodState.Whole(0));
        At(levels, 0.1f, 1f, 95f).Should().Be(LodState.Fade(0, 1, 0.5f));
        At(levels, 0.1f, 1f, 92.5f).Should().Be(LodState.Fade(0, 1, 0.25f));
        At(levels, 0.1f, 1f, 99.999f).Should().Be(LodState.Whole(1));
        At(levels, 0.1f, 1f, 100f).Should().Be(LodState.Whole(1));
        float last = 0f;
        for (int i = 0; i <= 1000; i++)
        {
            float d = 90f + (i * 0.01f);
            LodState state = At(levels, 0.1f, 1f, d);
            float progress = state.Kind == LodStateKind.Fading ? state.Progress : state.Level == 0 ? 0f : 1f;
            (progress >= last && progress - last <= (1f / 64f) + 1e-6f).Should().BeTrue(d + ": " + last + " -> " + progress);
            last = progress;
        }

        LodState fade = At(levels, 0.1f, 1f, 95f);
        (int first, uint firstCode, int second, uint secondCode) = fade.Draws();
        (first, firstCode, second, secondCode).Should().Be((0, LodDither.Outgoing | 32u, 1, LodDither.Incoming | 32u));
        for (uint y = 0; y < 16; y++)
        {
            for (uint x = 0; x < 16; x++) LodDither.Keeps(x, y, firstCode).Should().NotBe(LodDither.Keeps(x, y, secondCode));
        }

        LodDither.Coverage(firstCode).Should().Be(fade.Coverage(0));
        LodDither.Coverage(secondCode).Should().Be(fade.Coverage(1));
        At(levels, 0f, 1f, 99f).Should().Be(LodState.Whole(0));
        At(levels, 0f, 1f, 100f).Should().Be(LodState.Whole(1));
    }

    [Fact]
    public void ChooseLevels_never_reaches_a_band_back_past_the_level_before()
    {
        //Arrange
        float[] levels = { 100f, 105f, Inf };

        //Act / Assert
        At(levels, 0.1f, 1f, 99.99f).Should().Be(LodState.Whole(1));
        At(levels, 0.1f, 1f, 100f).Should().Be(LodState.Whole(1));
        At(levels, 0.1f, 1f, 102.5f).Should().Be(LodState.Fade(1, 2, 0.5f));
        At(new[] { 100f, 200f }, 1f, 1f, 50f).Should().Be(LodState.Fade(0, 1, 0.5f));
        At(new[] { 100f, 200f }, 1f, 1f, 150f).Should().Be(LodState.Fade(1, -1, 0.5f));
        At(new[] { 100f, 200f }, 7f, 1f, 50f).Should().Be(At(new[] { 100f, 200f }, 1f, 1f, 50f));
        At(new[] { 100f, 200f }, float.NaN, 1f, 99f).Should().Be(LodState.Whole(0));
    }

    [Fact]
    public void ChooseLevels_cuts_off_the_last_level_only_when_it_has_a_maximum_distance_and_then_fades_it_out()
    {
        //Arrange
        float[] levels = { 50f, 500f };

        //Act / Assert
        At(new[] { 50f, Inf }, 0.1f, 1f, 1e7f).Should().Be(LodState.Whole(1));
        At(levels, 0.1f, 1f, 400f).Should().Be(LodState.Whole(1));
        At(levels, 0.1f, 1f, 475f).Should().Be(LodState.Fade(1, -1, 0.5f));
        At(levels, 0.1f, 1f, 499.999f).Should().Be(LodState.BeyondCutOff);
        At(levels, 0.1f, 1f, 500f).Should().Be(LodState.BeyondCutOff);
        At(levels, 0.1f, 1f, 9000f).Should().Be(LodState.BeyondCutOff);
        LodDraws(At(levels, 0.1f, 1f, 475f), 1, 1).Should().Equal((1, 0, LodDither.Outgoing | 32u));
        LodDraws(At(levels, 0.1f, 1f, 500f), 1, 1).Should().BeEmpty();
        At(levels, 0f, 1f, 499f).Should().Be(LodState.Whole(1));
        At(levels, 0f, 1f, 500f).Should().Be(LodState.BeyondCutOff);
    }

    [Fact]
    public void ChooseLevels_moves_every_distance_by_the_quality_scale()
    {
        //Arrange
        float[] levels = { 100f, 400f };

        //Act / Assert
        At(levels, 0f, 2f, 150f).Should().Be(LodState.Whole(0));
        At(levels, 0f, 2f, 700f).Should().Be(LodState.Whole(1));
        At(levels, 0f, 2f, 800f).Should().Be(LodState.BeyondCutOff);
        At(levels, 0f, 0.5f, 60f).Should().Be(LodState.Whole(1));
        At(levels, 0.1f, 0.5f, 47.5f).Should().Be(LodState.Fade(0, 1, 0.5f));
        foreach (float bad in new[] { 0f, -2f, float.NaN, Inf }) At(levels, 0f, bad, 150f).Should().Be(LodState.Whole(1));
    }

    [Fact]
    public void the_hysteresis_holds_a_boundary_in_both_directions()
    {
        //Arrange - a hard cut at 100 m, 2 % slack
        float[] levels = { 100f, Inf };
        LodChoice choice = LodChoice.Initial;
        LodState Walk(float d) => choice.Select(levels, d, 0f, 0.02f, 1f);

        //Act / Assert
        Walk(95f).Should().Be(LodState.Whole(0));
        Walk(100.5f).Should().Be(LodState.Whole(0));
        Walk(102f).Should().Be(LodState.Whole(0));
        Walk(102.1f).Should().Be(LodState.Whole(1));
        foreach (float d in new[] { 100.4f, 99.6f, 101f, 99.2f, 100f }) Walk(d).Should().Be(LodState.Whole(1));
        Walk(98.1f).Should().Be(LodState.Whole(1));
        Walk(98f).Should().Be(LodState.Whole(0));
        foreach (float d in new[] { 99f, 100f, 101.5f, 100.9f }) Walk(d).Should().Be(LodState.Whole(0));
        LodInstance.FollowDistance(null, 50f, 0.02f).Should().Be(50f);
        LodInstance.FollowDistance(10f, 50f, 0.02f).Should().Be(49f);
        LodInstance.FollowDistance(90f, 50f, 0.02f).Should().Be(51f);
        LodInstance.FollowDistance(50.5f, 50f, 0.02f).Should().Be(50.5f);
        LodInstance.FollowDistance(50.5f, 50f, 0f).Should().Be(50f);
        LodInstance.FollowDistance(1f, 50f, 9f).Should().Be(25f);
        LodInstance.FollowDistance(50.5f, 50f, float.NaN).Should().Be(50f);
    }

    [Fact]
    public void the_hysteresis_keeps_a_fade_continuous()
    {
        //Arrange
        float[] levels = { 100f, Inf };
        LodChoice choice = LodChoice.Initial;
        static float Progress(LodState state) => state.Kind == LodStateKind.Fading ? state.Progress : state.Level == 0 ? 0f : 1f;
        float last = Progress(choice.Select(levels, 85f, 0.1f, 0.02f, 1f));
        IEnumerable<float> path = Enumerable.Range(0, 301).Select(i => 85f + (i * 0.1f)).Concat(Enumerable.Range(0, 301).Select(i => 115f - (i * 0.1f)));

        //Act / Assert
        foreach (float d in path)
        {
            float now = Progress(choice.Select(levels, d, 0.1f, 0.02f, 1f));
            MathF.Abs(now - last).Should().BeLessThanOrEqualTo(2f / 64f);
            last = now;
        }
    }

    [Fact]
    public void a_level_made_of_a_set_of_instances_fades_as_one()
    {
        //Arrange
        LodState state = LodState.Fade(0, 1, 0.25f);
        uint outgoing = LodDither.Outgoing | 16u;
        uint incoming = LodDither.Incoming | 16u;

        //Act / Assert
        LodDraws(state, 1, 3).Should().Equal((0, 0, outgoing), (1, 0, incoming), (1, 1, incoming), (1, 2, incoming));
        LodDraws(LodState.Whole(1), 1, 3).Should().Equal((1, 0, 0u), (1, 1, 0u), (1, 2, 0u));
        LodDraws(LodState.Whole(0), 0, 3).Should().BeEmpty();
        foreach (LodState hidden in new[] { LodState.Culled, LodState.BeyondCutOff, LodState.NotDrawn }) LodDraws(hidden, 1, 3).Should().BeEmpty();
    }

    [Fact]
    public void the_state_says_which_levels_are_shown_and_how_far_through_a_fade()
    {
        //Arrange
        LodState fading = LodState.Fade(1, 2, 0.25f);
        LodInstance lod = Lod(10f, 20f, 30f);

        //Act / Assert
        fading.GetShownLevels().Should().Equal((1, 0.75f), (2, 0.25f));
        (fading.IsShown(1) && fading.IsShown(2) && !fading.IsShown(0) && fading.IsFading).Should().BeTrue();
        (fading.Coverage(1), fading.Coverage(2), fading.Coverage(0)).Should().Be((0.75f, 0.25f, 0f));
        LodState.Fade(2, -1, 0.5f).GetShownLevels().Should().Equal((2, 0.5f));
        LodState.Whole(0).GetShownLevels().Should().Equal((0, 1f));
        LodState.Whole(0).IsFading.Should().BeFalse();
        foreach (LodState hidden in new[] { LodState.Culled, LodState.BeyondCutOff, LodState.NotDrawn }) (hidden.GetShownLevels().Length == 0 && !hidden.IsShown(0)).Should().BeTrue();
        default(LodState).Should().Be(LodState.NotDrawn);
        lod.State.Should().Be(LodState.NotDrawn);
        lod.World = Matrix4x4.CreateTranslation(0f, 0f, -19.5f);
        LodState state = lod.Select(Vector3.Zero, 1f);
        state.Should().Be(LodState.Fade(1, 2, 0.75f));
        lod.State.Should().Be(state);
        lod.GetShownLevels().Count().Should().Be(2);
        lod.World = Matrix4x4.CreateTranslation(0f, 0f, -100f);
        lod.Select(Vector3.Zero, 1f).Should().Be(LodState.BeyondCutOff);
        lod.GetShownLevels().Count().Should().Be(0);
    }

    [Fact]
    public void LodCulled_leaves_out_an_object_outside_every_view_before_its_distance_is_measured()
    {
        //Arrange - the default camera at z = 5 looking at -Z; an object's bounds a 2 m cube round its origin
        CullVolume view = CullVolume.FromCamera(new Camera(), 1f);
        (Vector3, Vector3)? bounds = (new Vector3(-1f), new Vector3(1f));
        static Matrix4x4 At(float x, float z) => Matrix4x4.CreateTranslation(x, 0f, z);
        ShadowView sun = new ShadowView();
        Shadows.SunShadowView(-Vector3.UnitY, new Vector3(-30f), new Vector3(30f), 2048, sun).Should().BeTrue();
        LodInstance lod = Lod(100f, Inf);
        lod.World = At(0f, -50f);

        //Act
        lod.Select(Vector3.Zero, 1f);
        lod.MarkCulled();

        //Assert
        LodInstance.LodCulled(view, ReadOnlySpan<CullVolume>.Empty, true, false, bounds, At(0f, 0f)).Should().BeFalse();
        LodInstance.LodCulled(view, ReadOnlySpan<CullVolume>.Empty, true, false, bounds, At(0f, 20f)).Should().BeTrue();
        LodInstance.LodCulled(view, ReadOnlySpan<CullVolume>.Empty, true, false, bounds, At(80f, 0f)).Should().BeTrue();
        LodInstance.LodCulled(view, ReadOnlySpan<CullVolume>.Empty, true, true, bounds, At(80f, 0f)).Should().BeFalse();
        LodInstance.LodCulled(view, ReadOnlySpan<CullVolume>.Empty, false, false, bounds, At(80f, 0f)).Should().BeFalse();
        LodInstance.LodCulled(view, new[] { sun.Volume }, true, false, bounds, At(0f, 20f)).Should().BeFalse();
        LodInstance.LodCulled(view, ReadOnlySpan<CullVolume>.Empty, false, true, null, At(0f, 0f)).Should().BeTrue();
        lod.State.Should().Be(LodState.Culled);
        lod.GetShownLevels().Count().Should().Be(0);
    }

    [Fact]
    public void UnionBounds_is_the_union_of_the_placed_boxes()
    {
        //Arrange
        (Vector3, Vector3) unit = (new Vector3(-0.5f), new Vector3(0.5f));
        (Vector3, Vector3, Matrix4x4)[] boxes =
        {
            (unit.Item1, unit.Item2, Matrix4x4.CreateTranslation(10f, 0f, 0f)),
            (unit.Item1, unit.Item2, Matrix4x4.CreateScale(4f)),
            (Vector3.One, Vector3.Zero, Matrix4x4.Identity),
        };

        //Act / Assert
        LodInstance.UnionBounds(boxes).Should().Be((new Vector3(-2f), new Vector3(10.5f, 2f, 2f)));
        LodInstance.UnionBounds(Array.Empty<(Vector3, Vector3, Matrix4x4)>()).Should().BeNull();
        Lod(10f).Bounds.Should().BeNull();
    }

    [Fact]
    public void levels_must_have_growing_distances_and_only_the_last_may_have_no_end()
    {
        //Arrange
        static void Make(params float[] distances) => Lod(distances);
        LodInstance lod = Lod(10f, 20f);

        //Act / Assert
        foreach (float[] bad in new[] { Array.Empty<float>(), new[] { 0f }, new[] { float.NaN }, new[] { 10f, 10f }, new[] { 20f, 10f }, new[] { Inf, 10f } })
        {
            Action make = () => Make(bad);
            make.Should().Throw<ArgumentException>();
        }

        Make(10f, Inf);
        Make(10f, 20f);
        Action tooFar = () => lod.SetMaxDistance(0, 25f);
        tooFar.Should().Throw<ArgumentException>();
        Action missing = () => lod.SetMaxDistance(5, 25f);
        missing.Should().Throw<ArgumentOutOfRangeException>();
        lod.Levels[0].MaxDistance.Should().Be(10f);
        lod.SetMaxDistance(1, Inf);
        lod.Levels[1].MaxDistance.Should().Be(Inf);
        (lod.FadeBand, lod.Hysteresis, lod.NeverCull).Should().Be((LodInstance.DefaultFadeBand, LodInstance.DefaultHysteresis, false));
    }
}
