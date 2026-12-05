using System.Collections.Generic;
using System.Linq;
using CodeBrix.WebGpu.Graphics.Text;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Coverage rasterising (ported from the Rust core crate's text tests): outlines made in the test (squares, a hole,
/// overlapping contours, an open contour, a half-pixel offset), refusals, outline bounds, a real glyph, and a whole
/// paragraph at its exact positions.
/// </summary>
public class GlyphRasterizerTests
{
    /// <summary>A square contour from (x0, y0) to (x1, y1) in font units, counter-clockwise (y up) unless <paramref name="reversed" />.</summary>
    internal static List<OutlineCommand> Square(float x0, float y0, float x1, float y1, bool reversed)
    {
        (float X, float Y)[] points = reversed ? new[] { (x0, y0), (x0, y1), (x1, y1), (x1, y0) } : new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) };
        List<OutlineCommand> commands = new List<OutlineCommand> { OutlineCommand.MoveTo(points[0].X, points[0].Y) };
        commands.AddRange(points.Skip(1).Select(point => OutlineCommand.LineTo(point.X, point.Y)));
        commands.Add(OutlineCommand.Close());
        return commands;
    }

    [Fact]
    public void RasterizeOutline_fills_a_square_inside_with_an_empty_pixel_round_it()
    {
        //Arrange: a 10 x 10 unit square at (0,0) with 10 units to the em, drawn at 10 pixels
        GlyphOutline outline = GlyphOutline.FromCommands(Square(0f, 0f, 10f, 10f, false));

        //Act
        GlyphBitmap bitmap = GlyphRasterizer.RasterizeOutline(outline, 10f, 10f);

        //Assert
        (bitmap.Width, bitmap.Height, bitmap.Left, bitmap.Top).Should().Be((12, 12, -1, -11), "one empty pixel on every side; its top 10 pixels above the baseline");
        bitmap.Coverage.Length.Should().Be(144);
        for (int y = 0; y < 12; y++)
        {
            for (int x = 0; x < 12; x++)
            {
                bool inside = x is >= 1 and < 11 && y is >= 1 and < 11;
                bitmap.At(x, y).Should().Be(inside ? (byte)255 : (byte)0, "(" + x + ", " + y + ")");
            }
        }
    }

    [Fact]
    public void RasterizeOutline_ignores_the_winding_direction_and_keeps_a_hole_empty()
    {
        //Arrange
        GlyphOutline clockwise = GlyphOutline.FromCommands(Square(0f, 0f, 10f, 10f, true));
        List<OutlineCommand> ring = Square(0f, 0f, 10f, 10f, false);
        ring.AddRange(Square(3f, 3f, 7f, 7f, true));

        //Act
        GlyphBitmap full = GlyphRasterizer.RasterizeOutline(clockwise, 10f, 10f);
        GlyphBitmap holed = GlyphRasterizer.RasterizeOutline(GlyphOutline.FromCommands(ring), 10f, 10f);

        //Assert
        full.At(5, 5).Should().Be(255);
        holed.At(2, 2).Should().Be(255, "the ring");
        holed.At(6, 6).Should().Be(0, "the hole");
    }

    [Fact]
    public void RasterizeOutline_covers_overlapping_contours_of_one_direction_once()
    {
        //Arrange: two overlapping squares wound the same way (non-zero fill)
        List<OutlineCommand> commands = Square(0f, 0f, 6f, 6f, false);
        commands.AddRange(Square(3f, 3f, 9f, 9f, false));

        //Act
        GlyphBitmap bitmap = GlyphRasterizer.RasterizeOutline(GlyphOutline.FromCommands(commands), 10f, 10f);

        //Assert: font y 4..5 is bitmap row 11 - 5 = 6 below the top
        bitmap.At(5, 6).Should().Be(255);
    }

    [Fact]
    public void RasterizeOutline_closes_an_open_contour_and_a_half_pixel_offset_shares_the_edge_columns()
    {
        //Arrange: the square without its Close and its last line
        GlyphOutline outline = GlyphOutline.FromCommands(Square(0f, 0f, 10f, 10f, false).Take(4));

        //Act
        GlyphBitmap whole = GlyphRasterizer.RasterizeOutline(outline, 10f, 10f, 0f);
        GlyphBitmap half = GlyphRasterizer.RasterizeOutline(outline, 10f, 10f, 0.5f);

        //Assert
        whole.At(5, 5).Should().Be(255, "closed by a line back to the start");
        half.Width.Should().Be(13, "a pixel wider: the ink now spans 11 columns");
        half.Left.Should().Be(-1);
        ((int)half.At(1, 5)).Should().BeInRange(126, 129, "half the first column");
        half.At(2, 5).Should().Be(255);
        ((int)half.At(11, 5)).Should().BeInRange(126, 129, "half the last column");
    }

    [Fact]
    public void RasterizeOutline_gives_nothing_without_ink_or_at_a_size_that_cannot_be_drawn()
    {
        //Arrange
        GlyphOutline outline = GlyphOutline.FromCommands(Square(0f, 0f, 10f, 10f, false));

        //Assert
        GlyphRasterizer.RasterizeOutline(GlyphOutline.Empty, 10f, 10f).IsEmpty.Should().BeTrue();
        foreach (float size in new[] { 0f, -3f, float.NaN, float.PositiveInfinity, 5000f })
        {
            GlyphRasterizer.RasterizeOutline(outline, 10f, size).IsEmpty.Should().BeTrue(size.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        GlyphRasterizer.RasterizeOutline(outline, 0f, 10f).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void BoundsOf_includes_control_points()
    {
        //Act
        GlyphOutline outline = GlyphOutline.FromCommands(new[]
        {
            OutlineCommand.MoveTo(0f, 0f),
            OutlineCommand.QuadTo(5f, 20f, 10f, 0f),
            OutlineCommand.CurveTo(12f, -4f, -2f, -6f, 0f, 0f),
            OutlineCommand.Close(),
        });

        //Assert
        outline.Bounds.Should().Be(new OutlineBounds(-2f, -6f, 12f, 20f));
    }

    [Fact]
    public void RasterizeGlyph_puts_a_real_glyph_above_the_baseline_with_full_coverage_inside()
    {
        //Act: "I" at 64 pixels: a bar about 6 pixels wide and 45.5 pixels tall (the cap height)
        Font roboto = TestFonts.Roboto;
        GlyphBitmap i = GlyphRasterizer.RasterizeGlyph(roboto, roboto.GlyphForChar('I').Value, 64f);

        //Assert
        i.Top.Should().BeInRange(-48, -46);
        (i.Top + i.Height).Should().BeInRange(1, 2, "down to the baseline and the one-pixel margin");
        i.Width.Should().BeInRange(8, 14);
        byte[] row = Enumerable.Range(0, i.Width).Select(x => i.At(x, i.Height / 2)).ToArray();
        row[0].Should().Be(0, "the margin");
        row[^1].Should().Be(0, "the margin");
        row.Count(c => c == 255).Should().Be(5, "five full columns, the edges partly covered");
        row.Count(c => c > 0 && c < 255).Should().Be(2);
        GlyphRasterizer.RasterizeGlyph(roboto, roboto.GlyphForChar(' ').Value, 64f).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void RasterizeParagraph_covers_the_box_and_the_ink_and_draws_what_was_measured()
    {
        //Arrange
        Font roboto = TestFonts.Roboto;
        Paragraph paragraph = roboto.LayoutParagraph("Hello\nworld", 32f);

        //Act
        GlyphBitmap bitmap = GlyphRasterizer.RasterizeParagraph(roboto, paragraph, 2);

        //Assert
        bitmap.Left.Should().BeLessThanOrEqualTo(-2);
        bitmap.Top.Should().BeLessThanOrEqualTo((int)-paragraph.Ascent - 2);
        (bitmap.Left + bitmap.Width).Should().BeGreaterThanOrEqualTo((int)paragraph.ContentWidth + 2);
        (bitmap.Top + bitmap.Height).Should().BeGreaterThanOrEqualTo((int)(paragraph.Height - paragraph.Ascent) + 2);
        int originX = -bitmap.Left;
        int originY = -bitmap.Top;
        bitmap.At(originX + 3, originY - 12).Should().Be(255, "inside the H's left stem");
        bitmap.At(originX + 9, originY - 20).Should().Be(0, "between the H's stems, above its bar");
        bitmap.Coverage.Count(c => c > 0).Should().BeGreaterThan(400);
        for (int x = 0; x < bitmap.Width; x++) bitmap.At(x, 0).Should().Be(0, "the padding row");
    }
}
