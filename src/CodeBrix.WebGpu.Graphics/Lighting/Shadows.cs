using System;
using System.Collections.Generic;
using System.Numerics;

namespace CodeBrix.WebGpu.Graphics.Lighting;

/// <summary>
/// One shadow pass worked out on the CPU: the light's view-projection, the volume the pass culls against, and how wide a
/// texel of the map is (world units; for a spotlight per unit of distance from the light). Reused in place by the
/// renderer (<see cref="Set" />), so a frame with shadows makes no new ones once warm.
/// </summary>
internal sealed class ShadowView
{
    /// <summary>World to the map's clip space.</summary>
    public Matrix4x4 ViewProjection;

    /// <summary>A texel's width (world units, or per unit of distance for a spotlight).</summary>
    public float Texel;

    /// <summary>The volume the pass culls against (<see cref="CullVolume.FromViewProjection" /> of <see cref="ViewProjection" />).</summary>
    public CullVolume Volume { get; } = CullVolume.FromViewProjection(Matrix4x4.Identity);

    /// <summary>Makes this the view of a matrix and a texel.</summary>
    /// <param name="viewProjection">The view-projection.</param>
    /// <param name="texel">The texel.</param>
    public void Set(in Matrix4x4 viewProjection, float texel)
    {
        ViewProjection = viewProjection;
        Texel = texel;
        Volume.SetViewProjection(viewProjection);
    }

    /// <summary>Copies another view.</summary>
    /// <param name="other">The view.</param>
    public void CopyFrom(ShadowView other) => Set(other.ViewProjection, other.Texel);
}

/// <summary>
/// The sun's shadow passes of a Begin/End pair: one view per cascade, the nearest first, and what the shader needs to
/// choose between them. With one cascade the view is <see cref="Shadows.SunShadowView(Vector3, Vector3, Vector3, int, ShadowView)" />'s
/// over the region, exactly. Reused in place by the renderer.
/// </summary>
internal sealed class SunCascades
{
    /// <summary>One view per cascade (the first <see cref="Count" />), the nearest first.</summary>
    public ShadowView[] Views { get; } = { new ShadowView(), new ShadowView(), new ShadowView(), new ShadowView() };

    /// <summary>The cascades: 1 to 4.</summary>
    public int Count;

    /// <summary>
    /// The far end of each cascade: depth along <see cref="Forward" /> from the camera (the last one's is the reach;
    /// entries past the last repeat it). Infinite for one cascade.
    /// </summary>
    public readonly float[] Splits = new float[4];

    /// <summary>Each cascade's texel over the region's single map's texel (at most 1).</summary>
    public readonly float[] TexelScales = new float[4];

    /// <summary>The camera's view direction, the axis the depth is measured along.</summary>
    public Vector3 Forward;

    /// <summary>The share of a slice's depth its blend band takes (0 to 0.5).</summary>
    public float Blend;
}

/// <summary>
/// The CPU half of the model renderer's shadow passes (the WebPlatform graphics crate's lighting/shadows.rs): the light
/// view-projections (the sun's cascades among them), the volumes each pass culls against, which spotlights get shadows,
/// and the twin of the shader's cascade choice. Matrices are System.Numerics' row-vector form of the crate's glam
/// column-vector ones (<c>view * projection</c> for glam's <c>projection * view</c>). Host-tested.
/// </summary>
internal static class Shadows
{
    /// <summary>The texels a cascade's map keeps free at each side around its slice: the snapping (1), the widest filter grid (2) and the normal offset (1.5), rounded up.</summary>
    public const float CascadeMarginTexels = 5f;

    /// <summary>The steps of the default reach per doubling of the distance to the region's furthest corner.</summary>
    public const float ReachStepsPerDoubling = 4f;

    /// <summary>The widest a spotlight's shadow camera looks: 170 degrees (a perspective view cannot see a half space).</summary>
    public const float MaxSpotShadowFieldOfView = 170f * MathF.PI / 180f;

    /// <summary>The texel count of a map size (an undefined value counts as 2048, the default).</summary>
    /// <param name="size">The size.</param>
    /// <returns>1024, 2048 or 4096.</returns>
    public static int Texels(ShadowMapSize size) => size switch
    {
        ShadowMapSize.Size1024 => 1024,
        ShadowMapSize.Size4096 => 4096,
        _ => 2048,
    };

