using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CodeBrix.WebGpu.Graphics.Models;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics.Water;

/// <summary>
/// The water shader's uniforms (2544 bytes; one 256-byte-aligned slot per surface drawn). Layout of
/// <c>struct Water</c> in <see cref="Shaders.WaterShaders.Surface" />: every field a Vector4, a matrix or an array of them.
/// The fields from <see cref="Mask" /> on are all zero when a surface uses none of the mask, the reflection environment,
/// the flow or the sun's cascades.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = WaterMath.UniformSize)]
internal struct WaterUniforms
{
    /// <summary>The camera's view-projection.</summary>
    [FieldOffset(0)]
    public Matrix4x4 ViewProjection;

    /// <summary>Its inverse.</summary>
    [FieldOffset(64)]
    public Matrix4x4 InverseViewProjection;

    /// <summary>xyz: the camera's position; w: the lighting's exposure.</summary>
    [FieldOffset(128)]
    public Vector4 Camera;

    /// <summary>The target's width, height, 1 / width, 1 / height (pixels).</summary>
    [FieldOffset(144)]
    public Vector4 Viewport;

    /// <summary>xyz: the direction the key light travels (unit); w: 1 when the key light is lit.</summary>
    [FieldOffset(160)]
    public Vector4 KeyDirection;

    /// <summary>rgb: the key light's colour times its intensity.</summary>
    [FieldOffset(176)]
    public Vector4 KeyColor;

    /// <summary>x: 1 for an environment (0 the hemisphere); y: its intensity; z: its last prefiltered mip level; w: its rotation about +Y.</summary>
    [FieldOffset(192)]
    public Vector4 Environment;

    /// <summary>The hemisphere's sky colour.</summary>
    [FieldOffset(208)]
    public Vector4 AmbientSky;

    /// <summary>The hemisphere's ground colour.</summary>
    [FieldOffset(224)]
    public Vector4 AmbientGround;

    /// <summary>The hemisphere's up direction.</summary>
    [FieldOffset(240)]
    public Vector4 AmbientUp;

    /// <summary>xyz: the still surface's centre; w: its rotation about +Y.</summary>
    [FieldOffset(256)]
    public Vector4 Surface;

    /// <summary>x, y: the extent along local X and Z; z: quads per side; w: one quad's side (the larger).</summary>
    [FieldOffset(272)]
    public Vector4 Extent;

    /// <summary>x: 1 with a wave field; y: its height scale; z: 1 when it moves the vertices.</summary>
    [FieldOffset(288)]
    public Vector4 Field;

    /// <summary>x, y: the field's extent in field units.</summary>
    [FieldOffset(304)]
    public Vector4 FieldExtent;

    /// <summary>rgb: absorption per unit; w: turbidity.</summary>
    [FieldOffset(320)]
    public Vector4 Absorption;

    /// <summary>rgb: the scattering colour; w: refraction.</summary>
    [FieldOffset(336)]
    public Vector4 Scattering;

    /// <summary>Reflectivity, roughness, sun glint, soft shore.</summary>
    [FieldOffset(352)]
    public Vector4 Look;

    /// <summary>Caustics strength (0: none), scale, focus, depth fade.</summary>
    [FieldOffset(368)]
    public Vector4 Caustics;

    /// <summary>x, y: the caustic net's two motion phases (radians); z, w: the flow's shifts of the net's two warps.</summary>
    [FieldOffset(384)]
    public Vector4 CausticPhase;

    /// <summary>The current phase of each detail ripple (radians).</summary>
    [FieldOffset(400)]
    public Vector4 DetailPhase;

    /// <summary>Each detail ripple: direction (x, z), wavenumber, slope amplitude.</summary>
    [FieldOffset(416)]
    public WaterDetailWaves DetailWaves;

    /// <summary>Strength, scale, slope gain, height gain.</summary>
    [FieldOffset(480)]
    public Vector4 Sheen;

    /// <summary>x: the film's drift (0..1 cycles); y: the band phase (radians).</summary>
    [FieldOffset(496)]
    public Vector4 SheenPhase;

    /// <summary>x: screen reflections; y: local-light highlights; z: shadows received; w: shader-side sRGB encoding.</summary>
    [FieldOffset(512)]
    public UInt4 Switches;

    /// <summary>x: open-water waves; y: local lights; z: the sun map's filter grid per side (0: no map); w: the caustic net's seed.</summary>
    [FieldOffset(528)]
    public UInt4 Counts;

