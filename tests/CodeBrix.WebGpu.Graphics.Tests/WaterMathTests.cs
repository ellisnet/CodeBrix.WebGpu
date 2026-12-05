using System;
using System.Linq;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Water;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The CPU twins of the water surface shader's formulas (ported from the WebPlatform graphics crate's
/// water/tests_surface.rs and tests_shape_flow.rs): Fresnel, absorption and scattering, the soft shore, depth
/// reconstruction, the refraction fallback, the reflection fades and march, the bottom's normal, the caustic net, the
/// phases in double, the detail ripples, the sheen, the mask's edge fade, the flow's offsets, and the capture and draw
/// rules.
/// </summary>
public class WaterMathTests
{
    internal static Camera TestCamera() => new Camera { Position = new Vector3(0f, 4f, 8f), Target = new Vector3(0f, 0f, -2f) };

    [Fact]
    public void Fresnel_is_f0_head_on_rises_to_one_at_grazing_and_scales_by_reflectivity()
    {
        //Arrange
        float[] falling = Enumerable.Range(0, 101).Select(i => WaterMath.Fresnel(i / 100f, 1f)).ToArray();

        //Act and Assert
        WaterMath.Fresnel(1f, 1f).Should().BeApproximately(WaterMath.WaterF0, 1e-7f);
        WaterMath.Fresnel(0f, 1f).Should().BeApproximately(1f, 1e-7f);
        for (int i = 1; i < falling.Length; i++) falling[i].Should().BeLessThanOrEqualTo(falling[i - 1] + 1e-7f);
        WaterMath.Fresnel(0.5f, 0.5f).Should().BeApproximately(0.5f * WaterMath.Fresnel(0.5f, 1f), 1e-7f);
        WaterMath.Fresnel(0f, 3f).Should().Be(1f);
        WaterMath.Fresnel(0.3f, 0f).Should().Be(0f);
    }

    [Fact]
    public void Tint_clears_the_shallows_and_deep_water_turns_the_scattering_colour()
    {
        //Arrange
        WaterLook look = new WaterLook();
        Vector3 bottom = new Vector3(0.8f, 0.6f, 0.4f);

        //Act
        Vector3 t = WaterMath.Transmittance(look.Absorption, 2f);
        Vector3 deep = WaterMath.Tint(bottom, look.Absorption, look.ScatteringColor, look.Turbidity, Vector3.One, 500f);
        Vector3 dim = WaterMath.Tint(Vector3.Zero, look.Absorption, look.ScatteringColor, look.Turbidity, new Vector3(0.5f), 500f);
        float[] reds = Enumerable.Range(0, 50).Select(i => WaterMath.Tint(bottom, look.Absorption, look.ScatteringColor, look.Turbidity, Vector3.One, i * 0.2f).X).ToArray();

        //Assert
        Vector3.Distance(WaterMath.Tint(bottom, look.Absorption, look.ScatteringColor, look.Turbidity, Vector3.One, 0f), bottom).Should().BeLessThan(1e-6f);
        t.X.Should().BeLessThan(t.Y);
        t.Y.Should().BeLessThan(t.Z);
        t.X.Should().BeApproximately(MathF.Exp(-0.9f), 1e-6f);
        Vector3.Distance(deep, look.ScatteringColor).Should().BeLessThan(1e-4f);
        Vector3.Distance(dim, look.ScatteringColor * 0.5f).Should().BeLessThan(1e-4f);
        for (int i = 1; i < reds.Length; i++) reds[i].Should().BeLessThanOrEqualTo(reds[i - 1] + 1e-6f);
    }

    [Fact]
    public void Shore_fades_thin_water_out_smoothly()
    {
        //Assert
        WaterMath.Shore(0f, 0.12f).Should().Be(0f);
        WaterMath.Shore(0.12f, 0.12f).Should().Be(1f);
        WaterMath.Shore(5f, 0.12f).Should().Be(1f);
        WaterMath.Shore(0.06f, 0.12f).Should().BeApproximately(0.5f, 1e-6f);
        WaterMath.Shore(0f, 0f).Should().Be(1f);
    }

