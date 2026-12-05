using System;
using System.Collections.Generic;
using System.Text;

namespace CodeBrix.WebGpu.Graphics.Text;

public sealed partial class Font
{
    /// <summary>
    /// Lays out <paramref name="text" /> at an em size in pixels as a PARAGRAPH: lines break at <c>\n</c> and WRAP so
    /// that none is wider than <see cref="ParagraphOptions.Width" /> - after a run of spaces (or, with BreakAnywhere,
    /// between any two clusters); a word wider than the box alone is broken inside itself as a last resort
    /// (<see cref="LineEnd.WordBroken" />; every line holds at least one cluster). A no-break space (U+00A0) never
    /// wraps. Widths are measured with the font's real shaping: each line is shaped on its own, and the widths and
    /// places of the result are those of that shaping. Spaces at the end of a line never count towards its width or
    /// alignment, and a wrapped line's next line starts after them. There is no hyphenation.
    /// </summary>
    /// <remarks>
    /// Each line is aligned in the box (<see cref="TextAlign" />). A right-to-left line is laid out as
    /// <see cref="ShapeText" /> lays it out. Characters the font lacks become its <c>.notdef</c> glyph and are reported
    /// (<see cref="Paragraph.Missing" />). With MaxLines or MaxHeight, the lines that fit are laid out and the rest is
    /// cut (<see cref="Paragraph.Truncated" />, <see cref="Paragraph.TextEnd" />). An empty text gives one empty line. A
    /// size that is not a positive number gives an empty paragraph. Lay out once while the text, size and box stay the
    /// same.
    /// </remarks>
    /// <param name="text">The text.</param>
    /// <param name="size">The em size in pixels.</param>
    /// <param name="options">The box, alignment, limits and shaping, or null for the defaults (no wrapping).</param>
    /// <returns>The paragraph.</returns>
    public Paragraph LayoutParagraph(string text, float size, ParagraphOptions options = null)
    {
        text ??= string.Empty;
        options ??= new ParagraphOptions();
        ShapingOptions shaping = options.Shaping ?? new ShapingOptions();
        if (!float.IsFinite(size) || size <= 0f) return Paragraph.Empty();
        FontMetrics metrics = GetMetrics(size);
        float boxWidth = float.IsNaN(options.Width) || options.Width <= 0f ? 0f : options.Width;
        int maxLines = LineLimit(metrics, options);
        List<(int TextStart, int TextEnd, int NextStart, ShapedText Shaped, LineEnd End)> lines = new List<(int, int, int, ShapedText, LineEnd)>();
        bool truncated = false;
        foreach ((int start, string hard) in TextCharacters.SplitLines(text))
        {
            List<Piece> pieces = WrapHardLine(hard, size, boxWidth, options.BreakAnywhere, shaping);
            for (int index = 0; index < pieces.Count; index++)
            {
                if (lines.Count >= maxLines)
                {
                    truncated = true;
                    break;
                }

                Piece piece = pieces[index];
                bool last = index + 1 >= pieces.Count;
                LineEnd end = !last ? piece.End : start + hard.Length < text.Length ? LineEnd.LineBreak : LineEnd.TextEnd;
                int nextStart = !last ? start + piece.Next : Math.Min(start + hard.Length + 1, text.Length);
                if (end == LineEnd.LineBreak) nextStart = NextAfterBreak(text, start + hard.Length);
                lines.Add((start + piece.Start, start + piece.ContentEnd, nextStart, piece.Shaped, end));
            }

            if (truncated) break;
        }

        if (truncated && lines.Count == 0 && text.Length == 0) truncated = false;
        return Assemble(text, size, boxWidth, metrics, options.Align, lines, truncated);
    }

