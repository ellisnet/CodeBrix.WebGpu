using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Lighting;
using CodeBrix.WebGpu.Graphics.Shaders;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The CPU half of the model renderer's shadows (ported from the WebPlatform graphics crate's lighting/shadows.rs tests):
/// the settings' defaults, the sun's and a spotlight's views and volumes, which spotlights cast, and the sun's cascades -
/// their splits, reach, slice spheres, fit inside the region, texel snapping and the twin of the shader's cascade choice.
/// </summary>
public class ShadowsTests
{
    private static readonly Vector3 Sun = new Vector3(-0.4f, -1f, -0.5f);

    private static Vector3 Ndc(Matrix4x4 viewProjection, Vector3 point)
    {
        Vector4 clip = Vector4.Transform(new Vector4(point, 1f), viewProjection);
        return new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
    }

    private static Vector3 Corner(Vector3 min, Vector3 max, int corner) =>
        new Vector3((corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z);

    /// <summary>The sun's view as the crate computed it before cascades, step for step (the reference the single map must still equal).</summary>
    private static (Matrix4x4 ViewProjection, float Texel)? SingleMapBeforeCascades(Vector3 direction, Vector3 min, Vector3 max, int texels)
    {
        direction = Shadows.NormalizeOrZero(direction);
        if (direction == Vector3.Zero || !(min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z)) return null;
        Vector3 center = (min + max) * 0.5f;
        float diagonal = MathF.Max((max - min).Length(), 1e-3f);
        Matrix4x4 view = Matrix4x4.CreateLookTo(center - (direction * diagonal), direction, Shadows.UpFor(direction));
        Vector3 low = new Vector3(float.MaxValue);
        Vector3 high = new Vector3(float.MinValue);
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 at = Vector3.Transform(Corner(min, max, corner), view);
            low = Vector3.Min(low, at);
            high = Vector3.Max(high, at);
        }

        float near = -high.Z - (2f * diagonal);
        float far = -low.Z;
        float width = MathF.Max(high.X - low.X, 1e-3f);
        float height = MathF.Max(high.Y - low.Y, 1e-3f);
        Matrix4x4 projection = Matrix4x4.CreateOrthographicOffCenter(low.X, low.X + width, low.Y, low.Y + height, near, MathF.Max(far, near + 1e-3f));
        return (view * projection, MathF.Max(width, height) / texels);
    }

    private static List<Camera> Cameras() => new List<Camera>
    {
        new Camera(),
        new Camera { Position = new Vector3(120f, 30f, -40f), Target = new Vector3(100f, 0f, 10f), FarPlane = 5000f },
        new Camera { Position = new Vector3(-3f, 1.7f, 2f), Target = new Vector3(-3f, 1.6f, -8f), NearPlane = 0.05f, FieldOfView = 0.8f },
        new Camera { Position = new Vector3(0f, 50f, 0f), Target = Vector3.Zero, Up = Vector3.UnitZ },
        new Camera { Projection = ProjectionKind.Orthographic, OrthographicHeight = 30f, Position = new Vector3(10f, 10f, 10f) },
        // A degenerate camera (its position is its target: the identity view).
        new Camera { Position = Vector3.One, Target = Vector3.One },
    };