    /// <summary>The sun's view-projection (the single map's, or the last cascade's).</summary>
    [FieldOffset(544)]
    public Matrix4x4 SunMatrix;

    /// <summary>Strength, texel (1 / size), depth bias, normal offset.</summary>
    [FieldOffset(608)]
    public Vector4 SunShadow;

    /// <summary>Two Vector4 per open-water wave (<see cref="GerstnerWaveRecord" />).</summary>
    [FieldOffset(624)]
    public WaterWaveRows Waves;

    /// <summary>Four Vector4 per local light, as the model shader's.</summary>
    [FieldOffset(1136)]
    public PbrLocalLightArray LocalLights;

    /// <summary>x: 1 with a coverage mask (the masked entry point); y: its threshold.</summary>
    [FieldOffset(2160)]
    public Vector4 Mask;

    /// <summary>x: 1 when the bound cube is the reflection environment; y: its intensity; z: its last prefiltered mip level; w: its rotation.</summary>
    [FieldOffset(2176)]
    public Vector4 Reflection;

    /// <summary>x, y: the flow's velocity along world x and z; z, w: the caustic net's offset by the flow within a cell.</summary>
    [FieldOffset(2192)]
    public Vector4 Flow;

    /// <summary>x: the sun's cascades (0 or 1: the single map); y, z: the caustic net's whole-cell offset by the flow (int bits); w: 0.</summary>
    [FieldOffset(2208)]
    public UInt4 Extra;

    /// <summary>The sun's cascades: xyz the camera's view direction, w the blend band.</summary>
    [FieldOffset(2224)]
    public Vector4 SunView;

    /// <summary>The far end of each cascade.</summary>
    [FieldOffset(2240)]
    public Vector4 SunSplits;

    /// <summary>Each cascade's depth bias.</summary>
    [FieldOffset(2256)]
    public Vector4 SunBiases;

    /// <summary>Each cascade's normal offset.</summary>
    [FieldOffset(2272)]
    public Vector4 SunOffsets;

    /// <summary>Each cascade's view-projection.</summary>
    [FieldOffset(2288)]
    public PbrMatrix4Array SunCascadeMatrices;
}

/// <summary>The four detail ripples of <see cref="WaterUniforms" />.</summary>
[InlineArray(WaterMath.DetailWaveCount)]
internal struct WaterDetailWaves
{
    private Vector4 element;
}

/// <summary>The open-water wave rows of <see cref="WaterUniforms" /> (two per wave).</summary>
[InlineArray(2 * OpenWaterWaves.MaxWaves)]
internal struct WaterWaveRows
{
    private Vector4 element;
}

/// <summary>
/// The caustic net's offset by a flow (<see cref="WaterMath.CausticFlow" />): the whole cells of the offset (the cell hash
/// is shifted by them, exactly), the offset within a cell (0..1), and the two warps' phase shifts for the whole cells
/// (wrapped, radians).
/// </summary>
/// <param name="CellX">Whole cells along x.</param>
/// <param name="CellY">Whole cells along z.</param>
/// <param name="Fraction">The offset within a cell.</param>
/// <param name="Shifts">The warps' phase shifts.</param>
internal readonly record struct CausticFlowOffset(int CellX, int CellY, Vector2 Fraction, Vector2 Shifts);

/// <summary>How the scene capture reads the target's depth.</summary>
internal enum DepthRead
{
    /// <summary><c>texture_depth_2d</c>, textureLoad (1 sample).</summary>
    Single,

    /// <summary><c>texture_depth_multisampled_2d</c>, sample 0 (4 samples).</summary>
    Multisampled,
}

/// <summary>
/// The water surface's arithmetic on the CPU (the WebPlatform graphics crate's water_math.rs): the uniform record's sizes,
/// the per-frame phases computed in double, the detail ripples' waves, the CPU twins of the shader's formulas (Schlick's
/// Fresnel, absorption and scattering by the path through the water, the soft shore, depth reconstruction, the refraction
/// fallback, the screen-space reflection's march and its fades, the caustic net, the bottom's normal and the sheen's colour
/// curve, the coverage mask's edge fade), the flow's offsets, the capture's plan and the draw's refusal.
/// <see cref="Shaders.WaterShaders.Surface" /> uses the same formulas: keep the two in step.
/// </summary>
internal static class WaterMath
{
    /// <summary>The bytes of <see cref="WaterUniforms" />.</summary>
    public const int UniformSize = 2544;