    /// <summary>
    /// The largest size between <paramref name="minSize" /> and <paramref name="maxSize" /> at which the whole of
    /// <paramref name="text" /> fits the box of <paramref name="options" /> (<see cref="Paragraph.Fits" />: its width,
    /// and its MaxLines / MaxHeight), found by halving to 1/64 pixel, with the paragraph laid out at it. When it does
    /// not fit even at <paramref name="minSize" />, the result is laid out at the minimum with Fits false. Sizes that are
    /// not positive numbers, or a minimum above the maximum, give the minimum's layout (or an empty one). Assumes that a
    /// text that fits at a size fits at every smaller one (true but for rare kerning effects at the edge of a break).
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="minSize">The smallest size, pixels.</param>
    /// <param name="maxSize">The largest size, pixels.</param>
    /// <param name="options">The box, alignment, limits and shaping, or null for the defaults.</param>
    /// <returns>The size and the paragraph.</returns>
    public ParagraphFit FitParagraph(string text, float minSize, float maxSize, ParagraphOptions options = null)
    {
        float lowKey = MathF.Ceiling(minSize * 64f);
        float highKey = MathF.Floor(maxSize * 64f);
        if (!float.IsFinite(lowKey) || !float.IsFinite(highKey) || lowKey <= 0f || highKey < lowKey)
        {
            Paragraph paragraph = LayoutParagraph(text, minSize, options);
            return new ParagraphFit(paragraph.Size, paragraph.Size > 0f && paragraph.Fits(), paragraph);
        }

        long low = (long)lowKey;
        long high = (long)highKey;
        Paragraph top = LayoutParagraph(text, high / 64f, options);
        if (top.Fits()) return new ParagraphFit(top.Size, true, top);
        Paragraph bottom = LayoutParagraph(text, low / 64f, options);
        if (!bottom.Fits()) return new ParagraphFit(bottom.Size, false, bottom);
        Paragraph best = bottom;

        // low fits, high does not.
        while (high - low > 1)
        {
            long middle = low + ((high - low) / 2);
            Paragraph paragraph = LayoutParagraph(text, middle / 64f, options);
            if (paragraph.Fits())
            {
                low = middle;
                best = paragraph;
            }
            else
            {
                high = middle;
            }
        }

        return new ParagraphFit(best.Size, true, best);
    }

    /// <summary>How many lines may be laid out: the line limit and the height limit, whichever is smaller.</summary>
    private static int LineLimit(FontMetrics metrics, ParagraphOptions options)
    {
        int limit = options.MaxLines.HasValue ? Math.Max(options.MaxLines.Value, 0) : int.MaxValue;
        if (options.MaxHeight.HasValue)
        {
            float height = options.MaxHeight.Value;
            if (float.IsNaN(height) || height < 0f) height = 0f;
            float first = metrics.Ascent + metrics.Descent;
            int byHeight;
            if (height + Paragraph.WidthTolerance < first) byHeight = 0;
            else if (metrics.LineHeight > 0f && float.IsFinite(height)) byHeight = (int)Math.Min(1d + Math.Max(Math.Floor((height - first + Paragraph.WidthTolerance) / metrics.LineHeight), 0d), int.MaxValue);
            else byHeight = int.MaxValue;
            limit = Math.Min(limit, byHeight);
        }

        return limit;
    }

    /// <summary>Where the text after a <c>\n</c> at <paramref name="at" /> (the line's end, before any <c>\r</c> was dropped) starts.</summary>
    private static int NextAfterBreak(string text, int at)
    {
        int index = at;
        if (index < text.Length && text[index] == '\r') index++;
        if (index < text.Length && text[index] == '\n') index++;
        return Math.Min(index, text.Length);
    }

    /// <summary>The end of <c>text[start..end]</c> without the break spaces at its end.</summary>
    private static int TrimEndSpaces(string text, int start, int end)
    {
        int contentEnd = end;
        while (contentEnd > start)
        {
            int previous = contentEnd - 1;
            if (previous > start && char.IsLowSurrogate(text[previous]) && char.IsHighSurrogate(text[previous - 1])) previous--;
            Rune rune = RuneAt(text, previous, out _);
            if (!TextCharacters.IsBreakSpace(rune)) break;
            contentEnd = previous;
        }

        return contentEnd;
    }

    /// <summary>True when the boundary <paramref name="at" /> ends a run of break spaces (the character before it is one and the one at it is not).</summary>
    private static bool EndsSpaceRun(string line, int at)
    {
        if (at <= 0) return false;
        int previous = at - 1;
        if (previous > 0 && char.IsLowSurrogate(line[previous]) && char.IsHighSurrogate(line[previous - 1])) previous--;
        bool before = TextCharacters.IsBreakSpace(RuneAt(line, previous, out _));
        bool after = at < line.Length && TextCharacters.IsBreakSpace(RuneAt(line, at, out _));
        return before && !after;
    }

