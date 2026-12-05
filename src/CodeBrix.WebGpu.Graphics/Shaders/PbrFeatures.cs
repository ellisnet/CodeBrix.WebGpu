using System;

namespace CodeBrix.WebGpu.Graphics.Shaders;

/// <summary>
/// What a variant of the model shader (<see cref="PbrBodyShader" />) compiles in, one shader module per combination,
/// plus the pipeline-only flags above the shader bits. The bit layout is the WebPlatform graphics crate's.
/// </summary>
[Flags]
internal enum PbrFeatures
{
    /// <summary>Nothing beyond the base metallic-roughness shading.</summary>
    None = 0,

    /// <summary>GPU skinning from the skin stream and the instance's joint palette.</summary>
    Skinned = 1 << 0,

    /// <summary>Morph targets from the model's delta buffer and the instance's weights.</summary>
    Morphed = 1 << 1,

    /// <summary>A normal map (tangent frame from TANGENT, else from screen-space derivatives).</summary>
    NormalMap = 1 << 2,

    /// <summary>KHR_materials_unlit: the base colour is the output.</summary>
    Unlit = 1 << 3,

    /// <summary>Alpha mode MASK: discard below the cutoff, write alpha 1.</summary>
    AlphaMask = 1 << 4,

    /// <summary>Alpha mode BLEND: keep alpha.</summary>
    AlphaBlend = 1 << 5,

    /// <summary>doubleSided: back faces shade with flipped normals.</summary>
    DoubleSided = 1 << 6,

    /// <summary>KHR_materials_clearcoat (approximated: a second GGX lobe on the geometric normal).</summary>
    ClearCoat = 1 << 7,

    /// <summary>The target is a non-sRGB 8-bit format: the shader encodes linear to sRGB itself.</summary>
    EncodeSrgb = 1 << 8,

    /// <summary>
    /// The frame has local lights (point lights, spotlights): the shader loops over them.
    /// </summary>
    LocalLights = 1 << 9,

    /// <summary>
    /// The frame has shadow maps: the shader tests against them for the instances that receive shadows.
    /// </summary>
    Shadows = 1 << 10,

    /// <summary>
    /// A level-of-detail fade: the instance record's dither code decides which pixels are kept (an 8 x 8 dot pattern,
    /// the two levels of a cross-fade complementary); a blended part multiplies its alpha by the coverage instead.
    /// Read only by <see cref="PbrBodyShader" /> and <see cref="ShadowDepthShader" />.
    /// </summary>
    DitherFade = 1 << 11,

    /// <summary>
    /// Pipeline-only (no shader change): the draw's model matrix has a negative determinant (a mirroring node or
    /// instance transform), so clockwise triangles are the front faces (glTF 2.0 rule). Above the shader features, so
    /// those stay the low contiguous bits.
    /// </summary>
    Mirrored = 1 << 12,

    /// <summary>
    /// Pipeline-only (no shader change): an opaque or alpha-tested part of an instance whose alpha is below 1, drawn
    /// with alpha blending and a read-only depth test like a blended part.
    /// </summary>
    Faded = 1 << 13,

    /// <summary>
    /// Pipeline-only (no shader change): the FIRST of the two draws of a part that is both blended and double-sided -
    /// only its back faces (front faces culled).
    /// </summary>
    BackFaces = 1 << 14,

    /// <summary>
    /// Pipeline-only (no shader change): the SECOND of the two draws of a part that is both blended and double-sided -
    /// only its front faces (back faces culled).
    /// </summary>
    FrontFaces = 1 << 15,

    /// <summary>Every pipeline-only feature: <see cref="Mirrored" />, <see cref="Faded" />, <see cref="BackFaces" /> and <see cref="FrontFaces" />.</summary>
    PipelineOnly = Mirrored | Faded | BackFaces | FrontFaces,
}
