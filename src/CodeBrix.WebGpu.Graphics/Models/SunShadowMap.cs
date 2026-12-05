using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Models;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>
/// The sun's shadow map of a <see cref="ModelRenderer" /> Begin/End pair (<see cref="ModelRenderer.SunShadowMap" />), for
/// receivers of the application's own - a shader that darkens what lies in the sun's shadow the way the model shader
/// does. Sample it as the model shader does: the world point moved <see cref="NormalOffset" /> along its normal, through
/// <see cref="Matrix" /> to clip space, x and y to 0..1 (y down), then <see cref="Softness" /> x <see cref="Softness" />
/// comparisons one <see cref="Texel" /> apart against the point's depth minus <see cref="DepthBias" /> with
/// <see cref="Sampler" /> (a LessEqual comparison sampler), averaged, and mixed from 1 by <see cref="Strength" /> (1 outside
/// the map).
/// </summary>
/// <remarks>
/// <para>
/// The views are the renderer's own: valid until its next shadow passes overwrite the map (its next Begin with the sun's
/// shadow) and never to be disposed by the application. Bind <see cref="View" /> as <c>texture_depth_2d</c>,
/// <see cref="ArrayView" /> as <c>texture_depth_2d_array</c>.
/// </para>
/// <para>
/// WITH CASCADES (<see cref="SunShadowSettings.Cascades" /> above 1) <see cref="View" /> and the numbers are the LAST
/// cascade's: that cascade covers the whole of the camera's view from the camera out to the reach (inside the region), so
/// it alone is right everywhere any cascade is - coarser near the camera than the model shader's nearer cascades.
/// <see cref="Cascades" /> has every cascade's numbers, for a receiver that picks between them as the model shader does
/// (from <see cref="ArrayView" />, layer i for cascade i).
/// </para>
/// </remarks>
public sealed class SunShadowMap
{
    internal SunShadowMap(GpuTexture view, GpuTexture arrayView, GpuSampler sampler, in SunShadowNumbers numbers)
    {
        View = view;
        ArrayView = arrayView;
        Sampler = sampler;
        Matrix = numbers.Matrix;
        Texel = numbers.Texel;
        DepthBias = numbers.DepthBias;
        NormalOffset = numbers.NormalOffset;
        Softness = numbers.Softness;
        Strength = numbers.Strength;
        Layer = numbers.Layer;
        Cascades = numbers.Cascades;
    }

    /// <summary>The numbers again as the renderer packed them (for receivers inside the library, such as the water).</summary>
    /// <returns>The numbers.</returns>
    internal SunShadowNumbers ToNumbers() => new SunShadowNumbers(Matrix, Texel, DepthBias, NormalOffset, Softness, Strength, Layer, Cascades);

    /// <summary>The map: a 2D Depth32Float view (with cascades, of the last cascade's layer).</summary>
    public GpuTexture View { get; }

    /// <summary>The whole map as a 2D-array Depth32Float view: one layer per cascade, the nearest first (one layer for the single map).</summary>
    public GpuTexture ArrayView { get; }

    /// <summary>The comparison sampler (LessEqual, linear, clamp to edge) the model shader tests the map with.</summary>
    public GpuSampler Sampler { get; }

    /// <summary>World to the map's clip space (the sun's orthographic view-projection; with cascades, the last cascade's), in System.Numerics' row-vector form.</summary>
    public Matrix4x4 Matrix { get; }

    /// <summary>One texel of the map in its 0..1 coordinates (1 / its size).</summary>
    public float Texel { get; }

    /// <summary>What is taken from a point's depth before the comparison (the map's 0..1 depth).</summary>
    public float DepthBias { get; }

    /// <summary>How far a point is moved along its normal before the test, in world units (against acne).</summary>
    public float NormalOffset { get; }

    /// <summary>Comparisons per side of the filter grid (1 to 5).</summary>
    public int Softness { get; }

    /// <summary>How dark the shadow is, 0..1 (<see cref="SunShadowSettings.Strength" />).</summary>
    public float Strength { get; }

    /// <summary>The layer of <see cref="ArrayView" /> that <see cref="View" /> shows: the last cascade's (0 for the single map).</summary>
    public int Layer { get; }

    /// <summary>Every cascade's numbers when the map has more than one cascade; null for the single map.</summary>
    public SunShadowCascades Cascades { get; }
}

/// <summary>
/// The sun's cascades of a <see cref="SunShadowMap" /> (<see cref="SunShadowMap.Cascades" />): what the model shader picks a
/// cascade with and samples each with. A point's cascade is the first whose far end (<see cref="Splits" />) lies beyond the
/// point's depth along <see cref="ViewAxis" /> from the camera; in the last <see cref="Blend" /> share of a cascade's slice
/// it is mixed into the next one (the last one into no shadow towards the reach; beyond the reach no shadow). Cascade i is
/// sampled as the single map is, with <see cref="Matrices" />[i], <see cref="DepthBiases" />[i] and
/// <see cref="NormalOffsets" />[i], from layer i of <see cref="SunShadowMap.ArrayView" />; the texel, softness and strength
/// are the map's.
/// </summary>
public sealed class SunShadowCascades
{
    internal SunShadowCascades(int count, Vector3 viewAxis, float blend, float[] splits, Matrix4x4[] matrices, float[] depthBiases, float[] normalOffsets)
    {
        Count = count;
        ViewAxis = viewAxis;
        Blend = blend;
        Splits = splits;
        Matrices = matrices;
        DepthBiases = depthBiases;
        NormalOffsets = normalOffsets;
    }

    /// <summary>The cascades, 2 to 4.</summary>
    public int Count { get; }

    /// <summary>The camera's view direction (unit), the axis the depth is measured along.</summary>
    public Vector3 ViewAxis { get; }

    /// <summary>The share of a slice's depth its blend band takes (0 to 0.5).</summary>
    public float Blend { get; }

    /// <summary>The far end of each cascade (four entries; those past the last repeat it).</summary>
    public IReadOnlyList<float> Splits { get; }

    /// <summary>Each cascade's view-projection, world to its clip space (four entries; unused ones zero).</summary>
    public IReadOnlyList<Matrix4x4> Matrices { get; }

    /// <summary>Each cascade's depth bias (four entries).</summary>
    public IReadOnlyList<float> DepthBiases { get; }

    /// <summary>Each cascade's normal offset, world units (four entries).</summary>
    public IReadOnlyList<float> NormalOffsets { get; }
}
