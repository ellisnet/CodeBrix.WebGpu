namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>How a <see cref="GlyphAtlas" /> stores a texel.</summary>
public enum AtlasPixelFormat
{
    /// <summary>
    /// Four bytes a texel, STRAIGHT alpha: white (255, 255, 255) with the coverage as alpha - empty texels are white
    /// with alpha 0, so a linearly filtered edge shows no dark fringe. The form <see cref="SpriteBatch" />'s default
    /// <see cref="BlendPreset.AlphaBlend" /> draws in any colour by its tint (the default).
    /// </summary>
    Rgba8,

    /// <summary>Four bytes a texel, PREMULTIPLIED alpha: the coverage in all four channels (empty texels are 0, 0, 0, 0). For <see cref="BlendPreset.PremultipliedAlpha" />.</summary>
    Rgba8Premultiplied,

    /// <summary>One byte a texel: the coverage (an R8 texture; a shader of the caller's reads it as alpha).</summary>
    Alpha8,
}

/// <summary>Facts about <see cref="AtlasPixelFormat" /> values.</summary>
public static class AtlasPixelFormats
{
    /// <summary>The bytes a texel takes: 1 or 4.</summary>
    /// <param name="format">The format.</param>
    /// <returns>1 for <see cref="AtlasPixelFormat.Alpha8" />, else 4.</returns>
    public static int BytesPerPixel(this AtlasPixelFormat format) => format == AtlasPixelFormat.Alpha8 ? 1 : 4;
}
