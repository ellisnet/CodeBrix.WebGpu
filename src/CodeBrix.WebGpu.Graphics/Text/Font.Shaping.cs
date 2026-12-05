using System;
using System.Collections.Generic;
using System.Text;
using ImagingColorFontSupport = CodeBrix.Imaging.Fonts.ColorFontSupport;
using ImagingHintingMode = CodeBrix.Imaging.Fonts.HintingMode;
using ImagingKerningMode = CodeBrix.Imaging.Fonts.KerningMode;
using ImagingShapedGlyph = CodeBrix.Imaging.Fonts.ShapedGlyph;
using ImagingTextOptions = CodeBrix.Imaging.Fonts.TextOptions;
using ImagingTextShaper = CodeBrix.Imaging.Fonts.TextShaper;

namespace CodeBrix.WebGpu.Graphics.Text;

public sealed partial class Font
{
    /// <summary>
    /// Shapes ONE LINE of <paramref name="text" /> at an em size in pixels through CodeBrix.Imaging's shaper: kerning
    /// unless switched off, ligatures, contextual forms and marks. A line whose first strong character is
    /// right-to-left comes out right to left (<see cref="ShapedText.RightToLeft" />), its glyphs in drawing order.
    /// Split lines first (<see cref="MeasureText" />, the atlas and paragraphs do): a line break inside the text does
    /// not start a new line here.
    /// </summary>
    /// <remarks>
    /// A character the font lacks becomes glyph 0 (<c>.notdef</c>) with a sensible advance (the <c>.notdef</c> glyph's
    /// own, else the space's, else half an em) and is listed in <see cref="ShapedText.Missing" />. Default-ignorable
    /// characters (zero-width joiners, variation selectors, the soft hyphen...) are invisible and take no room. A size
    /// that is not a positive number gives an empty result.
    /// </remarks>
    /// <param name="text">The line.</param>
    /// <param name="size">The em size in pixels.</param>
    /// <param name="options">The shaping options, or null for the defaults.</param>
    /// <returns>The shaped line.</returns>
    public ShapedText ShapeText(string text, float size, ShapingOptions options = null)
    {
        bool validSize = float.IsFinite(size) && size > 0f;
        if (string.IsNullOrEmpty(text) || !validSize) return ShapedText.Empty(validSize ? size : 0f);
        options ??= new ShapingOptions();
        float scale = size / UnitsPerEm;
        ImagingTextOptions imaging = new ImagingTextOptions(At(size))
        {
            Dpi = 72f,
            KerningMode = options.Kerning ? ImagingKerningMode.Normal : ImagingKerningMode.None,
            ColorFontSupport = ImagingColorFontSupport.None,
            HintingMode = ImagingHintingMode.None,
        };
        IReadOnlyList<ImagingShapedGlyph> shaped;
        try
        {
            shaped = ImagingTextShaper.ShapeText(text, imaging);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            return ShapedText.Empty(size);
        }

        int[] clusters = TextCharacters.ClusterStarts(text);
        float missingAdvance = MissingAdvanceUnits() * scale;
        List<(int Glyph, float Offset, float Y, float Advance, int Index, bool Missing)> raw = new List<(int, float, float, float, int, bool)>(shaped.Count);
        float imagingPen = 0f;
        int lastLine = -1;
        int lastIndex = -1;
        foreach (ImagingShapedGlyph glyph in shaped)
        {
            if (TextCharacters.IsDefaultIgnorable(glyph.CodePoint.Value)) continue;
            int index = glyph.StringIndex >= 0 && glyph.StringIndex < clusters.Length ? clusters[glyph.StringIndex] : Math.Max(glyph.StringIndex, 0);
            bool newCluster = index != lastIndex;

            // CodeBrix.Imaging gives each glyph's place (pen plus GPOS placement); the pen is counted here from the
            // advances, so the glyph's own offset is its place minus Imaging's pen. A new cluster that moves the pen
            // starts on the pen (Imaging's pen jumps at tab stops and line breaks, which this one does not).
            float offset;
            if (glyph.LineIndex != lastLine || (newCluster && glyph.AdvanceX > 0f))
            {
                imagingPen = glyph.X;
                offset = 0f;
            }
            else
            {
                offset = glyph.X - imagingPen;
            }

            float advance = glyph.IsNotDef ? missingAdvance : glyph.AdvanceX;
            raw.Add((glyph.GlyphId, offset, glyph.Y - glyph.BaselineY, advance, index, glyph.IsNotDef));
            imagingPen += glyph.AdvanceX;
            lastLine = glyph.LineIndex;
            lastIndex = index;
        }

        float spacing = float.IsFinite(options.LetterSpacing) ? options.LetterSpacing : 0f;
        ShapedGlyph[] glyphs = new ShapedGlyph[raw.Count];
        float pen = 0f;
        for (int i = 0; i < raw.Count; i++)
        {
            (int id, float offset, float y, float advance, int index, bool missing) = raw[i];
            if (i + 1 >= raw.Count || raw[i + 1].Index != index) advance += spacing;
            glyphs[i] = new ShapedGlyph(id, pen + offset, y, advance, index, missing);
            pen += advance;
        }

        return new ShapedText(size, glyphs, pen, TextCharacters.FirstStrongIsRightToLeft(text), MissingInClusters(text, glyphs));
    }