    [Fact]
    public void Reconstruct_brings_a_projected_point_back_within_1e4()
    {
        //Arrange
        Vector3[] points = { new Vector3(0f, 0f, -2f), new Vector3(1.5f, -0.4f, -3f), new Vector3(-2f, 1f, 0.5f) };

        //Act and Assert
        foreach (ProjectionKind projection in new[] { ProjectionKind.Perspective, ProjectionKind.Orthographic })
        {
            Camera camera = TestCamera();
            camera.Projection = projection;
            Matrix4x4 viewProjection = camera.GetViewProjectionMatrix(16f / 9f);
            Matrix4x4.Invert(viewProjection, out Matrix4x4 inverse);
            foreach (Vector3 point in points)
            {
                (Vector2 uv, float depth) = WaterMath.Project(viewProjection, point).Value;
                depth.Should().BeInRange(0f, 1f);
                Vector3.Distance(WaterMath.Reconstruct(inverse, uv, depth), point).Should().BeLessThan(1e-4f);
            }
        }

        WaterMath.Project(TestCamera().GetViewProjectionMatrix(1f), new Vector3(0f, 4f, 20f)).Should().BeNull();
    }

    [Fact]
    public void UsesShifted_falls_back_to_the_unshifted_view_where_something_is_in_front()
    {
        //Assert
        WaterMath.UsesShifted(0.8f, 0.6f).Should().BeTrue();
        WaterMath.UsesShifted(1f, 0.6f).Should().BeTrue();
        WaterMath.UsesShifted(0.4f, 0.6f).Should().BeFalse();
        WaterMath.UsesShifted(0.6f, 0.6f).Should().BeTrue();
    }

    [Fact]
    public void reflections_fade_at_the_screens_edge_and_where_the_ray_turns_back()
    {
        //Arrange
        Vector3 v = Vector3.Normalize(new Vector3(0f, 0.6f, 0.8f));

        //Act and Assert
        WaterMath.EdgeFade(new Vector2(0.5f)).Should().Be(1f);
        WaterMath.EdgeFade(new Vector2(0f, 0.5f)).Should().Be(0f);
        WaterMath.EdgeFade(new Vector2(0.5f, 1f)).Should().Be(0f);
        WaterMath.EdgeFade(new Vector2(0.05f, 0.5f)).Should().BeApproximately(0.5f, 1e-6f);
        WaterMath.FacingFade(new Vector3(0f, 0.6f, -0.8f), v).Should().Be(1f);
        WaterMath.FacingFade(v, v).Should().Be(0f);
        WaterMath.FacingFade(Vector3.Normalize(new Vector3(0f, -0.5f, -0.8f)), v).Should().Be(0f);
    }

    /// <summary>The scene depth of a synthetic world: a wall facing +Z at z = <paramref name="wall" /> (x -3 to 3, y 0 to 3), else sky.</summary>
    private static Func<Vector2, float> WallDepth(Camera camera, float aspect, float wall)
    {
        Matrix4x4 viewProjection = camera.GetViewProjectionMatrix(aspect);
        Matrix4x4.Invert(viewProjection, out Matrix4x4 inverse);
        return uv =>
        {
            Vector3 near = WaterMath.Reconstruct(inverse, uv, 0f);
            Vector3 far = WaterMath.Reconstruct(inverse, uv, 1f);
            Vector3 direction = far - near;
            if (MathF.Abs(direction.Z) < 1e-9f) return 1f;
            float t = (wall - near.Z) / direction.Z;
            Vector3 hit = near + (direction * t);
            if (!(t >= 0f && t <= 1f) || MathF.Abs(hit.X) > 3f || !(hit.Y >= 0f && hit.Y <= 3f)) return 1f;
            return WaterMath.Project(viewProjection, hit)?.Depth ?? 1f;
        };
    }

