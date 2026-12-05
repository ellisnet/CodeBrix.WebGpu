using System;
using System.Collections.Generic;
using System.Linq;
using CodeBrix.WebGpu.Graphics.Text;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Paragraph layout (<see cref="Font.LayoutParagraph" />, <see cref="Font.FitParagraph" />, ported from the Rust core
/// crate's paragraph tests with the same font): wrap points, a word longer than the box, the spaces at a break,
/// <c>\n</c>, each alignment's offsets, break-anywhere, the line and height limits and what they cut, shrink to fit,
/// an empty text, a width of zero or NaN, a right-to-left line, missing characters, a no-break space, and that the
/// exact positions and the atlas quads describe the same layout. Expected widths are taken from ShapeText of the same
/// font, so the tests hold the layout to the font's real shaping.
/// </summary>
public class ParagraphTests
{
    private const string Fox = "the quick brown fox jumps over the lazy dog";

    private static Font Roboto => TestFonts.Roboto;

    private static float WidthOf(string text, float size) => Roboto.ShapeText(text, size).Width;

    private static ParagraphOptions InBox(float width) => new ParagraphOptions { Width = width };

    private static List<string> LineTexts(Paragraph paragraph, string text) => paragraph.Lines.Select(line => text.Substring(line.TextStart, line.TextEnd - line.TextStart)).ToList();

    [Fact]
    public void LayoutParagraph_wraps_after_spaces_at_the_last_word_that_fits()
    {
        //Arrange: room for "the quick brown" and a little, not for "the quick brown fox"
        float width = WidthOf("the quick brown", 20f) + 3f;
        WidthOf("the quick brown fox", 20f).Should().BeGreaterThan(width);

        //Act
        Paragraph paragraph = Roboto.LayoutParagraph(Fox, 20f, InBox(width));

        //Assert
        List<string> lines = LineTexts(paragraph, Fox);
        lines[0].Should().Be("the quick brown");
        string.Join(" ", lines).Should().Be(Fox, "every word is laid out once, in order");
        paragraph.Lines.Should().OnlyContain(line => line.Width <= width);
        paragraph.Lines.Take(paragraph.Lines.Count - 1).Should().OnlyContain(line => line.End == LineEnd.Wrapped);
        paragraph.Lines[^1].End.Should().Be(LineEnd.TextEnd);
        paragraph.Lines[0].Width.Should().Be(WidthOf("the quick brown", 20f), "the width is the line's own shaping");
        paragraph.Fits().Should().BeTrue();
        paragraph.Truncated.Should().BeFalse();
        paragraph.TextEnd.Should().Be(Fox.Length);
        for (int index = 0; index < paragraph.Lines.Count; index++)
        {
            ParagraphLine line = paragraph.Lines[index];
            line.Baseline.Should().Be(index * paragraph.LineHeight);
            foreach (ParagraphGlyph glyph in paragraph.LineGlyphs(index).ToArray())
            {
                glyph.Line.Should().Be(index);
                glyph.TextIndex.Should().BeInRange(line.TextStart, line.TextEnd - 1);
            }
        }
    }

    [Fact]
    public void LayoutParagraph_breaks_a_word_wider_than_the_box_inside_itself_as_a_last_resort()
    {
        //Arrange
        const string text = "a Supercalifragilistic word";
        float width = WidthOf("Supercal", 20f) + 0.5f;

        //Act
        Paragraph paragraph = Roboto.LayoutParagraph(text, 20f, InBox(width));

        //Assert
        List<string> lines = LineTexts(paragraph, text);
        lines[0].Should().Be("a", "the long word goes to a line of its own first");
        lines[1].Should().Be("Supercal");
        paragraph.Lines[1].End.Should().Be(LineEnd.WordBroken);
        string.Concat(paragraph.Lines.Select(line => text.Substring(line.TextStart, line.NextStart - line.TextStart))).Should().Be(text, "the lines and the spaces between them are the whole text");
        string.Concat(lines.Skip(1)).Should().StartWith("Supercalifragilistic");
        paragraph.Lines.Should().OnlyContain(line => line.Width <= width + 1e-3f);
        paragraph.Fits().Should().BeFalse("a broken word is not a fit");
    }

    [Fact]
    public void LayoutParagraph_counts_the_spaces_at_a_break_neither_towards_the_width_nor_the_next_line()
    {
        //Arrange: "aaa" fits, "aaa    a" does not
        const string text = "aaa    aaa";
        float width = WidthOf("aaa", 20f) + 1f;

        //Act
        Paragraph paragraph = Roboto.LayoutParagraph(text, 20f, InBox(width));
        Paragraph unwrapped = Roboto.LayoutParagraph("abc   ", 20f);

        //Assert
        LineTexts(paragraph, text).Should().Equal("aaa", "aaa");
        paragraph.Lines[0].Width.Should().Be(WidthOf("aaa", 20f));
        (paragraph.Lines[0].TextEnd, paragraph.Lines[0].NextStart, paragraph.Lines[1].TextStart).Should().Be((3, 7, 7));
        unwrapped.Lines[0].Width.Should().Be(WidthOf("abc", 20f), "spaces at a line's end never count");
    }

    [Fact]
    public void LayoutParagraph_never_wraps_at_a_no_break_space()
    {
        //Arrange: "aaa aaa" with a no-break space is one word; with an ordinary space it is two
        const string text = "x aaa\u00A0aaa";
        float width = WidthOf("aaa\u00A0aaa", 20f) + 1f;

        //Act
        Paragraph paragraph = Roboto.LayoutParagraph(text, 20f, InBox(width));
        Paragraph ordinary = Roboto.LayoutParagraph(text.Replace('\u00A0', ' '), 20f, InBox(width));

        //Assert
        LineTexts(paragraph, text).Should().Equal("x", "aaa\u00A0aaa");
        LineTexts(ordinary, text).Should().Equal("x aaa", "aaa");
    }

    [Fact]
    public void LayoutParagraph_still_breaks_at_a_line_break_and_crlf_is_one_break()
    {
        //Arrange
        const string text = "one\r\ntwo\n\nthree";

        //Act
        Paragraph paragraph = Roboto.LayoutParagraph(text, 20f, InBox(1000f));

        //Assert
        LineTexts(paragraph, text).Should().Equal("one", "two", string.Empty, "three");
        paragraph.Lines.Select(line => line.End).Should().Equal(LineEnd.LineBreak, LineEnd.LineBreak, LineEnd.LineBreak, LineEnd.TextEnd);
        paragraph.Lines[0].NextStart.Should().Be(5);
        paragraph.Height.Should().Be(paragraph.Ascent + paragraph.Descent + (3f * paragraph.LineHeight));
    }

    [Fact]
    public void LayoutParagraph_moves_each_line_by_the_space_left_over_or_half_of_it()
    {
        //Arrange
        const string text = "abc\nlonger line";
        ParagraphOptions Options(TextAlign align) => new ParagraphOptions { Width = 300f, Align = align };

        //Act
        Paragraph left = Roboto.LayoutParagraph(text, 20f, Options(TextAlign.Left));
        Paragraph right = Roboto.LayoutParagraph(text, 20f, Options(TextAlign.Right));
        Paragraph center = Roboto.LayoutParagraph(text, 20f, Options(TextAlign.Center));

        //Assert
        for (int index = 0; index < 2; index++)
        {
            float width = left.Lines[index].Width;
            left.Lines[index].X.Should().Be(0f);
            right.Lines[index].X.Should().Be(300f - width);
            center.Lines[index].X.Should().Be((300f - width) / 2f);
            ParagraphGlyph[] l = left.LineGlyphs(index).ToArray();
            ParagraphGlyph[] r = right.LineGlyphs(index).ToArray();
            ParagraphGlyph[] c = center.LineGlyphs(index).ToArray();
            for (int g = 0; g < l.Length; g++)
            {
                (r[g].X - l[g].X).Should().BeApproximately(right.Lines[index].X, 1e-3f);
                (c[g].X - l[g].X).Should().BeApproximately(center.Lines[index].X, 1e-3f);
            }
        }

        default(TextAlign).Should().Be(TextAlign.Left);
    }

    [Fact]
    public void LayoutParagraph_without_a_width_aligns_lines_within_the_widest()
    {
        //Act
        Paragraph paragraph = Roboto.LayoutParagraph("a\nwide line", 20f, new ParagraphOptions { Align = TextAlign.Right });

        //Assert
        paragraph.BoxWidth.Should().Be(float.PositiveInfinity);
        paragraph.Lines[0].X.Should().Be(paragraph.ContentWidth - paragraph.Lines[0].Width);
        paragraph.Lines[1].X.Should().Be(0f);
    }

    [Fact]
    public void BreakAnywhere_breaks_between_any_two_characters_without_counting_as_a_broken_word()
    {
        //Arrange
        const string text = "abcdefghij";
        float width = WidthOf("abcde", 20f) + 0.5f;

        //Act
        Paragraph anywhere = Roboto.LayoutParagraph(text, 20f, new ParagraphOptions { Width = width, BreakAnywhere = true });

        //Assert
        string.Concat(LineTexts(anywhere, text)).Should().Be(text);
        LineTexts(anywhere, text)[0].Should().StartWith("abcde");
        anywhere.Lines.Take(anywhere.Lines.Count - 1).Should().OnlyContain(line => line.End == LineEnd.Wrapped);
        anywhere.Fits().Should().BeTrue();
    }

    [Fact]
    public void a_line_limit_or_a_height_limit_cuts_the_rest_and_says_where()
    {
        //Arrange
        float width = WidthOf("the quick brown", 20f) + 3f;
        FontMetrics metrics = Roboto.GetMetrics(20f);

        //Act
        Paragraph two = Roboto.LayoutParagraph(Fox, 20f, new ParagraphOptions { Width = width, MaxLines = 2 });
        Paragraph byHeight = Roboto.LayoutParagraph(Fox, 20f, new ParagraphOptions { Width = width, MaxHeight = metrics.Ascent + metrics.Descent + metrics.LineHeight + 0.5f });
        Paragraph none = Roboto.LayoutParagraph(Fox, 20f, new ParagraphOptions { Width = width, MaxHeight = metrics.Ascent });
        Paragraph all = Roboto.LayoutParagraph(Fox, 20f, new ParagraphOptions { Width = width, MaxLines = 99 });

        //Assert
        two.Lines.Count.Should().Be(2);
        two.Truncated.Should().BeTrue();
        two.Fits().Should().BeFalse();
        two.TextEnd.Should().Be(two.Lines[1].TextEnd);
        byHeight.Lines.Should().Equal(two.Lines);
        byHeight.Truncated.Should().BeTrue();
        byHeight.Height.Should().BeLessThanOrEqualTo(metrics.Ascent + metrics.Descent + metrics.LineHeight + 0.5f);
        none.Lines.Should().BeEmpty();
        none.Truncated.Should().BeTrue();
        none.Height.Should().Be(0f);
        none.TextEnd.Should().Be(0);
        all.Truncated.Should().BeFalse();
        all.TextEnd.Should().Be(Fox.Length);
    }

    [Fact]
    public void FitParagraph_finds_the_largest_size_that_fits_between_the_bounds()
    {
        //Arrange
        ParagraphOptions options = new ParagraphOptions { Width = 200f, MaxLines = 2 };

        //Act
        ParagraphFit fit = Roboto.FitParagraph(Fox, 4f, 80f, options);
        Paragraph larger = Roboto.LayoutParagraph(Fox, fit.Size + (1f / 64f), options);
        ParagraphFit roomy = Roboto.FitParagraph("hi", 4f, 30f, options);
        ParagraphFit hopeless = Roboto.FitParagraph(Fox, 40f, 80f, options);

        //Assert
        fit.Fits.Should().BeTrue();
        fit.Paragraph.Fits().Should().BeTrue();
        fit.Size.Should().BeInRange(4f, 80f);
        (fit.Size * 64f).Should().Be(MathF.Round(fit.Size * 64f), "a multiple of 1/64 pixel");
        larger.Fits().Should().BeFalse("1/64 pixel more does not fit");
        fit.Paragraph.Lines.Should().Equal(Roboto.LayoutParagraph(Fox, fit.Size, options).Lines);
        roomy.Fits.Should().BeTrue();
        roomy.Size.Should().Be(30f, "the maximum when it fits");
        hopeless.Fits.Should().BeFalse();
        hopeless.Size.Should().Be(40f, "the minimum, marked, when nothing fits");
        hopeless.Paragraph.Truncated.Should().BeTrue();
    }

    [Fact]
    public void an_empty_text_is_one_empty_line_and_a_bad_size_is_an_empty_paragraph()
    {
        //Act
        Paragraph empty = Roboto.LayoutParagraph(string.Empty, 20f, InBox(100f));
        Paragraph limited = Roboto.LayoutParagraph(string.Empty, 20f, new ParagraphOptions { MaxLines = 0 });
        Paragraph bad = Roboto.LayoutParagraph("text", float.NaN, InBox(100f));

        //Assert
        empty.Lines.Count.Should().Be(1);
        empty.Glyphs.Should().BeEmpty();
        empty.Lines[0].Width.Should().Be(0f);
        empty.Fits().Should().BeTrue();
        empty.Height.Should().Be(empty.Ascent + empty.Descent);
        limited.Lines.Should().BeEmpty();
        limited.Truncated.Should().BeFalse("nothing was cut from an empty text");
        bad.Lines.Should().BeEmpty();
        bad.Size.Should().Be(0f);
    }

    [Fact]
    public void a_width_of_zero_or_nan_puts_one_cluster_on_each_line()
    {
        //Act
        Paragraph zero = Roboto.LayoutParagraph("ab cd", 20f, InBox(0f));
        Paragraph nan = Roboto.LayoutParagraph("ab cd", 20f, InBox(float.NaN));

        //Assert
        LineTexts(zero, "ab cd").Should().Equal("a", "b", "c", "d");
        zero.Lines.Should().Equal(nan.Lines);
        zero.BoxWidth.Should().Be(0f);
        zero.Fits().Should().BeFalse();
    }

    [Fact]
    public void a_right_to_left_line_keeps_its_direction_and_missing_characters_are_reported()
    {
        //Arrange: Roboto has no Hebrew and no CJK
        const string text = "ab שלום\n一x";

        //Act
        Paragraph paragraph = Roboto.LayoutParagraph(text, 20f, InBox(1000f));
        Paragraph hebrew = Roboto.LayoutParagraph("שלום", 20f, InBox(1000f));

        //Assert
        hebrew.Lines[0].RightToLeft.Should().BeTrue();
        paragraph.Lines[0].RightToLeft.Should().BeFalse("a line's direction is its first strong character's");
        paragraph.HasMissingCharacters.Should().BeTrue();
        paragraph.Missing.Single(missing => missing.Character.Value == 0x4E00).TextIndex.Should().Be(text.IndexOf('一'));
        paragraph.Glyphs.Should().Contain(glyph => glyph.IsMissing && glyph.GlyphId == 0);
    }

    [Fact]
    public void ParagraphQuads_and_the_exact_positions_describe_the_same_layout()
    {
        //Arrange
        Paragraph paragraph = Roboto.LayoutParagraph(Fox, 18f, new ParagraphOptions { Width = 180f, Align = TextAlign.Center });
        GlyphAtlas atlas = new GlyphAtlas();

        //Act
        TextQuads quads = atlas.ParagraphQuads(Roboto, paragraph);

        //Assert: every glyph with ink has its quad, in order, on the same line, at the snapped place
        List<ParagraphGlyph> inked = paragraph.Glyphs.Where(glyph => !atlas.Glyph(Roboto, glyph.GlyphId, paragraph.Size).Rect.IsEmpty).ToList();
        quads.Quads.Count.Should().Be(inked.Count);
        for (int index = 0; index < inked.Count; index++)
        {
            GlyphQuad quad = quads.Quads[index];
            ParagraphGlyph glyph = inked[index];
            AtlasGlyph placed = atlas.Glyph(Roboto, glyph.GlyphId, paragraph.Size);
            ParagraphLine line = paragraph.Lines[glyph.Line];
            (quad.GlyphId, quad.TextIndex, quad.Line).Should().Be((glyph.GlyphId, glyph.TextIndex, glyph.Line));
            (quad.X - placed.Left).Should().Be(MathF.Round(glyph.X, MidpointRounding.AwayFromZero));
            (quad.Y - placed.Top).Should().Be(MathF.Round(line.Baseline, MidpointRounding.AwayFromZero) + MathF.Round(glyph.Y - line.Baseline, MidpointRounding.AwayFromZero));
            Math.Abs(quad.X - placed.Left - glyph.X).Should().BeLessThanOrEqualTo(0.5f);
        }

        quads.Lines.Count.Should().Be(paragraph.Lines.Count);
        for (int index = 0; index < quads.Lines.Count; index++)
        {
            (quads.Lines[index].TextStart, quads.Lines[index].TextEnd, quads.Lines[index].Width).Should().Be((paragraph.Lines[index].TextStart, paragraph.Lines[index].TextEnd, paragraph.Lines[index].Width));
        }

        quads.Metrics.LineCount.Should().Be(paragraph.Lines.Count);
    }
}