    /// <summary>The eight corners of the camera's view between two depths.</summary>
    private static List<Vector3> SliceCorners(Camera camera, float aspect, float start, float end)
    {
        Matrix4x4.Invert(camera.ViewMatrix, out Matrix4x4 inverse);
        Vector3 right = new Vector3(inverse.M11, inverse.M12, inverse.M13);
        Vector3 up = new Vector3(inverse.M21, inverse.M22, inverse.M23);
        Vector3 forward = -new Vector3(inverse.M31, inverse.M32, inverse.M33);
        List<Vector3> corners = new List<Vector3>();
        foreach (float depth in new[] { start, end })
        {
            float h = camera.Projection == ProjectionKind.Perspective ? depth * MathF.Tan(camera.FieldOfView * 0.5f) : camera.OrthographicHeight * 0.5f;
            float w = h * aspect;
            foreach ((float sx, float sy) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
            {
                corners.Add(camera.Position + (forward * depth) + (right * (w * sx)) + (up * (h * sy)));
            }
        }

        return corners;
    }

    [Fact]
    public void the_defaults()
    {
        //Arrange
        SunShadowSettings sun = new SunShadowSettings();
        SunShadowSettings covering = SunShadowSettings.Covering(Vector3.Zero, Vector3.One);

        //Act
        int coveringCascades = covering.Cascades;
        SunShadowSettings cascaded = covering.WithCascades(3, 250f);

        //Assert
        sun.Enabled.Should().BeFalse();
        Shadows.Texels(sun.MapSize).Should().Be(2048);
        (sun.Softness, sun.Strength).Should().Be((9, 1f));
        new SpotShadowSettings().MapSize.Should().Be(ShadowMapSize.Size1024);
        (new SpotShadowSettings().Softness, new SpotShadowSettings().Strength).Should().Be((9, 1f));
        Shadows.Texels(ShadowMapSize.Size4096).Should().Be(4096);
        ((int)ShadowMapSize.Size1024).Should().Be(1024);
        (covering.Enabled && covering.RegionMax == Vector3.One).Should().BeTrue();
        (sun.Cascades, sun.CascadeReach, sun.CascadeSplitWeight, sun.CascadeBlend).Should().Be((1, float.PositiveInfinity, 0.7f, 0.1f));
        coveringCascades.Should().Be(1);
        (cascaded.Cascades, cascaded.CascadeReach, cascaded.RegionMax, cascaded.Enabled).Should().Be((3, 250f, Vector3.One, true));
        new[] { 0, 1, 2, 4, 5, 99 }.Select(count => new SunShadowSettings { Cascades = count }.CascadeCount).Should().Equal(1, 1, 2, 4, 4, 4);
        new[] { 0, 1, 2, 4, 9, 12, 16, 25, 99 }.Select(Shadows.SampleGrid).Should().Equal(1, 1, 1, 2, 3, 3, 4, 5, 5);
        new SceneLighting().SunShadows.Enabled.Should().BeFalse();
        SceneLighting.MaxShadowedSpotlights.Should().Be(4);
    }

    [Fact]
    public void SunShadowView_holds_the_region_and_reaches_back_towards_the_sun()
    {
        //Arrange
        Vector3 min = new Vector3(-10f, 0f, -5f);
        Vector3 max = new Vector3(10f, 4f, 5f);

        //Act
        ShadowView view = Shadows.SunShadowView(Sun, min, max, 2048);

        //Assert
        view.Should().NotBeNull();
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 point = Corner(min, max, corner);
            Vector3 ndc = Ndc(view.ViewProjection, point);
            (MathF.Abs(ndc.X) <= 1.0001f && MathF.Abs(ndc.Y) <= 1.0001f && ndc.Z >= -1e-4f && ndc.Z <= 1.0001f).Should().BeTrue("corner " + corner + ": " + ndc);
            view.Volume.ContainsPoint(point).Should().BeTrue();
        }

        // Nearer the sun means a smaller depth; a point one diagonal up-light from the centre is still inside, one far beyond it is not.
        float diagonal = (max - min).Length();
        Vector3 towardsSun = -Vector3.Normalize(Sun);
        Vector3 center = (min + max) * 0.5f;
        Vector3 near = Ndc(view.ViewProjection, center + (towardsSun * diagonal));
        (near.Z >= 0f && near.Z < Ndc(view.ViewProjection, center).Z).Should().BeTrue();
        view.Volume.ContainsPoint(center + (towardsSun * diagonal * 1.5f)).Should().BeTrue();
        view.Volume.ContainsPoint(center + (towardsSun * diagonal * 10f)).Should().BeFalse();
        view.Volume.ContainsPoint(center - (towardsSun * diagonal * 2f)).Should().BeFalse();
        view.Volume.ContainsPoint(center + new Vector3(100f, 0f, 0f)).Should().BeFalse();
        (view.Texel > 15f / 2048f && view.Texel < (diagonal / 2048f) + 1e-6f).Should().BeTrue();
        Shadows.SunShadowView(-Vector3.UnitY, min, max, 1024).Should().NotBeNull();
        Shadows.SunShadowView(Vector3.Zero, min, max, 1024).Should().BeNull();
        Shadows.SunShadowView(Sun, max, min, 1024).Should().BeNull();
    }