    /// <summary>The bytes before the mask, reflection, flow and cascade fields.</summary>
    public const int SurfacePart = 2160;

    /// <summary>The bytes between two surfaces' uniforms: the size rounded up to the dynamic-offset alignment.</summary>
    public const int SlotSize = (UniformSize + 255) / 256 * 256;

    /// <summary>The water's reflectance looking straight down (Schlick's F0 for water, ior 1.33).</summary>
    public const float WaterF0 = 0.02f;

    /// <summary>The steps of the screen-space reflection's march.</summary>
    public const int MarchSteps = 24;

    /// <summary>Its refinement steps.</summary>
    public const int RefineSteps = 4;

    /// <summary>The detail ripples per surface.</summary>
    public const int DetailWaveCount = 4;

    /// <summary>The sheen's band phase turns this many times faster than its drift.</summary>
    public const double SheenBandRate = 6.0;

    /// <summary>The caustic net's second motion runs at this share of the first (no visible repeat).</summary>
    public const double CausticSecondRate = 0.618034;

    /// <summary>The caustic net's warp frequency along y.</summary>
    public const double CausticWarpY = 1.7;

    /// <summary>The caustic net's warp frequency along x.</summary>
    public const double CausticWarpX = 1.3;

    /// <summary>The depth copy's format: one float per pixel, renderable, read with textureLoad.</summary>
    public const TextureFormat DepthCopyFormat = TextureFormat.R32Float;

    private static readonly float[] DetailLengths = { 1f, 0.71f, 0.53f, 0.37f };
    private static readonly float[] DetailWeights = { 0.4f, 0.3f, 0.2f, 0.1f };

    /// <summary>The direction the sheen's bands vary along.</summary>
    public static readonly (double X, double Y) SheenBandAxis = (2.2, 1.7);

    /// <summary>x cycles to a phase in 0..2 pi, from a double count of cycles (exact for hours of running time).</summary>
    /// <param name="cycles">The cycles.</param>
    /// <returns>The phase.</returns>
    public static float CyclesToPhase(double cycles) => (float)(GerstnerMath.RemEuclid(cycles, 1.0) * Math.Tau);

    /// <summary>The caustic net's two motion phases at <paramref name="seconds" /> for <paramref name="speed" /> cycles per second.</summary>
    /// <param name="seconds">The time.</param>
    /// <param name="speed">The speed.</param>
    /// <returns>The two phases.</returns>
    public static (float A, float B) CausticPhases(double seconds, float speed)
    {
        double cycles = seconds * speed;
        return (CyclesToPhase(cycles), CyclesToPhase(cycles * CausticSecondRate));
    }

    /// <summary>The sheen's drift (0..1 film cycles) and band phase (radians) at <paramref name="seconds" />.</summary>
    /// <param name="seconds">The time.</param>
    /// <param name="drift">The drift.</param>
    /// <returns>The phases.</returns>
    public static (float Drift, float Band) SheenPhases(double seconds, float drift) => SheenPhasesFlowing(seconds, drift, 0.0);

    /// <summary>The sheen's phases with its bands carried by the flow (<paramref name="along" />: <see cref="SheenFlowRate" />; 0 is <see cref="SheenPhases" /> exactly).</summary>
    /// <param name="seconds">The time.</param>
    /// <param name="drift">The drift.</param>
    /// <param name="along">The band argument's rate under the flow, radians per second.</param>
    /// <returns>The phases.</returns>
    public static (float Drift, float Band) SheenPhasesFlowing(double seconds, float drift, double along)
    {
        double cycles = seconds * drift;
        return ((float)GerstnerMath.RemEuclid(cycles, 1.0), CyclesToPhase((cycles * SheenBandRate) - (seconds * along / Math.Tau)));
    }

    /// <summary>How fast the sheen's band argument runs under a flow (radians per second).</summary>
    /// <param name="flow">The flow.</param>
    /// <param name="scale">The sheen's scale.</param>
    /// <returns>The rate.</returns>
    public static double SheenFlowRate(Vector2 flow, float scale) => ((flow.X * SheenBandAxis.X) + (flow.Y * SheenBandAxis.Y)) * scale;