    /// <summary>The side of the square grid of samples for a softness: 1 to 5.</summary>
    /// <param name="softness">The softness (samples per pixel).</param>
    /// <returns>The grid's side.</returns>
    public static int SampleGrid(int softness) => Math.Clamp((int)MathF.Round(MathF.Sqrt(Math.Max(softness, 1)), MidpointRounding.AwayFromZero), 1, 5);

    /// <summary>A view direction's up vector: +Y, or +Z when the direction is (nearly) vertical.</summary>
    /// <param name="direction">The direction.</param>
    /// <returns>The up vector.</returns>
    public static Vector3 UpFor(Vector3 direction) => Vector3.Cross(direction, Vector3.UnitY).LengthSquared() < 1e-6f ? Vector3.UnitZ : Vector3.UnitY;

    /// <summary>A vector made unit length, or zero when it has no finite non-zero length (glam's normalize_or_zero).</summary>
    /// <param name="value">The vector.</param>
    /// <returns>The unit vector or zero.</returns>
    public static Vector3 NormalizeOrZero(Vector3 value)
    {
        float reciprocal = 1f / value.Length();
        return float.IsFinite(reciprocal) && reciprocal > 0f ? value * reciprocal : Vector3.Zero;
    }

    /// <summary>Corner <paramref name="corner" /> (0..8: bit 0 x, bit 1 y, bit 2 z) of the box.</summary>
    /// <param name="min">The box's minimum.</param>
    /// <param name="max">The box's maximum.</param>
    /// <param name="corner">The corner.</param>
    /// <returns>The corner.</returns>
    public static Vector3 BoxCorner(Vector3 min, Vector3 max, int corner) =>
        new Vector3((corner & 1) == 0 ? min.X : max.X, (corner & 2) == 0 ? min.Y : max.Y, (corner & 4) == 0 ? min.Z : max.Z);

    /// <summary>
    /// The sun's shadow pass for a light travelling along <paramref name="direction" /> over the region
    /// <paramref name="min" />..<paramref name="max" /> with a map of <paramref name="texels" /> texels: an orthographic view
    /// along the light, fitted to the region's eight corners across, and in depth from the region's far side back towards
    /// the sun by twice the region's diagonal. False for no direction or an empty or non-finite region.
    /// </summary>
    /// <param name="direction">The direction the light travels.</param>
    /// <param name="min">The region's minimum.</param>
    /// <param name="max">The region's maximum.</param>
    /// <param name="texels">The map size.</param>
    /// <param name="into">Receives the view.</param>
    /// <returns>True when there is a view.</returns>
    public static bool SunShadowView(Vector3 direction, Vector3 min, Vector3 max, int texels, ShadowView into)
    {
        if (!SunLightSpace.TryCreate(direction, min, max, out SunLightSpace light)) return false;
        (float near, float far) = light.DepthRange;
        float width = MathF.Max(light.High.X - light.Low.X, 1e-3f);
        float height = MathF.Max(light.High.Y - light.Low.Y, 1e-3f);
        Matrix4x4 projection = Matrix4x4.CreateOrthographicOffCenter(light.Low.X, light.Low.X + width, light.Low.Y, light.Low.Y + height, near, MathF.Max(far, near + 1e-3f));
        into.Set(light.View * projection, MathF.Max(width, height) / texels);
        return true;
    }

    /// <summary>The sun's shadow view (see <see cref="SunShadowView(Vector3, Vector3, Vector3, int, ShadowView)" />), or null.</summary>
    /// <param name="direction">The direction the light travels.</param>
    /// <param name="min">The region's minimum.</param>
    /// <param name="max">The region's maximum.</param>
    /// <param name="texels">The map size.</param>
    /// <returns>The view, or null.</returns>
    public static ShadowView SunShadowView(Vector3 direction, Vector3 min, Vector3 max, int texels)
    {
        ShadowView view = new ShadowView();
        return SunShadowView(direction, min, max, texels, view) ? view : null;
    }

