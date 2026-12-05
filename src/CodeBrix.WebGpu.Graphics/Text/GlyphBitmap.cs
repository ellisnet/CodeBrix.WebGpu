using System;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>
/// A rasterised glyph (or a rasterised paragraph, <see cref="GlyphRasterizer.RasterizeParagraph" />): COVERAGE, one byte
/// a pixel (0 = nothing, 255 = fully inside), rows from the top, and where the bitmap sits. A glyph without ink gives
/// an empty bitmap (0 x 0).
/// </summary>
/// <remarks>
/// THE BITMAP'S PLACE: its top-left corner is <see cref="Left" /> pixels to the right of the glyph's pen position (the
/// text's origin, for a paragraph) and <see cref="Top" /> pixels DOWN from the baseline (negative for ink above the
/// baseline, as nearly all of it is). The bitmap keeps one empty pixel on every side of the ink, so that a linearly
/// filtered quad of it fades to nothing at its edge.
/// </remarks>
public sealed class GlyphBitmap
{
    /// <summary>A bitmap of the caller's own (for <see cref="GlyphAtlas.InsertBitmap" />).</summary>
    /// <param name="width">The width in pixels (0 or more).</param>
    /// <param name="height">The height in pixels (0 or more).</param>
    /// <param name="left">From the pen position to the bitmap's left edge, pixels.</param>
    /// <param name="top">From the baseline to the bitmap's top edge, pixels (down is positive).</param>
    /// <param name="coverage"><paramref name="width" /> x <paramref name="height" /> bytes of coverage, rows from the top (kept, not copied).</param>
    /// <exception cref="ArgumentOutOfRangeException">A size is negative.</exception>
    /// <exception cref="ArgumentException"><paramref name="coverage" /> does not hold width x height bytes.</exception>
    public GlyphBitmap(int width, int height, int left, int top, byte[] coverage)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        coverage ??= Array.Empty<byte>();
        if (coverage.Length != width * height) throw new ArgumentException("The coverage needs " + (width * height) + " bytes (width x height); it has " + coverage.Length + ".", nameof(coverage));
        Width = width;
        Height = height;
        Left = left;
        Top = top;
        Coverage = coverage;
    }

    /// <summary>The empty bitmap (a glyph without ink).</summary>
    public static GlyphBitmap Empty { get; } = new GlyphBitmap(0, 0, 0, 0, Array.Empty<byte>());

    /// <summary>The width in pixels.</summary>
    public int Width { get; }

    /// <summary>The height in pixels.</summary>
    public int Height { get; }

    /// <summary>From the pen position to the bitmap's left edge, pixels (right is positive).</summary>
    public int Left { get; }

    /// <summary>From the baseline to the bitmap's top edge, pixels (DOWN is positive).</summary>
    public int Top { get; }

    /// <summary><see cref="Width" /> x <see cref="Height" /> bytes of coverage, row by row from the top.</summary>
    public byte[] Coverage { get; }

    /// <summary>True when the bitmap has no pixels (a glyph without ink).</summary>
    public bool IsEmpty => Width == 0 || Height == 0;

    /// <summary>The coverage of one pixel.</summary>
    /// <param name="x">The column.</param>
    /// <param name="y">The row (from the top).</param>
    /// <returns>0 to 255.</returns>
    public byte At(int x, int y) => Coverage[(y * Width) + x];

    /// <summary>The size and place.</summary>
    /// <returns>For example <c>GlyphBitmap 12 x 12 at (-1, -11)</c>.</returns>
    public override string ToString() => "GlyphBitmap " + Width + " x " + Height + " at (" + Left + ", " + Top + ")";
}