    /// <summary>Wraps one hard line (no <c>\n</c> in it) into pieces no wider than <paramref name="width" />.</summary>
    private List<Piece> WrapHardLine(string line, float size, float width, bool breakAnywhere, ShapingOptions shaping)
    {
        ShapedText whole = ShapeText(line, size, shaping);
        if (line.Length == 0 || !float.IsFinite(width))
        {
            int contentEnd = line.Length == 0 ? 0 : TrimEndSpaces(line, 0, line.Length);
            ShapedText shaped = contentEnd == line.Length ? whole : ShapeText(line.Substring(0, contentEnd), size, shaping);
            return new List<Piece> { new Piece(0, contentEnd, line.Length, shaped, LineEnd.TextEnd) };
        }

        // Cluster starts (in text order) and each cluster's advance, from the whole line's shaping.
        List<(int Index, float Advance)> byCluster = new List<(int, float)>(whole.Glyphs.Count);
        foreach (ShapedGlyph glyph in whole.Glyphs) byCluster.Add((glyph.TextIndex, glyph.Advance));
        byCluster.Sort((a, b) => a.Index.CompareTo(b.Index));
        List<(int Index, float Advance)> clusters = new List<(int, float)>(byCluster.Count + 1);
        foreach ((int index, float advance) in byCluster)
        {
            if (clusters.Count > 0 && clusters[^1].Index == index) clusters[^1] = (index, clusters[^1].Advance + advance);
            else clusters.Add((index, advance));
        }

        if (clusters.Count == 0 || clusters[0].Index != 0) clusters.Insert(0, (0, 0f));
        List<int> boundaries = new List<int>(clusters.Count);
        for (int k = 1; k < clusters.Count; k++) boundaries.Add(clusters[k].Index);
        boundaries.Add(line.Length);
        float[] prefix = new float[clusters.Count + 1];
        for (int k = 0; k < clusters.Count; k++) prefix[k + 1] = prefix[k] + clusters[k].Advance;
        int ClusterAt(int index)
        {
            int low = 0;
            int high = clusters.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (clusters[middle].Index < index) low = middle + 1;
                else high = middle;
            }

            return low;
        }

        List<Piece> pieces = new List<Piece>();
        int start = 0;
        while (start < line.Length)
        {
            // Break opportunities after start: the end of a run of spaces, every cluster boundary with BreakAnywhere,
            // and the line's end.
            List<int> opportunities = new List<int>();
            foreach (int boundary in boundaries)
            {
                if (boundary > start && (boundary == line.Length || breakAnywhere || EndsSpaceRun(line, boundary))) opportunities.Add(boundary);
            }

            int pieceStart = start;
            (int ContentEnd, ShapedText Shaped)? Fits(int end)
            {
                int contentEnd = TrimEndSpaces(line, pieceStart, end);
                ShapedText shaped = ShapeText(line.Substring(pieceStart, contentEnd - pieceStart), size, shaping);
                return shaped.Width <= width + Paragraph.WidthTolerance ? (contentEnd, shaped) : null;
            }

            // Estimate with the whole line's advances, then check with real shaping both ways.
            float baseWidth = prefix[ClusterAt(start)];
            int k = 0;
            while (k < opportunities.Count)
            {
                int contentEnd = TrimEndSpaces(line, start, opportunities[k]);
                if (prefix[ClusterAt(contentEnd)] - baseWidth > width + Paragraph.WidthTolerance) break;
                k++;
            }

            (int End, int ContentEnd, ShapedText Shaped)? chosen = null;
            if (k > 0)
            {
                k--;
                while (true)
                {
                    (int ContentEnd, ShapedText Shaped)? fit = Fits(opportunities[k]);
                    if (fit.HasValue)
                    {
                        chosen = (opportunities[k], fit.Value.ContentEnd, fit.Value.Shaped);

                        // A later opportunity may fit too (kerning across the break): take the last.
                        while (k + 1 < opportunities.Count)
                        {
                            (int ContentEnd, ShapedText Shaped)? later = Fits(opportunities[k + 1]);
                            if (!later.HasValue) break;
                            k++;
                            chosen = (opportunities[k], later.Value.ContentEnd, later.Value.Shaped);
                        }

                        break;
                    }

                    if (k == 0) break;
                    k--;
                }
            }
            else if (opportunities.Count > 0)
            {
                (int ContentEnd, ShapedText Shaped)? fit = Fits(opportunities[0]);
                if (fit.HasValue) chosen = (opportunities[0], fit.Value.ContentEnd, fit.Value.Shaped);
            }

            int pieceEnd;
            int pieceContentEnd;
            ShapedText pieceShaped;
            LineEnd kind;
            if (chosen.HasValue)
            {
                (pieceEnd, pieceContentEnd, pieceShaped) = chosen.Value;
                kind = pieceEnd == line.Length ? LineEnd.TextEnd : LineEnd.Wrapped;
            }
            else
            {
                // The last resort: break inside the word, after as many clusters as fit (at least one).
                int first = line.Length;
                foreach (int boundary in boundaries)
                {
                    if (boundary > start)
                    {
                        first = boundary;
                        break;
                    }
                }

                int end = first;
                ShapedText best = ShapeText(line.Substring(start, end - start), size, shaping);
                foreach (int boundary in boundaries)
                {
                    if (boundary <= first) continue;
                    ShapedText shaped = ShapeText(line.Substring(start, boundary - start), size, shaping);
                    if (shaped.Width > width + Paragraph.WidthTolerance) break;
                    end = boundary;
                    best = shaped;
                }

                pieceEnd = end;
                pieceContentEnd = end;
                pieceShaped = best;
                kind = end == line.Length ? LineEnd.TextEnd : breakAnywhere ? LineEnd.Wrapped : LineEnd.WordBroken;
            }

            // The next line starts after the spaces at the break.
            int next = pieceEnd;
            while (next < line.Length)
            {
                Rune rune = RuneAt(line, next, out int length);
                if (!TextCharacters.IsBreakSpace(rune)) break;
                next += length;
            }

            pieces.Add(new Piece(start, pieceContentEnd, next, pieceShaped, kind));
            start = next;
        }

