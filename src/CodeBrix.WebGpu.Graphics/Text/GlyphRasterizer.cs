using System;
using System.Collections.Generic;
using System.Numerics;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>
/// Turns glyph outlines into COVERAGE bitmaps (<see cref="GlyphBitmap" />: one byte a pixel, non-zero winding as fonts
/// need, an exact horizontal span coverage on 16 sub-lines a pixel row): one glyph at a size and a horizontal subpixel
/// offset, an outline of the caller's own, or a whole laid-out paragraph at its exact, unrounded glyph positions.
/// </summary>
public static class GlyphRasterizer
{
    /// <summary>
    /// The largest em size, in pixels, a glyph is rasterised at (a larger size gives an empty bitmap): far beyond text
    /// on a screen, and a guard against a size that would ask for gigabytes.
    /// </summary>
    public const float MaxRasterSize = 2048f;

    /// <summary>
    /// Rasterises glyph <paramref name="glyphId" /> of <paramref name="font" /> at an em size in pixels, its pen position
    /// moved <paramref name="offsetX" /> pixels to the right (0 for a glyph on a whole pixel; a fraction for a subpixel
    /// position). Glyph 0 is the font's <c>.notdef</c> glyph. An empty bitmap for a glyph without ink, a size that is
    /// not a positive number or one above <see cref="MaxRasterSize" />.
    /// </summary>
    /// <param name="font">The font.</param>
    /// <param name="glyphId">The glyph.</param>
    /// <param name="size">The em size in pixels.</param>
    /// <param name="offsetX">The pen's offset to the right, pixels.</param>
    /// <returns>The bitmap.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="font" /> is null.</exception>
    public static GlyphBitmap RasterizeGlyph(Font font, int glyphId, float size, float offsetX = 0f)
    {
        ArgumentNullException.ThrowIfNull(font);
        return RasterizeOutline(font.GetGlyphOutline(glyphId), font.UnitsPerEm, size, offsetX);
    }

    /// <summary>
    /// Rasterises an outline in font units (y up) with <paramref name="unitsPerEm" /> units to the em, at an em size in
    /// pixels, moved <paramref name="offsetX" /> pixels to the right - the step <see cref="RasterizeGlyph" /> takes after
    /// reading the outline, for an outline of the caller's own (or one changed by the caller). A contour left open is
    /// closed. One empty pixel is kept on every side of the ink.
    /// </summary>
    /// <param name="outline">The outline.</param>
    /// <param name="unitsPerEm">Font units per em.</param>
    /// <param name="size">The em size in pixels.</param>
    /// <param name="offsetX">The pen's offset to the right, pixels.</param>
    /// <returns>The bitmap (empty for no ink, a bad size or bad units).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="outline" /> is null.</exception>
    public static GlyphBitmap RasterizeOutline(GlyphOutline outline, float unitsPerEm, float size, float offsetX = 0f)
    {
        ArgumentNullException.ThrowIfNull(outline);
        if (outline.Bounds is not OutlineBounds bounds) return GlyphBitmap.Empty;
        if (!float.IsFinite(size) || size <= 0f || size > MaxRasterSize || !float.IsFinite(unitsPerEm) || unitsPerEm <= 0f) return GlyphBitmap.Empty;
        if (!float.IsFinite(offsetX)) offsetX = 0f;
        float scale = size / unitsPerEm;

        // Pixels: x right, y DOWN from the baseline; one empty pixel round the ink.
        int left = (int)MathF.Floor((bounds.MinX * scale) + offsetX) - 1;
        int right = (int)MathF.Ceiling((bounds.MaxX * scale) + offsetX) + 1;
        int top = (int)MathF.Floor(-bounds.MaxY * scale) - 1;
        int bottom = (int)MathF.Ceiling(-bounds.MinY * scale) + 1;
        int width = Math.Max(right - left, 0);
        int height = Math.Max(bottom - top, 0);
        if (width <= 2 || height <= 2) return GlyphBitmap.Empty;
        float ox = offsetX - left;
        float oy = -top;
        List<List<Vector2>> polygons = new List<List<Vector2>>();
        OutlineFlattener.Flatten(outline.Commands, point => new Vector2((point.X * scale) + ox, oy - (point.Y * scale)), OutlineFlattener.GlyphTolerance, polygons);
        return new GlyphBitmap(width, height, left, top, CoverageFiller.Fill(width, height, polygons));
    }

