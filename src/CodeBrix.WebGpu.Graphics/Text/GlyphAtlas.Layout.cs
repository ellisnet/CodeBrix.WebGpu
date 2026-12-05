using System;
using System.Collections.Generic;

namespace CodeBrix.WebGpu.Graphics.Text;

public sealed partial class GlyphAtlas
{
    /// <summary>
    /// Lays out <paramref name="text" /> in <paramref name="font" /> at an em size in pixels: every line (lines break at
    /// <c>\n</c>) shaped with the options, every glyph with ink taken from the atlas - rasterised and placed the first
    /// time - and placed by THE SUBPIXEL POLICY: each line's baseline is rounded to a whole pixel, and each glyph's pen
    /// position to a whole pixel (SubpixelPositions 1, the default) or to the nearest of 2, 3 or 4 horizontal steps,
    /// each step rasterised as a glyph of its own. Vertical positions are never subpixel. So text is crisp when its
    /// origin lands on a whole pixel and it is drawn at the size it was laid out at, unscaled and unrotated.
    /// Characters the font lacks are drawn as its <c>.notdef</c> glyph and listed in <see cref="TextQuads.Missing" />.
    /// </summary>
    /// <remarks>
    /// The atlas may have changed (new glyphs, or grown): upload it before drawing the quads (<see cref="TakeDirty" />,
    /// <see cref="UploadTo" />). Laying out is shaping plus a lookup per glyph: keep the result while the text and size
    /// stay the same rather than laying it out every frame.
    /// </remarks>
    /// <param name="font">The font.</param>
    /// <param name="text">The text.</param>
    /// <param name="size">The em size in pixels (taken to the nearest 1/64 pixel).</param>
    /// <param name="options">The shaping options, or null for the defaults.</param>
    /// <returns>The quads, lines, metrics and missing characters.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="font" /> is null.</exception>
    /// <exception cref="GlyphAtlasException">The size cannot be drawn, or the atlas is full at its largest size (<see cref="Clear" /> it and lay out again - every text drawn from it must then be laid out again too).</exception>
    public TextQuads LayoutText(Font font, string text, float size, ShapingOptions options = null)
    {
        ArgumentNullException.ThrowIfNull(font);
        int? key = SizeKey(size);
        if (!key.HasValue) throw GlyphAtlasException.InvalidSize(size);
        size = key.Value / 64f;
        FontMetrics metrics = font.GetMetrics(size);
        int steps = this.options.SubpixelPositions;
        List<GlyphQuad> quads = new List<GlyphQuad>();
        List<TextLine> lines = new List<TextLine>();
        List<MissingCharacter> missing = new List<MissingCharacter>();
        List<(int Start, string Line)> split = TextCharacters.SplitLines(text);
        float[] widths = new float[split.Count];
        for (int index = 0; index < split.Count; index++)
        {
            (int start, string lineText) = split[index];
            ShapedText shaped = font.ShapeText(lineText, size, options);
            float baseline = RoundHalfAway(index * metrics.LineHeight);
            int firstQuad = quads.Count;
            foreach (ShapedGlyph glyph in shaped.Glyphs)
            {
                (float whole, int step) = Snap(glyph.X, steps);
                AtlasGlyph placed = GlyphAtStep(font, glyph.GlyphId, size, step);
                if (placed.Rect.IsEmpty) continue;
                quads.Add(new GlyphQuad(placed.Rect, whole + placed.Left, baseline + RoundHalfAway(glyph.Y) + placed.Top, placed.Rect.Width, placed.Rect.Height, glyph.GlyphId, start + glyph.TextIndex, index, glyph.IsMissing));
            }

            foreach (MissingCharacter m in shaped.Missing) missing.Add(new MissingCharacter(start + m.TextIndex, m.Character));
            lines.Add(new TextLine(start, start + lineText.Length, shaped.Width, baseline, firstQuad, quads.Count - firstQuad, shaped.RightToLeft));
            widths[index] = shaped.Width;
        }

        return new TextQuads(size, quads.ToArray(), lines.ToArray(), Font.CreateMetrics(metrics, widths, Font.MaxOf(widths)), missing.ToArray());
    }