    [Fact]
    public void March_finds_a_wall_on_synthetic_depth_and_misses_open_sky()
    {
        //Arrange
        Camera camera = new Camera { Position = new Vector3(0f, 1f, 6f), Target = new Vector3(0f, 0.5f, 0f) };
        const float Aspect = 1.5f;
        Matrix4x4 viewProjection = camera.GetViewProjectionMatrix(Aspect);
        Matrix4x4.Invert(viewProjection, out Matrix4x4 inverse);
        Func<Vector2, float> depth = WallDepth(camera, Aspect, -2f);
        Vector3 start = new Vector3(0.3f, 0f, 1f);
        Vector3 direction = Vector3.Normalize(new Vector3(0.05f, 0.35f, -1f));

        //Act
        (Vector2 Uv, float Distance)? hit = WaterMath.March(depth, viewProjection, inverse, start, direction, 12f);
        (Vector2 Uv, float Depth)? expected = WaterMath.Project(viewProjection, start + (direction * ((-2f - start.Z) / direction.Z)));

        //Assert
        hit.Should().NotBeNull();
        (start + (direction * hit.Value.Distance)).Z.Should().BeApproximately(-2f, 0.15f);
        Vector2.Distance(hit.Value.Uv, expected.Value.Uv).Should().BeLessThan(0.01f);
        WaterMath.March(_ => 1f, viewProjection, inverse, start, Vector3.Normalize(new Vector3(0f, 1f, -0.2f)), 12f).Should().BeNull();
        WaterMath.March(depth, viewProjection, inverse, start, new Vector3(1f, 0.05f, 0f), 40f).Should().BeNull();
    }

    [Fact]
    public void BottomNormal_from_three_depth_points_is_the_planes_normal_facing_the_eye()
    {
        //Arrange
        Vector3 plane = Vector3.Normalize(new Vector3(0.2f, 1f, -0.1f));
        Vector3 u = Vector3.Normalize(Vector3.Cross(plane, Vector3.UnitZ));
        Vector3 w = Vector3.Cross(plane, u);
        Vector3 b = new Vector3(1f, -2f, 0.5f);

        //Act and Assert
        foreach ((Vector3 bx, Vector3 by) in new[] { (b + (u * 0.1f), b + (w * 0.1f)), (b + (w * 0.07f), b + (u * 0.05f)) })
        {
            Vector3.Distance(WaterMath.BottomNormal(b, bx, by, Vector3.UnitY), plane).Should().BeLessThan(1e-5f);
        }
    }

    [Fact]
    public void CausticNet_stays_in_range_moves_smoothly_and_follows_its_seed()
    {
        //Arrange
        float sum = 0f;
        int bright = 0;
        bool inRange = true;
        bool repeatable = true;
        bool smooth = true;

        //Act
        for (int i = 0; i < 400; i++)
        {
            Vector2 p = new Vector2(i * 0.037f, (i % 17) * 0.21f);
            float value = WaterMath.CausticNet(p, 0.3f, 1.1f, 1);
            if (!(value >= 0f && value <= 1f)) inRange = false;
            sum += value;
            if (value > 0.5f) bright++;
            if (value != WaterMath.CausticNet(p, 0.3f, 1.1f, 1)) repeatable = false;
            if (MathF.Abs(value - WaterMath.CausticNet(p, 0.3f + 1e-3f, 1.1f + 6e-4f, 1)) >= 0.05f) smooth = false;
        }

        int differs = Enumerable.Range(0, 100).Count(i => MathF.Abs(WaterMath.CausticNet(new Vector2(i * 0.13f, 0.4f), 0f, 0f, 1) - WaterMath.CausticNet(new Vector2(i * 0.13f, 0.4f), 0f, 0f, 2)) > 1e-3f);
        (float a, float b) = WaterMath.CausticPhases(10.0, 0.35f);
        (float a2, float b2) = WaterMath.CausticPhases(10.0 + (1.0 / 0.35f), 0.35f);

        //Assert
        inRange.Should().BeTrue();
        repeatable.Should().BeTrue();
        smooth.Should().BeTrue();
        bright.Should().BeInRange(11, 299);
        (sum / 400f).Should().BeInRange(0.0201f, 0.5999f);
        differs.Should().BeGreaterThan(30);
        a.Should().BeApproximately(a2, 1e-3f);
        WaterMath.CausticNet(new Vector2(0.4f, 0.7f), a, b, 1).Should().BeApproximately(WaterMath.CausticNet(new Vector2(0.4f, 0.7f), a2, b, 1), 1e-3f);
        b.Should().NotBe(b2);
    }