    [Fact]
    public void SpotShadowView_sees_its_cone_out_to_its_range()
    {
        //Arrange
        SpotLight spot = new SpotLight(new Vector3(0f, 5f, 0f), -Vector3.UnitY, Color4.White, 10f, 8f, 0.3f, 0.5f) { CastsShadows = true };

        //Act
        ShadowView view = Shadows.SpotShadowView(spot, 1000f, 1024);

        //Assert - on the axis near the range: inside, depth near 1; beyond the range or behind: outside
        Vector3 ndc = Ndc(view.ViewProjection, new Vector3(0f, -2.9f, 0f));
        (MathF.Abs(ndc.X) < 1e-4f && MathF.Abs(ndc.Y) < 1e-4f && ndc.Z > 0.9f && ndc.Z <= 1f).Should().BeTrue();
        view.Volume.ContainsPoint(new Vector3(0f, -3.5f, 0f)).Should().BeFalse();
        view.Volume.ContainsPoint(new Vector3(0f, 6f, 0f)).Should().BeFalse();
        // At the edge of the outer cone (0.5 rad off the axis, 4 m down): inside; well outside the cone: outside.
        view.Volume.ContainsPoint(new Vector3(4f * MathF.Tan(0.5f), 1f, 0f)).Should().BeTrue();
        view.Volume.ContainsPoint(new Vector3(4f, 1f, 0f)).Should().BeFalse();
        float fov = (2f * 0.5f) + (2f * MathF.PI / 180f);
        MathF.Abs(view.Texel - (2f * MathF.Tan(fov * 0.5f) / 1024f)).Should().BeLessThan(1e-7f);
        // An infinite range reaches out to the fallback; a very wide cone is capped at 170 degrees; no direction: none.
        SpotLight endless = new SpotLight(spot.Position, spot.Direction, spot.Color, spot.Intensity, float.PositiveInfinity, 0.3f, 0.5f);
        Shadows.SpotShadowView(endless, 50f, 1024).Volume.ContainsPoint(new Vector3(0f, -40f, 0f)).Should().BeTrue();
        SpotLight wide = new SpotLight(spot.Position, spot.Direction, spot.Color, spot.Intensity, 8f, 0.3f, 1.55f);
        Shadows.SpotShadowView(wide, 50f, 1024).Volume.Planes.ToArray().All(p => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z) && float.IsFinite(p.W)).Should().BeTrue();
        Shadows.SpotShadowView(new SpotLight(spot.Position, Vector3.Zero, spot.Color, 1f, 8f, 0.3f, 0.5f), 50f, 1024).Should().BeNull();
    }

    [Fact]
    public void SelectShadowedSpots_picks_the_four_most_important_casting_spots()
    {
        //Arrange - list: point, casting spots at 1, 2, 4, 5, 6, a plain spot at 3; chosen most important first: 6, 0, 3, 5, 1, 4, 2
        LocalLight Spot(bool casts) => new SpotLight(Vector3.Zero, -Vector3.UnitY, Color4.White, 1f, 5f, 0.3f, 0.5f) { CastsShadows = casts };
        List<LocalLight> lights = new List<LocalLight> { new PointLight(Vector3.Zero, Color4.White, 1f, 5f), Spot(true), Spot(true), Spot(false), Spot(true), Spot(true), Spot(true) };
        int[] chosen = { 6, 0, 3, 5, 1, 4, 2 };
        int[] positions = new int[4];

        //Act
        int four = Shadows.SelectShadowedSpots(lights, chosen, positions);
        int[] firstFour = positions.ToArray();
        int fromTwo = Shadows.SelectShadowedSpots(lights, chosen.AsSpan(0, 2), positions);

        //Assert - positions in chosen of the first four casters: 6 (0), 5 (3), 1 (4), 4 (5); 2 is the fifth
        four.Should().Be(4);
        firstFour.Should().Equal(0, 3, 4, 5);
        fromTwo.Should().Be(1);
        positions[0].Should().Be(0);
    }

    [Fact]
    public void one_cascade_is_the_single_map_bit_for_bit_for_every_camera()
    {
        //Arrange
        (Vector3, Vector3)[] regions = { (new Vector3(-10f), new Vector3(10f)), (new Vector3(-1585f, -20f, -1585f), new Vector3(1585f, 300f, 1585f)), (new Vector3(3f, 0f, -2f), new Vector3(3.5f, 9f, 40f)) };
        foreach ((Vector3 min, Vector3 max) in regions)
        {
            foreach (ShadowMapSize size in new[] { ShadowMapSize.Size1024, ShadowMapSize.Size2048, ShadowMapSize.Size4096 })
            {
                // Whatever the other cascade settings say, one cascade ignores them.
                SunShadowSettings plain = SunShadowSettings.Covering(min, max);
                plain.MapSize = size;
                SunShadowSettings odd = SunShadowSettings.Covering(min, max);
                odd.MapSize = size;
                odd.CascadeReach = 40f;
                odd.CascadeSplitWeight = 0f;
                odd.CascadeBlend = 0.5f;
                odd.Cascades = 0;
                foreach (SunShadowSettings settings in new[] { plain, odd })
                {
                    foreach (Camera camera in Cameras())
                    {
                        foreach (Vector3 direction in new[] { Sun, -Vector3.UnitY, new Vector3(0.3f, -0.2f, 0.9f) })
                        {
                            //Act
                            SunCascades cascades = Shadows.SunCascadesFor(settings, direction, camera, 1.6f);
                            (Matrix4x4 ViewProjection, float Texel) before = SingleMapBeforeCascades(direction, min, max, (int)size).Value;
                            ShadowView single = Shadows.SunShadowView(direction, min, max, (int)size);

                            //Assert
                            cascades.Count.Should().Be(1);
                            ShadowView view = cascades.Views[0];
                            (view.ViewProjection == before.ViewProjection).Should().BeTrue("the matrix, bit for bit");
                            BitConverter.SingleToInt32Bits(view.Texel).Should().Be(BitConverter.SingleToInt32Bits(before.Texel));
                            view.Volume.Planes.ToArray().Should().Equal(single.Volume.Planes.ToArray());
                            (view.ViewProjection == single.ViewProjection).Should().BeTrue();
                            cascades.TexelScales.Should().Equal(1f, 1f, 1f, 1f);
                            cascades.Blend.Should().Be(0f);
                        }
                    }
                }
            }
        }

        Shadows.SunCascadesFor(SunShadowSettings.Covering(Vector3.One, Vector3.Zero), Sun, new Camera(), 1f).Should().BeNull("an empty region: none");
        Shadows.SunCascadesFor(SunShadowSettings.Covering(Vector3.Zero, Vector3.One).WithCascades(4, 10f), Vector3.Zero, new Camera(), 1f).Should().BeNull();
    }

    [Fact]
    public void CascadeSplits_mix_equal_steps_and_equal_ratios()
    {
        //Arrange
        const float near = 0.1f;
        const float reach = 1000f;

        //Act
        float[] uniform = Shadows.CascadeSplits(near, reach, 4, 0f);
        float[] logarithmic = Shadows.CascadeSplits(near, reach, 4, 1f);
        float[] practical = Shadows.CascadeSplits(near, reach, 4, 0.7f);

        //Assert
        for (int cut = 0; cut < 3; cut++)
        {
            float share = (cut + 1) / 4f;
            MathF.Abs(uniform[cut] - (near + ((reach - near) * share))).Should().BeLessThan(1e-3f);
            (MathF.Abs(logarithmic[cut] - (near * MathF.Pow(10000f, share))) / logarithmic[cut]).Should().BeLessThan(1e-5f);
            MathF.Abs(practical[cut] - ((0.7f * logarithmic[cut]) + (0.3f * uniform[cut]))).Should().BeLessThan(1e-2f);
        }

        MathF.Abs(logarithmic[0] - 1f).Should().BeLessThan(1e-4f);
        MathF.Abs(logarithmic[1] - 10f).Should().BeLessThan(1e-3f);
        MathF.Abs(logarithmic[2] - 100f).Should().BeLessThan(1e-2f);
        foreach (float[] splits in new[] { uniform, logarithmic, practical, Shadows.CascadeSplits(near, reach, 4, 0.3f) })
        {
            splits[3].Should().Be(reach, "the last ends at the reach");
            (splits[0] < splits[1] && splits[1] < splits[2] && splits[2] < splits[3]).Should().BeTrue();
            splits[0].Should().BeGreaterThan(near);
        }

        Shadows.CascadeSplits(1f, 300f, 2, 0.5f).Skip(1).Should().Equal(300f, 300f, 300f);
        MathF.Abs(Shadows.CascadeSplits(1f, 300f, 2, 0.5f)[0] - ((0.5f * MathF.Sqrt(300f)) + (0.5f * 150.5f))).Should().BeLessThan(1e-3f);
        Shadows.CascadeSplits(1f, 300f, 1, 0.5f).Should().Equal(300f, 300f, 300f, 300f);
    }

    [Fact]
    public void CascadeReach_is_the_region_in_steps_and_never_beyond_it_or_the_far_plane()
    {
        //Arrange
        SunShadowSettings Region(float reach = float.PositiveInfinity) => new SunShadowSettings { Enabled = true, RegionMin = new Vector3(-100f, 0f, -100f), RegionMax = new Vector3(100f, 20f, 100f), CascadeReach = reach };
        Vector3 inside = new Vector3(10f, 2f, -30f);
        float furthest = (new Vector3(-100f, 20f, 100f) - inside).Length();

        //Act
        float reach = Shadows.CascadeReach(Region(), inside, 0.1f, 5000f);

        //Assert
        (reach >= furthest && reach < furthest * MathF.Pow(2f, 0.25f) * 1.0001f).Should().BeTrue(reach + " for " + furthest);
        MathF.Abs((MathF.Log2(reach) * 4f) - MathF.Round(MathF.Log2(reach) * 4f)).Should().BeLessThan(1e-3f);
        Shadows.CascadeReach(Region(), inside + new Vector3(0.3f, 0f, -0.2f), 0.1f, 5000f).Should().Be(reach, "a small move keeps it");
        Shadows.CascadeReach(Region(), inside, 0.1f, 100f).Should().Be(100f);
        Shadows.CascadeReach(Region(60f), inside, 0.1f, 5000f).Should().Be(60f);
        Shadows.CascadeReach(Region(1e6f), inside, 0.1f, 5000f).Should().Be(reach);
        foreach (float unset in new[] { 0f, -5f, float.NaN, float.PositiveInfinity })
        {
            Shadows.CascadeReach(Region(unset), inside, 0.1f, 5000f).Should().Be(reach, unset + " counts as no limit");
        }

        Shadows.CascadeReach(Region(0.01f), inside, 0.1f, 5000f).Should().Be(0.2f, "never at or inside the near plane");
    }

    [Fact]
    public void SliceSphere_holds_the_slice_and_does_not_turn_with_the_camera()
    {
        foreach ((float fov, float aspect) in new[] { (MathF.PI / 3f, 16f / 9f), (0.6f, 1f), (1.4f, 0.5f) })
        {
            //Arrange
            Camera camera = new Camera { FieldOfView = fov, Position = new Vector3(5f, 2f, 1f), Target = new Vector3(-20f, -3f, 7f) };
            (float, float) lateral = Shadows.LateralExtent(camera, aspect);
            foreach ((float start, float end) in new[] { (0.1f, 8f), (8f, 40f), (40f, 900f), (0.1f, 900f) })
            {
                //Act
                (float depth, float radius) = Shadows.SliceSphere(start, end, lateral);
                Vector3 center = camera.Position + (camera.Forward * depth);
                List<Vector3> corners = SliceCorners(camera, aspect, start, end);

                //Assert - it holds every corner, and is the smallest such sphere (a corner is on it)
                corners.All(corner => Vector3.Distance(corner, center) <= radius * 1.0001f).Should().BeTrue("fov " + fov + ": " + start + ".." + end);
                corners.Any(corner => Vector3.Distance(corner, center) >= radius * 0.999f).Should().BeTrue();
            }
        }

        // Orthographic: the box's half-diagonal.
        Camera ortho = new Camera { Projection = ProjectionKind.Orthographic, OrthographicHeight = 10f };
        (float orthoDepth, float orthoRadius) = Shadows.SliceSphere(0f, 10f, Shadows.LateralExtent(ortho, 2f));
        MathF.Abs(orthoDepth - 5f).Should().BeLessThan(1e-5f);
        MathF.Abs(orthoRadius - MathF.Sqrt((5f * 5f) + (10f * 10f) + (5f * 5f))).Should().BeLessThan(1e-4f);
    }

    [Fact]
    public void each_cascade_holds_its_slice_inside_the_region_and_its_casters_up_light()
    {
        //Arrange
        Vector3 min = new Vector3(-1585f, -20f, -1585f);
        Vector3 max = new Vector3(1585f, 300f, 1585f);
        SunShadowSettings settings = SunShadowSettings.Covering(min, max).WithCascades(4, 400f);
        const float aspect = 16f / 9f;
        Vector3 towardsSun = -Vector3.Normalize(Sun);
        ShadowView single = Shadows.SunShadowView(Sun, min, max, 2048);
        Camera[] cameras =
        {
            new Camera { Position = new Vector3(30f, 2f, 40f), Target = new Vector3(60f, 0f, -10f), FarPlane = 5000f },
            new Camera { Position = new Vector3(-700f, 120f, 900f), Target = new Vector3(-650f, 0f, 800f), FarPlane = 5000f, FieldOfView = 0.7f },
        };
        foreach (Camera camera in cameras)
        {
            //Act
            SunCascades cascades = Shadows.SunCascadesFor(settings, Sun, camera, aspect);

            //Assert
            cascades.Count.Should().Be(4);
            cascades.Splits[3].Should().Be(400f);
            (cascades.Forward - camera.Forward).Length().Should().BeLessThan(1e-5f);
            float previous = 0f;
            for (int index = 0; index < 4; index++)
            {
                ShadowView view = cascades.Views[index];
                // The last cascade covers the whole view from the camera to the reach.
                float start = index == 0 || index == 3 ? camera.NearPlane : cascades.Splits[index - 1];
                foreach (Vector3 corner in SliceCorners(camera, aspect, start, cascades.Splits[index]))
                {
                    Vector3 at = Ndc(view.ViewProjection, corner);
                    float limit = 1f - (2f * (Shadows.CascadeMarginTexels - 1f) / 2048f);
                    (MathF.Abs(at.X) <= limit && MathF.Abs(at.Y) <= limit && at.Z > 0f && at.Z < 1f).Should().BeTrue("cascade " + index + ": " + at);
                    view.Volume.ContainsPoint(corner).Should().BeTrue();
                    view.Volume.ContainsPoint(corner + (towardsSun * 250f)).Should().BeTrue("cascade " + index + ": a caster up-light");
                }

                view.Texel.Should().BeGreaterThan(previous, "nearer is finer");
                previous = view.Texel;
                MathF.Abs(cascades.TexelScales[index] - (view.Texel / single.Texel)).Should().BeLessThan(1e-6f);
                cascades.TexelScales[index].Should().BeLessThan(1f);
            }

            cascades.Views[0].Texel.Should().BeLessThan(single.Texel / 20f, "the first cascade is far finer than the single map over the whole region");
        }
    }

    [Fact]
    public void a_cascade_never_leaves_the_region_and_one_wider_than_the_region_is_the_single_map()
    {
        //Arrange - a small region far from a camera with a long reach: every cascade's sphere is wider than the region
        Vector3 min = new Vector3(-5f, 0f, -5f);
        Vector3 max = new Vector3(5f, 3f, 5f);
        Camera camera = new Camera { Position = new Vector3(0f, 20f, 60f) };

        //Act
        SunCascades cascades = Shadows.SunCascadesFor(SunShadowSettings.Covering(min, max).WithCascades(3, float.PositiveInfinity), Sun, camera, 1.5f);
        ShadowView single = Shadows.SunShadowView(Sun, min, max, 2048);

        //Assert - every cascade is the single map's view, bit for bit
        cascades.Count.Should().Be(3);
        for (int index = 0; index < 3; index++) (cascades.Views[index].ViewProjection == single.ViewProjection).Should().BeTrue();
        cascades.TexelScales.Take(3).Should().Equal(1f, 1f, 1f);

        // A camera at the region's edge looking out: the window stays inside the region's footprint.
        Vector3 bigMin = new Vector3(-500f, 0f, -500f);
        Vector3 bigMax = new Vector3(500f, 50f, 500f);
        Camera edge = new Camera { Position = new Vector3(495f, 2f, 0f), Target = new Vector3(600f, 2f, 0f), FarPlane = 4000f };
        SunCascades outward = Shadows.SunCascadesFor(SunShadowSettings.Covering(bigMin, bigMax).WithCascades(4, 300f), Sun, edge, 1.5f);
        ShadowView bigSingle = Shadows.SunShadowView(Sun, bigMin, bigMax, 2048);
        for (int index = 0; index < outward.Count; index++)
        {
            ShadowView view = outward.Views[index];
            Matrix4x4.Invert(view.ViewProjection, out Matrix4x4 inverse);
            foreach ((float x, float y) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
            {
                Vector4 world = Vector4.Transform(new Vector4(x, y, 0.5f, 1f), inverse);
                Vector3 at = Ndc(bigSingle.ViewProjection, new Vector3(world.X, world.Y, world.Z) / world.W);
                (MathF.Abs(at.X) <= 1f + (2f / 2048f) && MathF.Abs(at.Y) <= 1f + (2f / 2048f)).Should().BeTrue(at.ToString());
            }

            view.Volume.ContainsPoint(new Vector3(497f, 1f, 0.5f)).Should().BeTrue();
        }
    }

    [Fact]
    public void the_cascades_move_in_whole_texels_and_keep_their_size_as_the_camera_turns()
    {
        //Arrange
        SunShadowSettings settings = SunShadowSettings.Covering(new Vector3(-1585f, -20f, -1585f), new Vector3(1585f, 300f, 1585f)).WithCascades(4, 500f);
        Camera Make(Vector3 position, Vector3 target) => new Camera { Position = position, Target = target, FarPlane = 5000f };
        Camera baseCamera = Make(new Vector3(12f, 3f, 25f), new Vector3(40f, 0f, -30f));
        SunCascades before = Shadows.SunCascadesFor(settings, Sun, baseCamera, 1.5f);
        Vector3[] fixedPoints = { new Vector3(20f, 0f, 0f), new Vector3(-7f, 5f, 31f) };

        foreach (Vector3 step in new[] { new Vector3(0.013f, 0f, 0f), new Vector3(0.21f, 0.05f, -0.37f), new Vector3(1.7f, 0f, 2.3f) })
        {
            //Act
            SunCascades after = Shadows.SunCascadesFor(settings, Sun, Make(baseCamera.Position + step, baseCamera.Target + step), 1.5f);

            //Assert - the same sizes; a fixed point moves by whole texels (or not at all); depth does not depend on the camera
            after.Splits.Should().Equal(before.Splits);
            for (int index = 0; index < 4; index++)
            {
                ShadowView a = before.Views[index];
                ShadowView b = after.Views[index];
                b.Texel.Should().Be(a.Texel, "the same size");
                foreach (Vector3 point in fixedPoints)
                {
                    Vector3 shift = (Ndc(b.ViewProjection, point) - Ndc(a.ViewProjection, point)) * (2048f / 2f);
                    (MathF.Abs(shift.X - MathF.Round(shift.X)) < 0.02f && MathF.Abs(shift.Y - MathF.Round(shift.Y)) < 0.02f).Should().BeTrue("a shift of " + shift + " texels for a step of " + step);
                    MathF.Abs(Ndc(b.ViewProjection, point).Z - Ndc(a.ViewProjection, point).Z).Should().BeLessThan(1e-6f);
                }
            }
        }

        // Turning the camera in place: every cascade keeps its texel (its size).
        foreach (Vector3 target in new[] { new Vector3(-40f, 10f, 0f), new Vector3(12f, -50f, 26f), new Vector3(80f, 3f, 25f) })
        {
            SunCascades turned = Shadows.SunCascadesFor(settings, Sun, Make(baseCamera.Position, target), 1.5f);
            for (int index = 0; index < 4; index++) turned.Views[index].Texel.Should().Be(before.Views[index].Texel);
        }
    }

    [Fact]
    public void CascadePick_and_its_blend_band_twin_the_shader()
    {
        //Arrange
        float[] splits = { 10f, 30f, 80f, 200f };

        //Act / Assert - before the band: that cascade alone; in it: rising to the next; at the end: the next cascade
        Shadows.CascadePick(0.5f, splits, 4, 0.1f).Should().Be((0, 0f));
        Shadows.CascadePick(8.99f, splits, 4, 0.1f).Should().Be((0, 0f));
        (int Index, float Weight) pick = Shadows.CascadePick(9.5f, splits, 4, 0.1f).Value;
        (pick.Index == 0 && MathF.Abs(pick.Weight - 0.5f) < 1e-5f).Should().BeTrue();
        Shadows.CascadePick(10f, splits, 4, 0.1f).Should().Be((1, 0f));
        pick = Shadows.CascadePick(29f, splits, 4, 0.1f).Value;
        (pick.Index == 1 && MathF.Abs(pick.Weight - 0.5f) < 1e-5f).Should().BeTrue();
        Shadows.CascadePick(27.9f, splits, 4, 0.1f).Should().Be((1, 0f));
        pick = Shadows.CascadePick(195f, splits, 4, 0.1f).Value;
        (pick.Index == 3 && MathF.Abs(pick.Weight - ((195f - 188f) / 12f)) < 1e-5f).Should().BeTrue();
        Shadows.CascadePick(200f, splits, 4, 0.1f).Should().BeNull();
        Shadows.CascadePick(50f, splits, 2, 0.1f).Should().BeNull();
        Shadows.CascadePick(29.9f, splits, 4, 0f).Should().Be((1, 0f));
        Shadows.CascadePick(-0.2f, splits, 4, 0.1f).Should().Be((0, 0f), "behind the camera (a normal offset): the first");
        Shadows.BlendCascades(0.2f, 0.6f, 0f).Should().Be(0.2f);
        MathF.Abs(Shadows.BlendCascades(0.2f, 0.6f, 0.5f) - 0.4f).Should().BeLessThan(1e-6f);
        Shadows.BlendCascades(0.2f, 0.6f, 1f).Should().Be(0.6f);
        MathF.Abs(Shadows.BlendCascades(0f, null, 0.25f) - 0.25f).Should().BeLessThan(1e-6f);
        foreach (string line in new[] { "let band = frame.sun_view.w * (end - start);", "let weight = select(0.0, clamp((depth - (end - band)) / max(band, 1e-6), 0.0, 1.0), band > 0.0);", "if (depth < end) {", "return vec2<f32>(-1.0, 0.0);", "return mix(near, next, pick.y);", "var next = 1.0;" })
        {
            PbrBodyShader.Body.Should().Contain(line, "pbr_body.wgsl: " + line);
        }
    }
}