    /// <summary>
    /// The quads that draw a laid-out <see cref="Paragraph" /> through this atlas, by THE SUBPIXEL POLICY (each line's
    /// baseline rounded to a whole pixel, each glyph's pen to a whole pixel or a subpixel step, as
    /// <see cref="LayoutText" /> does). The quads are from the paragraph's origin (the box's left edge, the first
    /// baseline), alignment included; each <see cref="TextLine" /> holds its line's width and rounded baseline. Glyphs
    /// without ink (spaces) have no quad. The same errors and upload rules as <see cref="LayoutText" />.
    /// </summary>
    /// <param name="font">The font the paragraph was laid out in.</param>
    /// <param name="paragraph">The paragraph.</param>
    /// <returns>The quads.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="font" /> or <paramref name="paragraph" /> is null.</exception>
    /// <exception cref="GlyphAtlasException">The size cannot be drawn, or the atlas is full.</exception>
    public TextQuads ParagraphQuads(Font font, Paragraph paragraph)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(paragraph);
        float size = paragraph.Size;
        int steps = options.SubpixelPositions;
        List<GlyphQuad> quads = new List<GlyphQuad>();
        TextLine[] lines = new TextLine[paragraph.Lines.Count];
        float[] widths = new float[paragraph.Lines.Count];
        for (int index = 0; index < paragraph.Lines.Count; index++)
        {
            ParagraphLine line = paragraph.Lines[index];
            float baseline = RoundHalfAway(line.Baseline);
            int firstQuad = quads.Count;
            for (int g = line.FirstGlyph; g < line.FirstGlyph + line.GlyphCount; g++)
            {
                ParagraphGlyph glyph = paragraph.Glyphs[g];
                (float whole, int step) = Snap(glyph.X, steps);
                AtlasGlyph placed = GlyphAtStep(font, glyph.GlyphId, size, step);
                if (placed.Rect.IsEmpty) continue;
                quads.Add(new GlyphQuad(placed.Rect, whole + placed.Left, baseline + RoundHalfAway(glyph.Y - line.Baseline) + placed.Top, placed.Rect.Width, placed.Rect.Height, glyph.GlyphId, glyph.TextIndex, index, glyph.IsMissing));
            }

            lines[index] = new TextLine(line.TextStart, line.TextEnd, line.Width, baseline, firstQuad, quads.Count - firstQuad, line.RightToLeft);
            widths[index] = line.Width;
        }

        FontMetrics metrics = font.GetMetrics(size);
        TextMetrics textMetrics = new TextMetrics(size, paragraph.ContentWidth, paragraph.Height, paragraph.Ascent, paragraph.Descent, metrics.LineGap, paragraph.LineHeight, widths);
        MissingCharacter[] missing = new MissingCharacter[paragraph.Missing.Count];
        for (int index = 0; index < missing.Length; index++) missing[index] = paragraph.Missing[index];
        return new TextQuads(size, quads.ToArray(), lines, textMetrics, missing);
    }

    /// <summary>A pen position snapped by the subpixel policy: the whole pixel and the step (0 to steps - 1).</summary>
    /// <param name="pen">The pen position, pixels.</param>
    /// <param name="steps">The subpixel steps per pixel.</param>
    /// <returns>The whole pixel and the step.</returns>
    internal static (float Whole, int Step) Snap(float pen, int steps)
    {
        float whole = MathF.Floor(pen);
        int step = (int)RoundHalfAway((pen - whole) * steps);
        if (step >= steps)
        {
            whole += 1f;
            step = 0;
        }

        return (whole, step);
    }

    /// <summary>Rounds half away from zero (as Rust's <c>f32::round</c>).</summary>
    /// <param name="value">The value.</param>
    /// <returns>The rounded value.</returns>
    internal static float RoundHalfAway(float value) => MathF.Round(value, MidpointRounding.AwayFromZero);
}