    [Fact]
    public void phases_are_computed_in_double_and_stay_exact_after_hours()
    {
        //Arrange
        Vector4[] waves = WaterMath.DetailWaves(0.06f, 0.35f, 1);

        //Act
        Vector4 late = WaterMath.DetailPhases(waves, 0.4f, 36_000.0);
        (float drift, float band) = WaterMath.SheenPhases(1000.25, 0.05f);

        //Assert
        WaterMath.CyclesToPhase(0.25).Should().BeApproximately(MathF.PI / 2f, 1e-6f);
        WaterMath.CyclesToPhase(1e5 + 0.25).Should().BeApproximately(MathF.PI / 2f, 1e-4f);
        for (int i = 0; i < 4; i++)
        {
            float expected = (float)GerstnerMath.RemEuclid(36_000.0 * waves[i].Z * (double)0.4f, Math.Tau);
            float phase = WaterMath.Lane(late, i);
            MathF.Sin(phase).Should().BeApproximately(MathF.Sin(expected), 2e-3f);
            MathF.Cos(phase).Should().BeApproximately(MathF.Cos(expected), 2e-3f);
            phase.Should().BeInRange(0f, MathF.Tau);
        }

        drift.Should().BeApproximately(0.0125f, 1e-6f);
        band.Should().BeApproximately(WaterMath.CyclesToPhase(0.075), 1e-4f);
    }

    [Fact]
    public void DetailWaves_follow_their_seed_and_their_strength_and_fade_far_away()
    {
        //Arrange
        Vector4[] a = WaterMath.DetailWaves(0.06f, 0.35f, 1);
        Vector4[] b = WaterMath.DetailWaves(0.06f, 0.35f, 2);
        Vector4 phases = WaterMath.DetailPhases(a, 0.4f, 3.0);

        //Act
        Vector2 close = WaterMath.DetailSlope(a, phases, new Vector2(1f, 2f), 0.001f);

        //Assert
        a.SequenceEqual(b).Should().BeFalse();
        a.Should().Equal(WaterMath.DetailWaves(0.06f, 0.35f, 1));
        a.Sum(w => w.W).Should().BeApproximately(0.06f, 1e-6f);
        a[0].Z.Should().BeApproximately(MathF.Tau / 0.35f, 1e-3f);
        close.Length().Should().BeGreaterThan(0f);
        close.Length().Should().BeLessThanOrEqualTo(0.06f + 1e-6f);
        WaterMath.DetailSlope(a, phases, new Vector2(1f, 2f), 1f).Should().Be(Vector2.Zero);
        WaterMath.DetailSlope(WaterMath.DetailWaves(0f, 0.35f, 1), phases, Vector2.One, 0.001f).Should().Be(Vector2.Zero);
    }