    /// <summary>
    /// Measures <paramref name="text" /> at an em size in pixels: each line's advance width (shaped, with the options'
    /// kerning and letter spacing), the widest, and the vertical metrics. The width is the pen's advance, not the ink:
    /// a trailing space counts, a glyph's overhang does not. Lines break at <c>\n</c> only (a <c>\r</c> before it is
    /// dropped).
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="size">The em size in pixels.</param>
    /// <param name="options">The shaping options, or null for the defaults.</param>
    /// <returns>The metrics.</returns>
    public TextMetrics MeasureText(string text, float size, ShapingOptions options = null)
    {
        FontMetrics metrics = GetMetrics(size);
        List<(int Start, string Line)> lines = TextCharacters.SplitLines(text);
        float[] widths = new float[lines.Count];
        for (int index = 0; index < widths.Length; index++) widths[index] = ShapeText(lines[index].Line, metrics.Size, options).Width;
        return CreateMetrics(metrics, widths, MaxOf(widths));
    }

    /// <summary>Text metrics from font metrics and line widths.</summary>
    /// <param name="metrics">The font metrics.</param>
    /// <param name="widths">The line widths.</param>
    /// <param name="width">The widest.</param>
    /// <returns>The text metrics.</returns>
    internal static TextMetrics CreateMetrics(FontMetrics metrics, float[] widths, float width) =>
        new TextMetrics(metrics.Size, width, metrics.Ascent + metrics.Descent + (Math.Max(widths.Length - 1, 0) * metrics.LineHeight), metrics.Ascent, metrics.Descent, metrics.LineGap, metrics.LineHeight, widths);

    /// <summary>The largest value, 0 for none.</summary>
    /// <param name="values">The values.</param>
    /// <returns>The largest.</returns>
    internal static float MaxOf(float[] values)
    {
        float max = 0f;
        foreach (float value in values) max = Math.Max(max, value);
        return max;
    }

    /// <summary>
    /// The characters the font lacks in the clusters shaped to glyph 0, in text order: those the character map does
    /// not hold (the cluster's first character when it holds them all).
    /// </summary>
    private MissingCharacter[] MissingInClusters(string text, ShapedGlyph[] glyphs)
    {
        SortedSet<int> starts = new SortedSet<int>();
        SortedSet<int> missingStarts = new SortedSet<int>();
        foreach (ShapedGlyph glyph in glyphs)
        {
            starts.Add(glyph.TextIndex);
            if (glyph.IsMissing) missingStarts.Add(glyph.TextIndex);
        }

        if (missingStarts.Count == 0) return Array.Empty<MissingCharacter>();
        List<MissingCharacter> missing = new List<MissingCharacter>();
        foreach (int start in missingStarts)
        {
            int end = text.Length;
            foreach (int next in starts.GetViewBetween(start, int.MaxValue))
            {
                if (next > start)
                {
                    end = next;
                    break;
                }
            }

            int before = missing.Count;
            for (int index = start; index < end && index < text.Length;)
            {
                Rune rune = RuneAt(text, index, out int length);
                if (!HasChar(rune) && !TextCharacters.IsDefaultIgnorable(rune.Value)) missing.Add(new MissingCharacter(index, rune));
                index += length;
            }

            if (missing.Count == before && start < text.Length) missing.Add(new MissingCharacter(start, RuneAt(text, start, out _)));
        }

        return missing.ToArray();
    }
}