    /// <summary>The caustic net's flow offset at <paramref name="seconds" /> (see <see cref="CausticFlowOffset" />): the net at p is the unmoved net at p - offset for every time; zero flow gives zeros.</summary>
    /// <param name="flow">The flow.</param>
    /// <param name="scale">The net's scale.</param>
    /// <param name="seconds">The time.</param>
    /// <returns>The offset.</returns>
    public static CausticFlowOffset CausticFlow(Vector2 flow, float scale, double seconds)
    {
        double ox = (double)flow.X * scale * seconds;
        double oy = (double)flow.Y * scale * seconds;
        double wx = Math.Floor(ox);
        double wy = Math.Floor(oy);
        Vector2 fraction = new Vector2((float)(ox - wx), (float)(oy - wy));
        static float Shift(double rate, double cells)
        {
            float phase = CyclesToPhase(-(rate * cells) / Math.Tau);
            return phase == 0f ? 0f : phase;
        }

        return new CausticFlowOffset(unchecked((int)(long)wx), unchecked((int)(long)wy), fraction, new Vector2(Shift(CausticWarpY, wy), Shift(CausticWarpX, wx)));
    }

    /// <summary>The 32-bit hash both sides use (a PCG step, then an output permutation).</summary>
    /// <param name="x">The word.</param>
    /// <returns>The hash.</returns>
    public static uint HashU32(uint x) => WaveRainMath.Pcg(x);

    /// <summary>Two numbers in 0..1 for a cell of the caustic net and a seed.</summary>
    /// <param name="x">The cell's x.</param>
    /// <param name="y">The cell's y.</param>
    /// <param name="seed">The seed.</param>
    /// <returns>The numbers.</returns>
    public static Vector2 HashCell(int x, int y, uint seed)
    {
        unchecked
        {
            uint h = HashU32((uint)x ^ HashU32((uint)y + (seed * 0x9E3779B9u)));
            uint g = HashU32(h ^ 0x68E31DA4u);
            return new Vector2((h >> 8) / 16_777_216f, (g >> 8) / 16_777_216f);
        }
    }

    /// <summary>The detail ripples of a seed: per wave its direction (x, z), wavenumber and slope amplitude.</summary>
    /// <param name="strength">The strength.</param>
    /// <param name="wavelength">The longest wavelength.</param>
    /// <param name="seed">The seed.</param>
    /// <returns>The four waves.</returns>
    public static Vector4[] DetailWaves(float strength, float wavelength, uint seed)
    {
        float angleBase = unchecked(HashU32(seed ^ 0x2545F491u)) / 4_294_967_296f * MathF.Tau;
        wavelength = MathF.Max(wavelength, 1e-3f);
        Vector4[] waves = new Vector4[DetailWaveCount];
        for (int i = 0; i < DetailWaveCount; i++)
        {
            float angle = angleBase + (i * 2.399963f);
            float k = MathF.Tau / (wavelength * DetailLengths[i]);
            waves[i] = new Vector4(MathF.Cos(angle), MathF.Sin(angle), k, MathF.Max(strength, 0f) * DetailWeights[i]);
        }

        return waves;
    }

    /// <summary>The detail ripples' current phases at <paramref name="seconds" /> (each travels at <paramref name="speed" /> units per second).</summary>
    /// <param name="waves">The waves.</param>
    /// <param name="speed">The speed.</param>
    /// <param name="seconds">The time.</param>
    /// <returns>The phases.</returns>
    public static Vector4 DetailPhases(ReadOnlySpan<Vector4> waves, float speed, double seconds) => DetailPhasesFlowing(waves, speed, Vector2.Zero, seconds);

    /// <summary>The detail ripples' phases with the whole pattern carried by <paramref name="flow" />. Zero flow is <see cref="DetailPhases" /> exactly.</summary>
    /// <param name="waves">The waves.</param>
    /// <param name="speed">The speed.</param>
    /// <param name="flow">The flow.</param>
    /// <param name="seconds">The time.</param>
    /// <returns>The phases.</returns>
    public static Vector4 DetailPhasesFlowing(ReadOnlySpan<Vector4> waves, float speed, Vector2 flow, double seconds)
    {
        float Phase(Vector4 w)
        {
            double along = ((double)w.X * flow.X) + ((double)w.Y * flow.Y);
            return CyclesToPhase(seconds * (w.Z * (speed + along)) / Math.Tau);
        }

        return new Vector4(Phase(waves[0]), Phase(waves[1]), Phase(waves[2]), Phase(waves[3]));
    }