    [Fact]
    public void SheenColor_is_periodic_and_nothing_at_strength_zero()
    {
        //Arrange
        Vector3 mean = Enumerable.Range(0, 90).Select(i => WaterMath.SheenColor(i / 90f)).Aggregate(Vector3.Zero, (x, y) => x + y) / 90f;

        //Act and Assert
        for (int i = 0; i < 20; i++)
        {
            float film = i * 0.137f;
            Vector3.Distance(WaterMath.SheenColor(film), WaterMath.SheenColor(film + 1f)).Should().BeLessThan(1e-4f);
            Vector3 c = WaterMath.SheenColor(film);
            MathF.Min(c.X, MathF.Min(c.Y, c.Z)).Should().BeGreaterThanOrEqualTo(0f);
            MathF.Max(c.X, MathF.Max(c.Y, c.Z)).Should().BeLessThanOrEqualTo(1f);
        }

        Vector3.Distance(mean, new Vector3(0.5f)).Should().BeLessThan(1e-3f);
        WaterMath.SheenContribution(0.3f, 0.2f, 0f).Should().Be(Vector3.Zero);
        WaterMath.SheenContribution(0.3f, 0.5f, 1f).Length().Should().BeGreaterThan(WaterMath.SheenContribution(0.3f, 0f, 1f).Length());
        new WaterSheen().Strength.Should().Be(0f);
    }

    [Fact]
    public void the_gerstner_displacement_of_the_shader_matches_the_cpu_twin()
    {
        //Arrange - the vertex stage's formula, written out as the shader does it
        OpenWaterWaves waves = OpenWaterWaves.FromWind(1f, 6f, 8, 4);
        GerstnerWaveRecord[] records = waves.GetRecords(7.25);

        //Act and Assert
        foreach (Vector2 p in new[] { Vector2.Zero, new Vector2(3.5f, -2f), new Vector2(-11f, 6.5f) })
        {
            Vector3 d = Vector3.Zero;
            foreach (GerstnerWaveRecord r in records)
            {
                float a = (r.Direction.Z * ((r.Direction.X * p.X) + (r.Direction.Y * p.Y))) - r.Motion.Y;
                d += new Vector3(-r.Motion.X * r.Direction.X * MathF.Sin(a), r.Direction.W * MathF.Cos(a), -r.Motion.X * r.Direction.Y * MathF.Sin(a));
            }

            Vector3.Distance(d, waves.DisplacementAt(p.X, p.Y, 7.25)).Should().BeLessThan(1e-4f);
        }
    }

    [Fact]
    public void MaskOpacity_fades_smoothly_from_the_threshold_and_draws_nothing_below_it()
    {
        //Act and Assert
        WaterMath.MaskOpacity(0f, 0f).Should().BeNull();
        WaterMath.MaskOpacity(0.3f, 0.3f).Should().BeNull();
        WaterMath.MaskOpacity(float.NaN, 0f).Should().BeNull();
        WaterMath.MaskOpacity(1f, 0f).Should().Be(1f);
        WaterMath.MaskOpacity(1f, 0.5f).Should().Be(1f);
        WaterMath.MaskOpacity(0.5f, 0f).Value.Should().BeApproximately(0.5f, 1e-6f);
        foreach (float threshold in new[] { 0f, 0.25f, 0.9f })
        {
            float previous = 0f;
            for (int i = 1; i <= 200; i++)
            {
                float c = threshold + ((1f - threshold) * i / 200f);
                float o = WaterMath.MaskOpacity(c, threshold).Value;
                o.Should().BeGreaterThanOrEqualTo(previous - 1e-6f);
                (o - previous).Should().BeLessThan(0.02f);
                previous = o;
            }

            WaterMath.MaskOpacity(threshold + 1e-4f, threshold).Value.Should().BeLessThan(1e-3f);
        }
    }