    /// <summary>
    /// The sun's cascades for <paramref name="settings" /> and a light travelling along <paramref name="direction" />, seen
    /// by <paramref name="camera" /> on a target of <paramref name="aspectRatio" />: one cascade is the region's single
    /// view; more cut the view in depth (<see cref="CascadeSplits(float, float, int, float, float[])" /> out to <see cref="CascadeReach" />) and fit an
    /// orthographic view along the light to each slice (<see cref="FitCascade" />) - the LAST one to the whole view from the
    /// camera out to the reach, so that it alone covers everything any cascade covers. False for no direction or an empty
    /// or non-finite region.
    /// </summary>
    /// <param name="settings">The settings.</param>
    /// <param name="direction">The direction the light travels.</param>
    /// <param name="camera">The camera.</param>
    /// <param name="aspectRatio">The target's aspect ratio.</param>
    /// <param name="into">Receives the cascades.</param>
    /// <returns>True when there are cascades.</returns>
    public static bool ComputeSunCascades(SunShadowSettings settings, Vector3 direction, Camera camera, float aspectRatio, SunCascades into)
    {
        int texels = Texels(settings.MapSize);
        ShadowView region = into.Views[0];
        if (!SunShadowView(direction, settings.RegionMin, settings.RegionMax, texels, region)) return false;
        float regionTexel = region.Texel;

        // The view's own axis (the identity view of a degenerate camera looks down -Z).
        Matrix4x4.Invert(camera.ViewMatrix, out Matrix4x4 inverse);
        into.Forward = NormalizeOrZero(-new Vector3(inverse.M31, inverse.M32, inverse.M33));
        int count = settings.CascadeCount;
        if (count == 1)
        {
            into.Count = 1;
            Array.Fill(into.Splits, float.PositiveInfinity);
            Array.Fill(into.TexelScales, 1f);
            into.Blend = 0f;
            return true;
        }

        SunLightSpace.TryCreate(direction, settings.RegionMin, settings.RegionMax, out SunLightSpace light);
        float near = float.IsFinite(camera.NearPlane) ? MathF.Max(camera.NearPlane, 1e-3f) : 1e-3f;
        float reach = CascadeReach(settings, camera.Position, near, camera.FarPlane);
        float weight = float.IsNaN(settings.CascadeSplitWeight) ? 0.7f : Math.Clamp(settings.CascadeSplitWeight, 0f, 1f);
        CascadeSplits(near, reach, count, weight, into.Splits);
        (float, float) lateral = LateralExtent(camera, aspectRatio);
        Array.Fill(into.TexelScales, 1f);
        for (int cascade = 0; cascade < count; cascade++)
        {
            // The last cascade starts at the camera (it covers the whole view out to the reach).
            float start = cascade == 0 || cascade == count - 1 ? near : into.Splits[cascade - 1];
            ShadowView view = into.Views[cascade];
            FitCascade(light, camera.Position, into.Forward, SliceSphere(start, into.Splits[cascade], lateral), texels, view);
            into.TexelScales[cascade] = MathF.Min(view.Texel / regionTexel, 1f);
        }

        into.Count = count;
        into.Blend = float.IsNaN(settings.CascadeBlend) ? 0f : Math.Clamp(settings.CascadeBlend, 0f, 0.5f);
        return true;
    }

    /// <summary>The sun's cascades (see <see cref="ComputeSunCascades" />), or null.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="direction">The direction the light travels.</param>
    /// <param name="camera">The camera.</param>
    /// <param name="aspectRatio">The target's aspect ratio.</param>
    /// <returns>The cascades, or null.</returns>
    public static SunCascades SunCascadesFor(SunShadowSettings settings, Vector3 direction, Camera camera, float aspectRatio)
    {
        SunCascades cascades = new SunCascades();
        return ComputeSunCascades(settings, direction, camera, aspectRatio, cascades) ? cascades : null;
    }

    /// <summary>
    /// How far the cascades reach: the setting (a positive number; otherwise no limit of its own), at most the camera's far
    /// plane and the region - the distance from <paramref name="cameraPosition" /> to the region's furthest corner rounded
    /// UP to the next of <see cref="ReachStepsPerDoubling" /> steps per doubling - and at least twice the near plane.
    /// </summary>
    /// <param name="settings">The settings.</param>
    /// <param name="cameraPosition">The camera position.</param>
    /// <param name="near">The near plane.</param>
    /// <param name="far">The far plane.</param>
    /// <returns>The reach.</returns>
    public static float CascadeReach(SunShadowSettings settings, Vector3 cameraPosition, float near, float far)
    {
        float furthest = 0f;
        for (int corner = 0; corner < 8; corner++) furthest = MathF.Max(furthest, Vector3.Distance(BoxCorner(settings.RegionMin, settings.RegionMax, corner), cameraPosition));
        float region = furthest > 0f && float.IsFinite(furthest) ? MathF.Pow(2f, MathF.Ceiling(MathF.Log2(furthest) * ReachStepsPerDoubling) / ReachStepsPerDoubling) : float.PositiveInfinity;
        float limit = settings.CascadeReach > 0f ? settings.CascadeReach : float.PositiveInfinity;
        float farLimit = float.IsFinite(far) && far > 0f ? far : float.PositiveInfinity;
        float reach = MathF.Min(MathF.Min(limit, farLimit), region);
        return float.IsFinite(reach) ? MathF.Max(reach, near * 2f) : near * 2f;
    }

