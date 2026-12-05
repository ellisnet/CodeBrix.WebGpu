using System;
using System.Collections.Generic;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>
/// A laid-out text (<see cref="GlyphAtlas.LayoutText" />, <see cref="GlyphAtlas.ParagraphQuads" />): the quads to draw
/// (every line's, in order; a glyph without ink has none), the lines, the metrics and the characters the font lacks.
/// Draw it with <see cref="SpriteBatch.DrawText(GpuTexture, TextQuads, System.Numerics.Vector2, Color4)" /> or quad by quad.
/// </summary>
public sealed class TextQuads
{
    internal TextQuads(float size, GlyphQuad[] quads, TextLine[] lines, TextMetrics metrics, MissingCharacter[] missing)
    {
        Size = size;
        Quads = quads;
        Lines = lines;
        Metrics = metrics;
        Missing = missing;
    }

    /// <summary>The em size it was laid out at (to the nearest 1/64 pixel), pixels.</summary>
    public float Size { get; }

    /// <summary>The quads, line after line, left to right within a line.</summary>
    public IReadOnlyList<GlyphQuad> Quads { get; }

    /// <summary>The lines.</summary>
    public IReadOnlyList<TextLine> Lines { get; }

    /// <summary>The widths and vertical metrics, as <see cref="Font.MeasureText" /> gives them.</summary>
    public TextMetrics Metrics { get; }

    /// <summary>The characters the font lacks, in text order, UTF-16 indices in the whole text (each drawn as the font's <c>.notdef</c> glyph).</summary>
    public IReadOnlyList<MissingCharacter> Missing { get; }

    /// <summary>True when any character was missing from the font.</summary>
    public bool HasMissingCharacters => Missing.Count > 0;

    /// <summary>The box round every quad (left, top, right, bottom; pixels from the origin), null when no glyph has ink. The ink's box, with the bitmaps' one-pixel margin.</summary>
    /// <returns>The box, or null.</returns>
    public (float Left, float Top, float Right, float Bottom)? InkBounds()
    {
        if (Quads.Count == 0) return null;
        float left = float.MaxValue;
        float top = float.MaxValue;
        float right = float.MinValue;
        float bottom = float.MinValue;
        foreach (GlyphQuad quad in Quads)
        {
            left = Math.Min(left, quad.X);
            top = Math.Min(top, quad.Y);
            right = Math.Max(right, quad.X + quad.Width);
            bottom = Math.Max(bottom, quad.Y + quad.Height);
        }

        return (left, top, right, bottom);
    }
}