    [Fact]
    public void flow_carries_the_detail_ripples_exactly_and_keeps_their_phases_wrapped()
    {
        //Arrange
        Vector4[] waves = WaterMath.DetailWaves(0.06f, 0.35f, 3);
        Vector2 flow = new Vector2(1.2f, -0.4f);

        //Act and Assert - the flowing pattern at p is the still pattern at p - flow * t
        foreach (double t in new[] { 0.0, 1.5, 33.0 })
        {
            Vector4 flowing = WaterMath.DetailPhasesFlowing(waves, 0.4f, flow, t);
            Vector4 still = WaterMath.DetailPhases(waves, 0.4f, t);
            foreach (Vector2 p in new[] { new Vector2(0.3f, 0.2f), new Vector2(-4f, 7f) })
            {
                Vector2 a = WaterMath.DetailSlope(waves, flowing, p, 0.001f);
                Vector2 b = WaterMath.DetailSlope(waves, still, p - (flow * (float)t), 0.001f);
                Vector2.Distance(a, b).Should().BeLessThan(2e-4f);
            }
        }

        WaterMath.DetailPhasesFlowing(waves, 0.4f, Vector2.Zero, 1234.5).Should().Be(WaterMath.DetailPhases(waves, 0.4f, 1234.5));
        foreach (double t in new[] { 3600.0 * 10, 3600.0 * 1000 })
        {
            Vector4 now = WaterMath.DetailPhasesFlowing(waves, 0.4f, flow, t);
            Vector4 next = WaterMath.DetailPhasesFlowing(waves, 0.4f, flow, t + (1.0 / 60.0));
            for (int i = 0; i < 4; i++)
            {
                WaterMath.Lane(now, i).Should().BeInRange(0f, MathF.Tau);
                float step = (float)GerstnerMath.RemEuclid(WaterMath.Lane(next, i) - WaterMath.Lane(now, i), Math.Tau);
                float expected = (float)GerstnerMath.RemEuclid(waves[i].Z * (0.4 + ((waves[i].X * flow.X) + (waves[i].Y * flow.Y))) / 60.0, Math.Tau);
                bool close = MathF.Abs(step - expected) <= 2e-3f || MathF.Abs(step + MathF.Tau - expected) <= 2e-3f || MathF.Abs(step - (expected + MathF.Tau)) <= 2e-3f;
                close.Should().BeTrue();
            }
        }
    }

    [Fact]
    public void CausticFlow_carries_the_net_with_no_growing_number_and_no_jump()
    {
        //Arrange
        const uint Seed = 4;
        Vector2 flow = new Vector2(0.9f, 0.35f);
        const float Scale = 1.4f;

        //Act
        CausticFlowOffset still = WaterMath.CausticFlow(Vector2.Zero, Scale, 5000.0);

        //Assert - zero flow: nothing moves
        (still.CellX, still.CellY, still.Fraction, still.Shifts).Should().Be((0, 0, Vector2.Zero, Vector2.Zero));
        foreach (double t in new[] { 0.0, 0.7, 3.3, 11.0 })
        {
            CausticFlowOffset moved = WaterMath.CausticFlow(flow, Scale, t);
            MathF.Min(moved.Fraction.X, moved.Fraction.Y).Should().BeGreaterThanOrEqualTo(0f);
            MathF.Max(moved.Fraction.X, moved.Fraction.Y).Should().BeLessThan(1f);
            MathF.Min(moved.Shifts.X, moved.Shifts.Y).Should().BeGreaterThanOrEqualTo(0f);
            MathF.Max(moved.Shifts.X, moved.Shifts.Y).Should().BeLessThanOrEqualTo(MathF.Tau);
            foreach (Vector2 p in new[] { new Vector2(0.4f, 0.7f), new Vector2(3.1f, -2.2f), new Vector2(-5.5f, 1.25f) })
            {
                float net = WaterMath.CausticNetMoved(p - moved.Fraction, 0.3f, 1.1f, moved.Shifts, moved.CellX, moved.CellY, Seed);
                net.Should().BeApproximately(WaterMath.CausticNet(p - (flow * Scale * (float)t), 0.3f, 1.1f, Seed), 2e-3f);
            }
        }

        foreach (double t in new[] { 3600.0 * 10, 3600.0 * 500 })
        {
            for (int k = 0; k < 40; k++)
            {
                double t0 = t + (k * 0.37);
                CausticFlowOffset a = WaterMath.CausticFlow(flow, Scale, t0);
                CausticFlowOffset b = WaterMath.CausticFlow(flow, Scale, t0 + (1.0 / 120.0));
                foreach (Vector2 p in new[] { new Vector2(0.4f, 0.7f), new Vector2(3.1f, -2.2f) })
                {
                    float nb = WaterMath.CausticNetMoved(p - b.Fraction, 0.3f, 1.1f, b.Shifts, b.CellX, b.CellY, Seed);
                    Vector2 step = flow * Scale / 120f;
                    float carried = WaterMath.CausticNetMoved(p - step - a.Fraction, 0.3f, 1.1f, a.Shifts, a.CellX, a.CellY, Seed);
                    nb.Should().BeApproximately(carried, 3e-3f);
                }
            }
        }
    }