    /// <summary>
    /// The far end of each of <paramref name="count" /> cascades between <paramref name="near" /> and
    /// <paramref name="reach" /> (the practical split scheme): cut i of count is weight x near (reach / near)^(i / count)
    /// plus (1 - weight) x (near + (reach - near) i / count); the last is the reach, the entries past it repeat it.
    /// </summary>
    /// <param name="near">The near plane.</param>
    /// <param name="reach">The reach.</param>
    /// <param name="count">The cascades.</param>
    /// <param name="weight">The split weight.</param>
    /// <param name="splits">Receives the four entries.</param>
    public static void CascadeSplits(float near, float reach, int count, float weight, float[] splits)
    {
        count = Math.Clamp(count, 1, 4);
        Array.Fill(splits, reach, 0, 4);
        for (int cut = 0; cut < count - 1; cut++)
        {
            float share = (cut + 1) / (float)count;
            float logarithmic = near * MathF.Pow(reach / near, share);
            float uniform = near + ((reach - near) * share);
            splits[cut] = (weight * logarithmic) + ((1f - weight) * uniform);
        }
    }

    /// <summary>The cascade splits as a new array (see <see cref="CascadeSplits(float, float, int, float, float[])" />).</summary>
    /// <param name="near">The near plane.</param>
    /// <param name="reach">The reach.</param>
    /// <param name="count">The cascades.</param>
    /// <param name="weight">The split weight.</param>
    /// <returns>The four entries.</returns>
    public static float[] CascadeSplits(float near, float reach, int count, float weight)
    {
        float[] splits = new float[4];
        CascadeSplits(near, reach, count, weight, splits);
        return splits;
    }

    /// <summary>
    /// How wide the camera's view is around its axis at a depth d: the distance from the axis to a corner of the view is
    /// <c>A + B * d</c> (perspective: 0 + d x the tangent of the corner's angle; orthographic: the half-diagonal of the
    /// visible rectangle + 0).
    /// </summary>
    /// <param name="camera">The camera.</param>
    /// <param name="aspectRatio">The aspect ratio.</param>
    /// <returns>(A, B).</returns>
    public static (float A, float B) LateralExtent(Camera camera, float aspectRatio)
    {
        float aspect = aspectRatio > 0f ? aspectRatio : 1f;
        if (camera.Projection == ProjectionKind.Orthographic)
        {
            float halfHeight = camera.OrthographicHeight * 0.5f;
            return (MathF.Abs(halfHeight) * MathF.Sqrt(1f + (aspect * aspect)), 0f);
        }

        float vertical = MathF.Tan(camera.FieldOfView * 0.5f);
        return (0f, MathF.Sqrt(vertical * vertical * (1f + (aspect * aspect))));
    }

    /// <summary>
    /// The smallest sphere around the slice of the view from depth <paramref name="start" /> to <paramref name="end" />
    /// whose centre is on the view's axis: (the centre's depth, the radius). It depends only on the depths, the field of
    /// view and the aspect ratio, never on where the camera is or how it is turned (so a cascade keeps its size).
    /// </summary>
    /// <param name="start">The slice's near depth.</param>
    /// <param name="end">The slice's far depth.</param>
    /// <param name="lateral">The view's lateral extent.</param>
    /// <returns>(depth, radius).</returns>
    public static (float Depth, float Radius) SliceSphere(float start, float end, (float A, float B) lateral)
    {
        float nearSide = lateral.A + (lateral.B * start);
        float farSide = lateral.A + (lateral.B * end);
        float length = MathF.Max(end - start, 1e-6f);
        float center = (((end * end) + (farSide * farSide)) - ((start * start) + (nearSide * nearSide))) / (2f * length);
        center = Math.Clamp(center, start, end);
        float radius = MathF.Max(MathF.Sqrt(((end - center) * (end - center)) + (farSide * farSide)), MathF.Sqrt(((center - start) * (center - start)) + (nearSide * nearSide)));
        return (center, radius);
    }