    /// <summary>
    /// The opacity of the water where its coverage mask reads <paramref name="coverage" /> (the masked entry point's edge
    /// fade): null at or below <paramref name="threshold" /> (nothing drawn), else a smooth step from 0 just above the
    /// threshold to 1 at full coverage.
    /// </summary>
    /// <param name="coverage">The coverage.</param>
    /// <param name="threshold">The threshold.</param>
    /// <returns>The opacity, or null.</returns>
    public static float? MaskOpacity(float coverage, float threshold)
    {
        if (float.IsNaN(coverage) || coverage <= threshold) return null;
        float x = Math.Clamp((coverage - threshold) / MathF.Max(1f - threshold, 1e-6f), 0f, 1f);
        return x * x * (3f - (2f * x));
    }

    /// <summary>The slope (dh/dx, dh/dz) the detail ripples add at a world point, each faded by its wavelength over <paramref name="footprint" /> (scene units per pixel).</summary>
    /// <param name="waves">The waves.</param>
    /// <param name="phases">Their phases.</param>
    /// <param name="p">The world point (x, z).</param>
    /// <param name="footprint">Scene units per pixel.</param>
    /// <returns>The slope.</returns>
    public static Vector2 DetailSlope(ReadOnlySpan<Vector4> waves, Vector4 phases, Vector2 p, float footprint)
    {
        Vector2 slope = Vector2.Zero;
        for (int i = 0; i < waves.Length; i++)
        {
            Vector4 w = waves[i];
            float fade = OpenWaterWaves.NormalFade(MathF.Tau / MathF.Max(w.Z, 1e-6f), footprint);
            float argument = (w.Z * ((w.X * p.X) + (w.Y * p.Y))) - Lane(phases, i);
            slope += new Vector2(w.X, w.Y) * (w.W * MathF.Cos(argument) * fade);
        }

        return slope;
    }

    /// <summary>Schlick's Fresnel for water at <paramref name="cosine" />, scaled by <paramref name="reflectivity" /> and kept in 0..1.</summary>
    /// <param name="cosine">The view against the normal.</param>
    /// <param name="reflectivity">The reflectivity.</param>
    /// <returns>The reflectance.</returns>
    public static float Fresnel(float cosine, float reflectivity)
    {
        float c = Math.Clamp(cosine, 0f, 1f);
        float m = 1f - c;
        return Math.Clamp((WaterF0 + ((1f - WaterF0) * m * m * m * m * m)) * reflectivity, 0f, 1f);
    }

    /// <summary>What is left of light after <paramref name="path" /> units through water absorbing <paramref name="absorption" /> per unit.</summary>
    /// <param name="absorption">The absorption.</param>
    /// <param name="path">The path.</param>
    /// <returns>The transmittance.</returns>
    public static Vector3 Transmittance(Vector3 absorption, float path)
    {
        Vector3 a = -Vector3.Max(absorption, Vector3.Zero) * MathF.Max(path, 0f);
        return new Vector3(MathF.Exp(a.X), MathF.Exp(a.Y), MathF.Exp(a.Z));
    }

    /// <summary>The water's colour from the bottom's colour seen through <paramref name="path" /> units: absorbed, with the scattered colour (lit by <paramref name="light" />) taking over at the rate <paramref name="turbidity" />.</summary>
    /// <param name="bottom">The bottom's colour.</param>
    /// <param name="absorption">The absorption.</param>
    /// <param name="scattering">The scattering colour.</param>
    /// <param name="turbidity">The turbidity.</param>
    /// <param name="light">The light.</param>
    /// <param name="path">The path.</param>
    /// <returns>The colour.</returns>
    public static Vector3 Tint(Vector3 bottom, Vector3 absorption, Vector3 scattering, float turbidity, Vector3 light, float path)
    {
        path = MathF.Max(path, 0f);
        return (bottom * Transmittance(absorption, path)) + (scattering * light * (1f - MathF.Exp(-MathF.Max(turbidity, 0f) * path)));
    }

    /// <summary>How much of the water's own look shows where the path through it is <paramref name="path" />: 0 at the shore, 1 from <paramref name="softShore" /> on (1 everywhere when 0).</summary>
    /// <param name="path">The path.</param>
    /// <param name="softShore">The soft shore.</param>
    /// <returns>The share.</returns>
    public static float Shore(float path, float softShore)
    {
        if (softShore <= 0f) return 1f;
        float x = Math.Clamp(path / softShore, 0f, 1f);
        return x * x * (3f - (2f * x));
    }