    [Fact]
    public void flow_carries_the_sheens_bands_and_keeps_its_phase_wrapped()
    {
        //Arrange
        Vector2 flow = new Vector2(-0.6f, 0.25f);
        const float Scale = 0.35f;
        double rate = WaterMath.SheenFlowRate(flow, Scale);
        float Band(Vector2 p, float phase) => MathF.Sin(((float)((p.X * WaterMath.SheenBandAxis.X) + (p.Y * WaterMath.SheenBandAxis.Y)) * Scale) + phase);

        //Act and Assert
        foreach (double t in new[] { 0.0, 2.0, 77.0 })
        {
            float flowing = WaterMath.SheenPhasesFlowing(t, 0.05f, rate).Band;
            float still = WaterMath.SheenPhases(t, 0.05f).Band;
            foreach (Vector2 p in new[] { new Vector2(1f, 2f), new Vector2(-3f, 0.5f) }) Band(p, flowing).Should().BeApproximately(Band(p - (flow * (float)t), still), 1e-3f);
        }

        WaterMath.SheenPhasesFlowing(999.0, 0.05f, 0.0).Should().Be(WaterMath.SheenPhases(999.0, 0.05f));
        (float drift, float late) = WaterMath.SheenPhasesFlowing(3600.0 * 200, 0.05f, rate);
        late.Should().BeInRange(0f, MathF.Tau);
        drift.Should().BeGreaterThanOrEqualTo(0f);
        drift.Should().BeLessThan(1f);
    }

    [Fact]
    public void CapturePlan_reads_one_or_four_samples_of_depth32float_and_refuses_the_rest()
    {
        //Arrange
        Action none = () => WaterMath.CapturePlan(1, TextureFormat.Undefined);
        Action other = () => WaterMath.CapturePlan(1, TextureFormat.Depth24Plus);
        Action two = () => WaterMath.CapturePlan(2, TextureFormat.Depth32Float);

        //Act and Assert
        WaterMath.CapturePlan(1, TextureFormat.Depth32Float).Should().Be(DepthRead.Single);
        WaterMath.CapturePlan(4, TextureFormat.Depth32Float).Should().Be(DepthRead.Multisampled);
        none.Should().Throw<ArgumentException>().WithMessage("*has none*").WithMessage("*Depth32Float*");
        other.Should().Throw<ArgumentException>().WithMessage("*Depth24Plus*").WithMessage("*depthFormat: TextureFormat.Depth32Float*");
        two.Should().Throw<ArgumentException>();
        (Multisampling.MultisampledUsage(TextureFormat.Depth32Float) & TextureUsage.TextureBinding).Should().Be(TextureUsage.TextureBinding);
    }

    [Fact]
    public void DrawRefusal_needs_this_frames_capture_on_the_same_target()
    {
        //Assert
        WaterMath.DrawRefusal(3, 3, true).Should().BeNull();
        WaterMath.DrawRefusal(null, 3, true).Should().Contain("CaptureScene");
        WaterMath.DrawRefusal(2, 3, true).Should().Contain("CaptureScene");
        WaterMath.DrawRefusal(3, 3, false).Should().Contain("another target");
    }
}