        if (pieces.Count == 0) pieces.Add(new Piece(0, 0, line.Length, ShapeText(string.Empty, size, shaping), LineEnd.TextEnd));
        return pieces;
    }

    /// <summary>Aligns the lines and gathers the paragraph.</summary>
    private static Paragraph Assemble(string text, float size, float boxWidth, FontMetrics metrics, TextAlign align, List<(int TextStart, int TextEnd, int NextStart, ShapedText Shaped, LineEnd End)> lines, bool truncated)
    {
        float contentWidth = 0f;
        foreach ((_, _, _, ShapedText shaped, _) in lines) contentWidth = Math.Max(contentWidth, shaped.Width);
        float room = float.IsFinite(boxWidth) ? boxWidth : contentWidth;
        List<ParagraphGlyph> glyphs = new List<ParagraphGlyph>();
        List<MissingCharacter> missing = new List<MissingCharacter>();
        ParagraphLine[] laid = new ParagraphLine[lines.Count];
        for (int index = 0; index < lines.Count; index++)
        {
            (int textStart, int textEnd, int nextStart, ShapedText shaped, LineEnd end) = lines[index];
            float spare = Math.Max(room - shaped.Width, 0f);
            float x = align switch
            {
                TextAlign.Right => spare,
                TextAlign.Center => spare / 2f,
                _ => 0f,
            };
            float baseline = index * metrics.LineHeight;
            int firstGlyph = glyphs.Count;
            foreach (ShapedGlyph g in shaped.Glyphs) glyphs.Add(new ParagraphGlyph(g.GlyphId, x + g.X, baseline + g.Y, g.Advance, textStart + g.TextIndex, index, g.IsMissing));
            foreach (MissingCharacter m in shaped.Missing) missing.Add(new MissingCharacter(textStart + m.TextIndex, m.Character));
            laid[index] = new ParagraphLine(textStart, textEnd, nextStart, shaped.Width, x, baseline, firstGlyph, glyphs.Count - firstGlyph, shaped.RightToLeft, end);
        }

        float height = laid.Length == 0 ? 0f : metrics.Ascent + metrics.Descent + ((laid.Length - 1) * metrics.LineHeight);
        int textEndAll = truncated ? (laid.Length == 0 ? 0 : laid[^1].TextEnd) : text.Length;
        return new Paragraph(size, boxWidth, align, glyphs.ToArray(), laid, contentWidth, height, metrics.Ascent, metrics.Descent, metrics.LineHeight, truncated, textEndAll, missing.ToArray());
    }

    /// <summary>One wrapped piece of a hard line (indices in the hard line).</summary>
    private readonly record struct Piece(int Start, int ContentEnd, int Next, ShapedText Shaped, LineEnd End);
}