    /// <summary>
    /// Along one light-space axis: (where the window starts, how wide it is) for a window of <paramref name="window" />
    /// around <paramref name="center" /> and the region's footprint <paramref name="low" />..<paramref name="high" />: the
    /// footprint itself when the window would be as wide; else the window moved inside the footprint and its start snapped
    /// down to a whole number of its texels.
    /// </summary>
    /// <param name="center">The window's centre.</param>
    /// <param name="window">The window's width.</param>
    /// <param name="low">The footprint's start.</param>
    /// <param name="high">The footprint's end.</param>
    /// <param name="texels">The map size.</param>
    /// <returns>(start, width).</returns>
    public static (float Start, float Width) FitAxis(float center, float window, float low, float high, float texels)
    {
        if (window >= high - low) return (low, MathF.Max(high - low, 1e-3f));
        float texel = window / texels;
        float start = Math.Clamp(center - (window * 0.5f), low, high - window);
        return (MathF.Floor(start / texel) * texel, window);
    }

    /// <summary>
    /// The shader's choice of a cascade for a point at <paramref name="depth" /> along the camera's view (the twin of
    /// <c>cascade_pick</c> in pbr_body.wgsl): the first of the <paramref name="count" /> cascades whose far end is beyond
    /// the depth, and how much the next one weighs there - 0 before the cascade's blend band, rising to 1 at its far end.
    /// Null beyond the reach.
    /// </summary>
    /// <param name="depth">The depth.</param>
    /// <param name="splits">The far ends.</param>
    /// <param name="count">The cascades.</param>
    /// <param name="blend">The blend share.</param>
    /// <returns>(cascade, weight of the next), or null.</returns>
    public static (int Index, float Weight)? CascadePick(float depth, ReadOnlySpan<float> splits, int count, float blend)
    {
        float start = 0f;
        int limit = Math.Min(Math.Min(count, 4), splits.Length);
        for (int index = 0; index < limit; index++)
        {
            float end = splits[index];
            if (depth < end)
            {
                float band = blend * (end - start);
                float weight = band > 0f ? Math.Clamp((depth - (end - band)) / MathF.Max(band, 1e-6f), 0f, 1f) : 0f;
                return (index, weight);
            }

            start = end;
        }

        return null;
    }

    /// <summary>The light a receiver gets from the cascades (the twin of the end of <c>sun_visibility</c>): the chosen cascade's light mixed by <paramref name="weight" /> into the next one's (or 1 past the last), as WGSL's <c>mix</c>.</summary>
    /// <param name="near">The chosen cascade's light.</param>
    /// <param name="next">The next one's, or null past the last.</param>
    /// <param name="weight">The next one's weight.</param>
    /// <returns>The light.</returns>
    public static float BlendCascades(float near, float? next, float weight) => (near * (1f - weight)) + ((next ?? 1f) * weight);