    /// <summary>The world point at screen <paramref name="uv" /> (0..1, y down) and depth (0..1).</summary>
    /// <param name="inverseViewProjection">The inverse view-projection.</param>
    /// <param name="uv">The screen point.</param>
    /// <param name="depth">The depth.</param>
    /// <returns>The world point.</returns>
    public static Vector3 Reconstruct(Matrix4x4 inverseViewProjection, Vector2 uv, float depth)
    {
        Vector4 world = Vector4.Transform(new Vector4((uv.X * 2f) - 1f, 1f - (uv.Y * 2f), depth, 1f), inverseViewProjection);
        return new Vector3(world.X, world.Y, world.Z) / world.W;
    }

    /// <summary>A world point's screen uv and depth; null behind the camera.</summary>
    /// <param name="viewProjection">The view-projection.</param>
    /// <param name="world">The world point.</param>
    /// <returns>The uv and depth, or null.</returns>
    public static (Vector2 Uv, float Depth)? Project(Matrix4x4 viewProjection, Vector3 world)
    {
        Vector4 clip = Vector4.Transform(new Vector4(world, 1f), viewProjection);
        if (clip.W <= 1e-6f) return null;
        Vector3 ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
        return (new Vector2((ndc.X * 0.5f) + 0.5f, 0.5f - (ndc.Y * 0.5f)), ndc.Z);
    }

    /// <summary>The refraction's fallback rule: the shifted view is used only when what it finds lies BEHIND the water's own depth there.</summary>
    /// <param name="shiftedSceneDepth">The scene depth the shifted view finds.</param>
    /// <param name="waterDepth">The water's depth there.</param>
    /// <returns>True when the shifted view is used.</returns>
    public static bool UsesShifted(float shiftedSceneDepth, float waterDepth) => shiftedSceneDepth >= waterDepth;

    /// <summary>The screen-edge fade of a reflection found at <paramref name="uv" />: 0 at the edge, 1 from a tenth of the screen inwards.</summary>
    /// <param name="uv">The screen point.</param>
    /// <returns>The fade.</returns>
    public static float EdgeFade(Vector2 uv)
    {
        Vector2 m = Vector2.Min(uv, Vector2.One - uv);
        float e = MathF.Min(m.X, m.Y);
        float x = Math.Clamp(e / 0.1f, 0f, 1f);
        return x * x * (3f - (2f * x));
    }

    /// <summary>The fade of a reflected ray <paramref name="r" /> by how far it turns back toward the camera (<paramref name="v" />) and dips under the horizon.</summary>
    /// <param name="r">The reflected ray.</param>
    /// <param name="v">From the surface to the eye.</param>
    /// <returns>The fade.</returns>
    public static float FacingFade(Vector3 r, Vector3 v)
    {
        float back = Math.Clamp(1f - (2f * Vector3.Dot(r, v)), 0f, 1f);
        float up = Math.Clamp((r.Y + 0.05f) / 0.1f, 0f, 1f);
        return back * up;
    }

    /// <summary>
    /// The screen-space reflection's march (the shader's twin): from <paramref name="start" /> along
    /// <paramref name="direction" /> up to <paramref name="maxDistance" />, in <see cref="MarchSteps" /> steps growing with
    /// the square of the step number, against the scene depth; a hit is where the ray passes behind a surface by less than
    /// about two steps, refined by <see cref="RefineSteps" /> halvings. Null for a miss.
    /// </summary>
    /// <param name="depthAt">The scene depth at a screen point.</param>
    /// <param name="viewProjection">The view-projection.</param>
    /// <param name="inverseViewProjection">Its inverse.</param>
    /// <param name="start">The start.</param>
    /// <param name="direction">The unit direction.</param>
    /// <param name="maxDistance">The farthest distance.</param>
    /// <returns>The hit's uv and distance along the ray, or null.</returns>
    public static (Vector2 Uv, float Distance)? March(Func<Vector2, float> depthAt, Matrix4x4 viewProjection, Matrix4x4 inverseViewProjection, Vector3 start, Vector3 direction, float maxDistance)
    {
        (Vector2 Uv, float Behind)? Behind(float t)
        {
            Vector3 q = start + (direction * t);
            (Vector2 Uv, float Depth)? projected = Project(viewProjection, q);
            if (projected == null) return null;
            Vector2 uv = projected.Value.Uv;
            if (uv.X < 0f || uv.Y < 0f || uv.X > 1f || uv.Y > 1f) return null;
            float scene = depthAt(uv);
            if (scene >= 1f) return (uv, float.NegativeInfinity);
            Vector3 eye = Reconstruct(inverseViewProjection, uv, 0f);
            Vector3 surface = Reconstruct(inverseViewProjection, uv, scene);
            return (uv, Vector3.Distance(eye, q) - Vector3.Distance(eye, surface));
        }

        float previous = 0f;
        for (int i = 1; i <= MarchSteps; i++)
        {
            float s = i / (float)MarchSteps;
            float t = maxDistance * s * s;
            (Vector2 Uv, float Behind)? found = Behind(t);
            if (found == null) return null;
            float thickness = MathF.Max(2f * (t - previous), 0.05f);
            if (found.Value.Behind > 0f && found.Value.Behind < thickness)
            {
                float low = previous;
                float high = t;
                Vector2 hit = found.Value.Uv;
                for (int step = 0; step < RefineSteps; step++)
                {
                    float middle = 0.5f * (low + high);
                    (Vector2 Uv, float Behind)? at = Behind(middle);
                    if (at != null && at.Value.Behind > 0f)
                    {
                        high = middle;
                        hit = at.Value.Uv;
                    }
                    else
                    {
                        low = middle;
                    }
                }

                return (hit, high);
            }

            previous = t;
        }

        return null;
    }