    /// <summary>
    /// Rasterises a whole laid-out paragraph in ONE bitmap, every glyph at its EXACT, unrounded place
    /// (<see cref="ParagraphGlyph.X" />, <see cref="ParagraphGlyph.Y" />; no snapping, so what is drawn is exactly
    /// what was measured), overlapping ink counted once. The bitmap covers the paragraph's box (from its left edge to
    /// the box width - or the widest line when nothing wraps - and from <c>Ascent</c> above the first baseline down to
    /// <see cref="Paragraph.Height" />) and all of the ink, plus <paramref name="padding" /> empty pixels on every
    /// side; <see cref="GlyphBitmap.Left" /> and <see cref="GlyphBitmap.Top" /> place it relative to the paragraph's
    /// origin (the box's left edge on the first baseline). This is what text-to-texture uploads.
    /// </summary>
    /// <param name="font">The font the paragraph was laid out in.</param>
    /// <param name="paragraph">The paragraph.</param>
    /// <param name="padding">Empty pixels kept round the box and the ink (0 or more; default 1).</param>
    /// <returns>The bitmap (empty for an empty paragraph, or a size above <see cref="MaxRasterSize" />).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="font" /> or <paramref name="paragraph" /> is null.</exception>
    /// <exception cref="ArgumentException">The bitmap would have more pixels than one .NET array can hold.</exception>
    public static GlyphBitmap RasterizeParagraph(Font font, Paragraph paragraph, int padding = 1)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(paragraph);
        padding = Math.Max(padding, 0);
        float size = paragraph.Size;
        if (!float.IsFinite(size) || size <= 0f || size > MaxRasterSize || paragraph.Lines.Count == 0) return GlyphBitmap.Empty;
        float scale = size / font.UnitsPerEm;
        float boxWidth = float.IsFinite(paragraph.BoxWidth) ? paragraph.BoxWidth : paragraph.ContentWidth;
        float minX = 0f;
        float maxX = boxWidth;
        float minY = -paragraph.Ascent;
        float maxY = paragraph.Height - paragraph.Ascent;
        foreach (ParagraphGlyph glyph in paragraph.Glyphs)
        {
            if (font.GetGlyphOutline(glyph.GlyphId).Bounds is not OutlineBounds b) continue;
            minX = Math.Min(minX, glyph.X + (b.MinX * scale));
            maxX = Math.Max(maxX, glyph.X + (b.MaxX * scale));
            minY = Math.Min(minY, glyph.Y - (b.MaxY * scale));
            maxY = Math.Max(maxY, glyph.Y - (b.MinY * scale));
        }

        int left = (int)MathF.Floor(minX) - padding;
        int top = (int)MathF.Floor(minY) - padding;
        int width = (int)MathF.Ceiling(maxX) + padding - left;
        int height = (int)MathF.Ceiling(maxY) + padding - top;
        if (width <= 0 || height <= 0) return GlyphBitmap.Empty;
        if ((long)width * height > Array.MaxLength)
        {
            throw new ArgumentException("The paragraph's bitmap would be " + width + " x " + height + " pixels, more than one .NET array can hold; lay it out in a narrower box or at a smaller size.", nameof(paragraph));
        }

        List<List<Vector2>> polygons = new List<List<Vector2>>();
        foreach (ParagraphGlyph glyph in paragraph.Glyphs)
        {
            GlyphOutline outline = font.GetGlyphOutline(glyph.GlyphId);
            if (outline.Bounds == null) continue;
            float gx = glyph.X - left;
            float gy = glyph.Y - top;
            OutlineFlattener.Flatten(outline.Commands, point => new Vector2(gx + (point.X * scale), gy - (point.Y * scale)), OutlineFlattener.GlyphTolerance, polygons);
        }

        return new GlyphBitmap(width, height, left, top, CoverageFiller.Fill(width, height, polygons));
    }
}
