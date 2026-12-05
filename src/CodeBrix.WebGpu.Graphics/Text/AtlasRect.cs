using System;
using System.Drawing;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>A rectangle of a <see cref="GlyphAtlas" />, in texels (x right, y down from the top-left texel).</summary>
/// <param name="X">The left edge.</param>
/// <param name="Y">The top edge.</param>
/// <param name="Width">The width.</param>
/// <param name="Height">The height.</param>
public readonly record struct AtlasRect(int X, int Y, int Width, int Height)
{
    /// <summary>True when it covers no texel.</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>The smallest rectangle that holds both (an empty one adds nothing).</summary>
    /// <param name="other">The other rectangle.</param>
    /// <returns>The union.</returns>
    public AtlasRect Union(AtlasRect other)
    {
        if (IsEmpty) return other;
        if (other.IsEmpty) return this;
        int x0 = Math.Min(X, other.X);
        int y0 = Math.Min(Y, other.Y);
        int x1 = Math.Max(X + Width, other.X + other.Width);
        int y1 = Math.Max(Y + Height, other.Y + other.Height);
        return new AtlasRect(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>Its texture coordinates in an atlas of that size: (u0, v0, u1, v1), 0 to 1.</summary>
    /// <param name="atlasWidth">The atlas width in texels.</param>
    /// <param name="atlasHeight">The atlas height in texels.</param>
    /// <returns>The coordinates.</returns>
    public (float U0, float V0, float U1, float V1) Uv(int atlasWidth, int atlasHeight)
    {
        float w = Math.Max(atlasWidth, 1);
        float h = Math.Max(atlasHeight, 1);
        return (X / w, Y / h, (X + Width) / w, (Y + Height) / h);
    }

    /// <summary>The rectangle as a <see cref="RectangleF" /> (for <see cref="SpriteBatch" />'s source rectangles).</summary>
    /// <returns>The rectangle.</returns>
    public RectangleF ToRectangleF() => new RectangleF(X, Y, Width, Height);
}

/// <summary>
/// A glyph in a <see cref="GlyphAtlas" />: where its bitmap is, and where the bitmap goes relative to the glyph's pen
/// position (as <see cref="GlyphBitmap" />'s Left and Top: pixels right of the pen, pixels DOWN from the baseline). A
/// glyph without ink has an empty <see cref="Rect" />.
/// </summary>
/// <param name="Rect">The bitmap's rectangle in the atlas (empty for a glyph without ink).</param>
/// <param name="Left">From the pen position to the bitmap's left edge, pixels.</param>
/// <param name="Top">From the baseline to the bitmap's top edge, pixels (down is positive).</param>
public readonly record struct AtlasGlyph(AtlasRect Rect, int Left, int Top);
