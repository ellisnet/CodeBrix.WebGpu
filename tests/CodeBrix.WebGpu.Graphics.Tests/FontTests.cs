using System;
using System.IO;
using System.Linq;
using System.Text;
using CodeBrix.WebGpu.Graphics.Text;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Fonts from bytes (ported from the Rust core crate's text tests, with the same two fonts): refusals, facts and
/// metrics, the character map and missing characters, shaping (kerning on and off, a ligature as one cluster, UTF-16
/// indices, letter spacing, a right-to-left line, the <c>.notdef</c> glyph and its advance), measuring several lines
/// and glyph outlines. Text indices are UTF-16 here (UTF-8 bytes in Rust).
/// </summary>
public class FontTests
{
    private static Font Roboto => TestFonts.Roboto;

    private static Font OpenSans => TestFonts.OpenSans;

    [Fact]
    public void FromBytes_refuses_bytes_that_are_not_a_font_with_what_to_pass()
    {
        //Act
        Action empty = () => Font.FromBytes(Array.Empty<byte>());
        Action junk = () => Font.FromBytes(Encoding.ASCII.GetBytes("not a font at all"));
        Action face = () => Font.FromCollection(TestFonts.RobotoBytes(), 1);

        //Assert
        empty.Should().Throw<ArgumentException>().WithMessage("*it is empty*TrueType or OpenType*");
        junk.Should().Throw<InvalidDataException>().WithMessage("*could not be read as a font*");
        face.Should().Throw<InvalidDataException>().WithMessage("*face 1*");
    }

    [Fact]
    public void a_font_has_its_family_name_metrics_and_an_identity_of_its_own()
    {
        //Act
        FontMetrics metrics = Roboto.GetMetrics(2048f);
        FontMetrics small = Roboto.GetMetrics(20.48f);
        Font again = Font.FromBytes(TestFonts.RobotoBytes());

        //Assert
        Roboto.FamilyName.Should().Be("Roboto");
        OpenSans.FamilyName.Should().Be("Open Sans");
        Roboto.UnitsPerEm.Should().Be(2048f);
        Roboto.GlyphCount.Should().BeGreaterThan(1000);
        again.Id.Should().NotBe(Roboto.Id, "a font read again is another font");
        (metrics.Ascent, metrics.Descent, metrics.LineGap, metrics.LineHeight).Should().Be((1900f, 500f, 0f, 2400f));
        (metrics.CapHeight, metrics.XHeight).Should().Be((1456f, 1082f));
        small.Ascent.Should().BeApproximately(19f, 1e-4f);
        small.LineHeight.Should().BeApproximately(24f, 1e-4f);
        Roboto.GetMetrics(-1f).LineHeight.Should().Be(0f);
        Roboto.ToString().Should().Contain("'Roboto'");
    }

    [Fact]
    public void the_character_map_tells_which_characters_the_font_lacks_without_shaping()
    {
        //Assert
        Roboto.HasChar('A').Should().BeTrue();
        Roboto.GlyphForChar('A').HasValue.Should().BeTrue();
        Roboto.GlyphForChar('日').Should().BeNull();
        Roboto.MissingCharacters("A日B שלום").Should().Equal(
            new MissingCharacter(1, new Rune('日')),
            new MissingCharacter(4, new Rune('ש')),
            new MissingCharacter(5, new Rune('ל')),
            new MissingCharacter(6, new Rune('ו')),
            new MissingCharacter(7, new Rune('ם')));
        Roboto.MissingCharacters("Hello, world\n").Should().BeEmpty("a line break is not missing");
        Roboto.MissingCharacters("of‌fice").Should().BeEmpty("a zero-width non-joiner is invisible, never missing");
        Roboto.MissingCharacters("x\U0001F600").Should().Equal(new MissingCharacter(1, new Rune(0x1F600)));
    }

    [Fact]
    public void ShapeText_applies_kerning_and_can_switch_it_off()
    {
        //Arrange: at 2048 pixels one pixel is one font unit
        ShapingOptions noKerning = new ShapingOptions { Kerning = false };

        //Assert
        Roboto.ShapeText("AV", 2048f).Width.Should().Be(2553f);
        Roboto.ShapeText("AV", 2048f, noKerning).Width.Should().Be(2640f);
        Roboto.ShapeText("HH", 2048f).Width.Should().Be(2922f);
        Roboto.ShapeText("HH", 2048f, noKerning).Width.Should().Be(2922f);
        Roboto.ShapeText("AV", 102.4f).Width.Should().BeApproximately(127.65f, 1e-3f);
    }

    [Fact]
    public void ShapeText_makes_a_ligature_one_cluster_with_utf16_indices()
    {
        //Act: Roboto's "ffi" ligature - "office" is o, ffi, c, e
        ShapedText office = Roboto.ShapeText("office", 20f);
        ShapedText accented = Roboto.ShapeText("éa", 20f);

        //Assert
        office.Glyphs.Select(glyph => glyph.TextIndex).Should().Equal(0, 1, 4, 5);
        accented.Glyphs[^1].TextIndex.Should().Be(1, "\"é\" is one UTF-16 character");
        office.Missing.Should().BeEmpty();
        office.RightToLeft.Should().BeFalse();
        office.Glyphs.Sum(glyph => glyph.Advance).Should().BeApproximately(office.Width, 1e-4f);
        for (int index = 1; index < office.Glyphs.Count; index++)
        {
            (office.Glyphs[index - 1].X + office.Glyphs[index - 1].Advance).Should().BeApproximately(office.Glyphs[index].X, 1e-4f, "each glyph starts where the last ended");
        }
    }

    [Fact]
    public void ShapeText_puts_letter_spacing_after_every_cluster()
    {
        //Act
        ShapedText tight = Roboto.ShapeText("office", 20f);
        ShapedText wide = Roboto.ShapeText("office", 20f, new ShapingOptions { LetterSpacing = 2f });

        //Assert: four clusters, four times the spacing
        (wide.Width - tight.Width).Should().BeApproximately(8f, 1e-4f);
        (wide.Glyphs[1].X - tight.Glyphs[1].X).Should().BeApproximately(2f, 1e-4f);
    }

    [Fact]
    public void ShapeText_makes_a_missing_character_notdef_with_a_sensible_advance_and_reports_it()
    {
        //Act: "日" is in neither font; Roboto's .notdef is a box with an advance of 908 units
        ShapedText shaped = Roboto.ShapeText("A日B", 2048f);
        ShapedText open = OpenSans.ShapeText("A日B", 100f);

        //Assert
        shaped.Missing.Should().Equal(new MissingCharacter(1, new Rune('日')));
        shaped.Glyphs.Count.Should().Be(3);
        shaped.Glyphs[1].IsMissing.Should().BeTrue();
        shaped.Glyphs[1].GlyphId.Should().Be(0);
        shaped.Glyphs[0].IsMissing.Should().BeFalse();
        shaped.Glyphs[2].IsMissing.Should().BeFalse();
        shaped.Glyphs[1].Advance.Should().Be(908f);
        open.Glyphs[1].Advance.Should().BeGreaterThan(10f, "never a zero advance");
        Roboto.GetGlyphOutline(0).Bounds.HasValue.Should().BeTrue("Roboto's .notdef has ink (a box)");
        OpenSans.GetGlyphOutline(0).Bounds.HasValue.Should().BeFalse("Open Sans's .notdef has none");
    }

    [Fact]
    public void ShapeText_shapes_a_right_to_left_line_in_drawing_order()
    {
        //Act: Roboto has no Hebrew; the line is still laid out right to left (and reported missing)
        ShapedText shaped = Roboto.ShapeText("שלום", 20f);

        //Assert
        shaped.RightToLeft.Should().BeTrue();
        shaped.Missing.Count.Should().Be(4);
        shaped.Glyphs[0].TextIndex.Should().Be(3, "drawing order is visual: the last character comes first");
        Roboto.ShapeText("abc", 20f).RightToLeft.Should().BeFalse();
    }

    [Fact]
    public void ShapeText_makes_default_ignorable_characters_invisible()
    {
        //Act
        ShapedText joined = Roboto.ShapeText("a‍b­c", 20f);
        ShapedText plain = Roboto.ShapeText("abc", 20f);

        //Assert
        joined.Glyphs.Count.Should().Be(3);
        joined.Width.Should().BeApproximately(plain.Width, 1e-3f);
        joined.Missing.Should().BeEmpty();
    }

    [Fact]
    public void ShapeText_gives_nothing_for_empty_text_or_a_size_that_cannot_be_drawn()
    {
        //Assert
        Roboto.ShapeText(string.Empty, 20f).Glyphs.Should().BeEmpty();
        foreach (float size in new[] { 0f, -2f, float.NaN })
        {
            ShapedText shaped = Roboto.ShapeText("abc", size);
            shaped.Glyphs.Should().BeEmpty();
            shaped.Width.Should().Be(0f);
            shaped.Size.Should().Be(0f);
        }
    }

    [Fact]
    public void MeasureText_gives_each_lines_width_and_the_vertical_metrics()
    {
        //Act
        TextMetrics one = Roboto.MeasureText("AV", 2048f);
        TextMetrics two = Roboto.MeasureText("AV\r\nHH", 2048f);
        TextMetrics empty = Roboto.MeasureText(string.Empty, 2048f);

        //Assert
        (one.Width, one.LineCount, one.Height).Should().Be((2553f, 1, 2400f));
        two.LineWidths.Should().Equal(2553f, 2922f);
        (two.Width, two.LineCount).Should().Be((2922f, 2));
        two.Height.Should().Be(1900f + 500f + 2400f);
        (two.Ascent, two.Descent, two.LineGap, two.LineHeight).Should().Be((1900f, 500f, 0f, 2400f));
        (empty.Width, empty.LineCount, empty.Height).Should().Be((0f, 1, 2400f));
    }

    [Fact]
    public void GetGlyphOutline_gives_font_units_with_y_up()
    {
        //Act
        GlyphOutline o = Roboto.GetGlyphOutline(Roboto.GlyphForChar('O').Value);
        GlyphOutline space = Roboto.GetGlyphOutline(Roboto.GlyphForChar(' ').Value);
        GlyphOutline beyond = Roboto.GetGlyphOutline(Roboto.GlyphCount + 10);

        //Assert
        o.Commands.Count(command => command.Kind == OutlineCommandKind.MoveTo).Should().Be(2, "an O has an outer and an inner contour");
        o.Commands.Count(command => command.Kind == OutlineCommandKind.Close).Should().Be(2);
        OutlineBounds bounds = o.Bounds.Value;
        bounds.MinY.Should().BeInRange(-50f, 0f);
        bounds.MaxY.Should().BeInRange(1400f, 1520f);
        space.Commands.Should().BeEmpty();
        space.Bounds.Should().BeNull();
        beyond.Commands.Should().BeEmpty();
    }

    [Fact]
    public void GlyphAdvance_is_the_glyphs_own_advance_without_kerning()
    {
        //Arrange
        int a = Roboto.GlyphForChar('A').Value;

        //Assert
        Roboto.GlyphAdvance(a, 2048f).Should().Be(1336f);
        Roboto.GlyphAdvance(-1, 2048f).Should().Be(0f);
    }
}