    /// <summary>The unit normal of the bottom from its point <paramref name="b" /> and the points of the next pixel across and down, turned to face <paramref name="v" />.</summary>
    /// <param name="b">The bottom's point.</param>
    /// <param name="bx">The next pixel's point across.</param>
    /// <param name="by">The next pixel's point down.</param>
    /// <param name="v">The eye side.</param>
    /// <returns>The normal.</returns>
    public static Vector3 BottomNormal(Vector3 b, Vector3 bx, Vector3 by, Vector3 v)
    {
        Vector3 n = GerstnerMath.NormalizeOr(Vector3.Cross(by - b, bx - b), Vector3.UnitY);
        return Vector3.Dot(n, v) < 0f ? -n : n;
    }

    /// <summary>The caustic net at point <paramref name="p" /> (in net cells) for the motion phases and a seed: bright thin cell edges, 0..1.</summary>
    /// <param name="p">The point.</param>
    /// <param name="phaseA">The first phase.</param>
    /// <param name="phaseB">The second phase.</param>
    /// <param name="seed">The seed.</param>
    /// <returns>The net.</returns>
    public static float CausticNet(Vector2 p, float phaseA, float phaseB, uint seed) => CausticNetMoved(p, phaseA, phaseB, Vector2.Zero, 0, 0, seed);

    /// <summary>The caustic net moved by the flow (the shader's <c>caustic_net</c>): <paramref name="p" /> already less the offset within a cell, the warps' phases shifted, the cells moved back.</summary>
    /// <param name="p">The point.</param>
    /// <param name="phaseA">The first phase.</param>
    /// <param name="phaseB">The second phase.</param>
    /// <param name="shifts">The warps' shifts.</param>
    /// <param name="cellX">Whole cells along x.</param>
    /// <param name="cellY">Whole cells along y.</param>
    /// <param name="seed">The seed.</param>
    /// <returns>The net.</returns>
    public static float CausticNetMoved(Vector2 p, float phaseA, float phaseB, Vector2 shifts, int cellX, int cellY, uint seed)
    {
        Vector2 q = p + (0.35f * new Vector2(MathF.Sin((p.Y * 1.7f) + phaseB + shifts.X), MathF.Sin((p.X * 1.3f) - phaseB + 1f + shifts.Y)));
        Vector2 cell = new Vector2(MathF.Floor(q.X), MathF.Floor(q.Y));
        Vector2 f = q - cell;
        float d1 = 8f;
        float d2 = 8f;
        for (int y = -1; y <= 1; y++)
        {
            for (int x = -1; x <= 1; x++)
            {
                Vector2 h = HashCell(unchecked((int)cell.X - cellX + x), unchecked((int)cell.Y - cellY + y), seed);
                Vector2 point = new Vector2(x, y) + new Vector2(0.5f) + (0.38f * new Vector2(MathF.Sin(phaseA + (MathF.Tau * h.X)), MathF.Sin(phaseB + (MathF.Tau * h.Y))));
                float d = Vector2.Distance(point, f);
                if (d < d1)
                {
                    d2 = d1;
                    d1 = d;
                }
                else if (d < d2)
                {
                    d2 = d;
                }
            }
        }

        float t = Math.Clamp((d2 - d1) / 0.18f, 0f, 1f);
        float line = 1f - (t * t * (3f - (2f * t)));
        return line * line;
    }