    /// <summary>
    /// A spotlight's shadow pass with a map of <paramref name="texels" /> texels: a perspective view from the light along
    /// its axis, wide enough for the outer cone (plus one degree each side, at most 170 degrees), out to its range
    /// (<paramref name="farFallback" /> - the camera's far plane - for an infinite range). The texel is the width of a texel
    /// at 1 unit from the light. False for a light without a direction.
    /// </summary>
    /// <param name="spot">The spotlight.</param>
    /// <param name="farFallback">The far plane for an infinite range.</param>
    /// <param name="texels">The map size.</param>
    /// <param name="into">Receives the view.</param>
    /// <returns>True when there is a view.</returns>
    public static bool SpotShadowView(SpotLight spot, float farFallback, int texels, ShadowView into)
    {
        Vector3 direction = NormalizeOrZero(spot.Direction);
        Vector3 position = spot.Position;
        if (direction == Vector3.Zero || !float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z)) return false;
        float fieldOfView = MathF.Min((2f * spot.ClampedOuterAngle) + (2f * MathF.PI / 180f), MaxSpotShadowFieldOfView);
        float range = spot.Range;
        float far = float.IsFinite(range) && range > 0f ? range : MathF.Max(farFallback, 1f);
        float near = MathF.Min(MathF.Max(far * 0.002f, 0.02f), far * 0.5f);
        Matrix4x4 view = Matrix4x4.CreateLookTo(position, direction, UpFor(direction));
        Matrix4x4 projection = Matrix4x4.CreatePerspectiveFieldOfView(fieldOfView, 1f, near, far);
        into.Set(view * projection, 2f * MathF.Tan(fieldOfView * 0.5f) / texels);
        return true;
    }

    /// <summary>A spotlight's shadow view (see <see cref="SpotShadowView(SpotLight, float, int, ShadowView)" />), or null.</summary>
    /// <param name="spot">The spotlight.</param>
    /// <param name="farFallback">The far plane for an infinite range.</param>
    /// <param name="texels">The map size.</param>
    /// <returns>The view, or null.</returns>
    public static ShadowView SpotShadowView(SpotLight spot, float farFallback, int texels)
    {
        ShadowView view = new ShadowView();
        return SpotShadowView(spot, farFallback, texels, view) ? view : null;
    }

    /// <summary>
    /// Which of the chosen local lights (<paramref name="chosen" />, indices into <paramref name="lights" />, most important
    /// first) cast shadows: the first <paramref name="positions" />.Length spotlights with
    /// <see cref="SpotLight.CastsShadows" />, as positions in <paramref name="chosen" />. No allocation.
    /// </summary>
    /// <param name="lights">The lights.</param>
    /// <param name="chosen">The chosen indices.</param>
    /// <param name="positions">Receives the positions; its length is the limit.</param>
    /// <returns>How many.</returns>
    public static int SelectShadowedSpots(IReadOnlyList<LocalLight> lights, ReadOnlySpan<int> chosen, Span<int> positions)
    {
        int count = 0;
        for (int position = 0; position < chosen.Length && count < positions.Length; position++)
        {
            if (lights[chosen[position]] is SpotLight { CastsShadows: true }) positions[count++] = position;
        }

        return count;
    }

    /// <summary>
    /// One cascade's view: the sun's light space of the region; across, a square window of the slice sphere's diameter (with
    /// <see cref="CascadeMarginTexels" /> free at each side) moved to lie inside the region's footprint where it is smaller
    /// than the region and SNAPPED to whole texels of a grid fixed in light space; in depth, the region's range.
    /// </summary>
    private static void FitCascade(in SunLightSpace light, Vector3 cameraPosition, Vector3 forward, (float Depth, float Radius) sphere, int texels, ShadowView into)
    {
        float size = texels;
        float window = 2f * sphere.Radius * size / (size - (2f * CascadeMarginTexels));
        Vector3 center = Vector3.Transform(cameraPosition + (forward * sphere.Depth), light.View);
        (float left, float width) = FitAxis(center.X, window, light.Low.X, light.High.X, size);
        (float bottom, float height) = FitAxis(center.Y, window, light.Low.Y, light.High.Y, size);
        (float near, float far) = light.DepthRange;
        Matrix4x4 projection = Matrix4x4.CreateOrthographicOffCenter(left, left + width, bottom, bottom + height, near, MathF.Max(far, near + 1e-3f));
        into.Set(light.View * projection, MathF.Max(width, height) / size);
    }

    /// <summary>
    /// The sun's light space for a region: the view along the light (from the region's centre back towards the sun by its
    /// diagonal - fixed while the region and the light are), and the region's eight corners' bounds in it.
    /// </summary>
    private readonly struct SunLightSpace
    {
        private SunLightSpace(Matrix4x4 view, Vector3 low, Vector3 high, float diagonal)
        {
            View = view;
            Low = low;
            High = high;
            Diagonal = diagonal;
        }

        public Matrix4x4 View { get; }

        public Vector3 Low { get; }

        public Vector3 High { get; }

        public float Diagonal { get; }

        /// <summary>The near and far planes: from the region's far side back towards the sun by twice its diagonal (the view looks down -Z).</summary>
        public (float Near, float Far) DepthRange => (-High.Z - (2f * Diagonal), -Low.Z);

        public static bool TryCreate(Vector3 direction, Vector3 min, Vector3 max, out SunLightSpace space)
        {
            space = default;
            direction = NormalizeOrZero(direction);
            if (direction == Vector3.Zero || !Finite(direction) || !Finite(min) || !Finite(max) || !(min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z)) return false;
            Vector3 center = (min + max) * 0.5f;
            float diagonal = MathF.Max((max - min).Length(), 1e-3f);
            Matrix4x4 view = Matrix4x4.CreateLookTo(center - (direction * diagonal), direction, UpFor(direction));
            Vector3 low = new Vector3(float.MaxValue);
            Vector3 high = new Vector3(float.MinValue);
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 at = Vector3.Transform(BoxCorner(min, max, corner), view);
                low = Vector3.Min(low, at);
                high = Vector3.Max(high, at);
            }

            space = new SunLightSpace(view, low, high, diagonal);
            return true;
        }

        private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }
}