    /// <summary>The sheen's interference colour for a film thickness (in cycles; period 1).</summary>
    /// <param name="film">The film.</param>
    /// <returns>The colour.</returns>
    public static Vector3 SheenColor(float film) =>
        new Vector3(0.5f + (0.5f * MathF.Cos(MathF.Tau * film)), 0.5f + (0.5f * MathF.Cos(MathF.Tau * (film + 0.33f))), 0.5f + (0.5f * MathF.Cos(MathF.Tau * (film + 0.67f))));

    /// <summary>The sheen added to the water's colour: the colour around its middle (signed), stronger where the surface slopes, times <paramref name="strength" /> (0: nothing).</summary>
    /// <param name="film">The film.</param>
    /// <param name="steepness">The slope.</param>
    /// <param name="strength">The strength.</param>
    /// <returns>The added colour.</returns>
    public static Vector3 SheenContribution(float film, float steepness, float strength)
    {
        if (strength <= 0f) return Vector3.Zero;
        return (SheenColor(film) - new Vector3(0.45f)) * ((0.10f + (0.9f * Math.Clamp(steepness, 0f, 0.6f))) * 0.5f * strength);
    }

    /// <summary>
    /// The capture's plan for a target of <paramref name="sampleCount" /> samples and depth format
    /// <paramref name="depth" /> (Undefined: none).
    /// </summary>
    /// <param name="sampleCount">The sample count.</param>
    /// <param name="depth">The depth format.</param>
    /// <returns>How the depth is read.</returns>
    /// <exception cref="ArgumentException">No depth, another depth format than Depth32Float, or a sample count other than 1 and 4.</exception>
    public static DepthRead CapturePlan(int sampleCount, TextureFormat depth)
    {
        if (depth == TextureFormat.Undefined)
        {
            throw new ArgumentException("The water's scene capture reads the target's depth, and this target has none; make the target with depth: context.CreateHeadlessTarget(width, height, format, withDepth: true, depthFormat: TextureFormat.Depth32Float).", "target");
        }

        if (depth != TextureFormat.Depth32Float)
        {
            throw new ArgumentException("The water's scene capture reads the target's depth, and this target's depth is " + depth + "; make the target with depthFormat: TextureFormat.Depth32Float.", "target");
        }

        return sampleCount switch
        {
            1 => DepthRead.Single,
            4 => DepthRead.Multisampled,
            _ => throw new ArgumentException("The water's scene capture reads targets of 1 or 4 samples; this one has " + sampleCount + ".", "target"),
        };
    }

    /// <summary>
    /// Why a surface may not be drawn into a pass of frame <paramref name="passFrame" />: no capture this frame
    /// (<paramref name="capturedFrame" /> is the frame of the last capture), or a pass on another target than the captured
    /// one. Null when it may.
    /// </summary>
    /// <param name="capturedFrame">The frame of the last capture, or null.</param>
    /// <param name="passFrame">The pass's frame.</param>
    /// <param name="sameTarget">The pass draws into the captured target.</param>
    /// <returns>The refusal, or null.</returns>
    public static string DrawRefusal(long? capturedFrame, long passFrame, bool sameTarget)
    {
        if (capturedFrame != passFrame)
        {
            return "WaterRenderer.Draw needs this frame's scene capture: call CaptureScene(frame, target) after the pass with the opaque parts and the sky, then draw the water in a later pass on that target.";
        }

        if (!sameTarget)
        {
            return "WaterRenderer.Draw was given a pass on another target than the one captured; draw the water into a pass on the HeadlessRenderTarget given to CaptureScene (begin it with frame.BeginRenderPass(target.View, null, null) to load its colour and depth).";
        }

        return null;
    }

    /// <summary>A local vector of the surface (before its rotation <paramref name="angle" /> about +Y) in world axes (glam's <c>Mat3::from_rotation_y</c>).</summary>
    /// <param name="v">The vector.</param>
    /// <param name="angle">The angle.</param>
    /// <returns>The rotated vector.</returns>
    public static Vector3 RotateY(Vector3 v, float angle)
    {
        (float s, float c) = MathF.SinCos(angle);
        return new Vector3((c * v.X) + (s * v.Z), v.Y, (-s * v.X) + (c * v.Z));
    }

    /// <summary>A lane of a Vector4.</summary>
    /// <param name="value">The vector.</param>
    /// <param name="index">0 to 3.</param>
    /// <returns>The lane.</returns>
    public static float Lane(Vector4 value, int index) => index switch { 0 => value.X, 1 => value.Y, 2 => value.Z, _ => value.W };
}
