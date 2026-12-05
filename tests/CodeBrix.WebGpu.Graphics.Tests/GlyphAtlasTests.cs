using System;
using System.Linq;
using System.Text;
using CodeBrix.WebGpu.Graphics.Text;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The glyph atlas on the CPU (ported from the Rust core crate's text tests): texel formats, dirty regions, growth
/// that keeps every glyph where it was, refusals and their messages, bitmaps of the caller's own, the option limits,
/// the size key, rectangles, and laying text out by the subpixel policy (whole-pixel quads, glyphs kept per size and
/// step, missing characters, line breaks).
/// </summary>
public class GlyphAtlasTests
{
    private static GlyphBitmap Bitmap(int width, int height) =>
        new GlyphBitmap(width, height, 1, -height, Enumerable.Range(0, width * height).Select(i => (byte)((i % 251) + 1)).ToArray());

    [Fact]
    public void InsertBitmap_holds_the_coverage_in_each_texel_format_with_an_empty_texel_of_its_own()
    {
        foreach ((AtlasPixelFormat format, byte[] empty, byte[] full) in new[]
        {
            (AtlasPixelFormat.Rgba8, new byte[] { 255, 255, 255, 0 }, new byte[] { 255, 255, 255, 200 }),
            (AtlasPixelFormat.Rgba8Premultiplied, new byte[] { 0, 0, 0, 0 }, new byte[] { 200, 200, 200, 200 }),
            (AtlasPixelFormat.Alpha8, new byte[] { 0 }, new byte[] { 200 }),
        })
        {
            //Arrange
            GlyphAtlas atlas = new GlyphAtlas(new GlyphAtlasOptions { Width = 16, Height = 16, Format = format });

            //Act
            AtlasGlyph placed = atlas.InsertBitmap(new GlyphBitmap(2, 1, 0, -1, new byte[] { 200, 0 }));

            //Assert
            int bpp = format.BytesPerPixel();
            atlas.Pixels.Length.Should().Be(16 * 16 * bpp);
            placed.Rect.Should().Be(new AtlasRect(0, 0, 2, 1));
            atlas.Pixels.Slice(0, bpp).ToArray().Should().Equal(full);
            atlas.Pixels.Slice(bpp, bpp).ToArray().Should().Equal(empty, "a zero coverage texel is an empty one");
            atlas.Pixels.Slice(15 * 16 * bpp, bpp).ToArray().Should().Equal(empty);
        }
    }

    [Fact]
    public void TakeDirty_gives_the_union_of_what_changed_since_it_was_taken()
    {
        //Arrange
        GlyphAtlas atlas = new GlyphAtlas(new GlyphAtlasOptions { Width = 64, Height = 64, Padding = 1 });
        atlas.TakeDirty().Should().Be(new AtlasRect(0, 0, 64, 64), "a new atlas is dirty all over");
        atlas.TakeDirty().Should().BeNull();
        long revision = atlas.Revision;

        //Act
        AtlasGlyph a = atlas.InsertBitmap(Bitmap(5, 4));
        AtlasGlyph b = atlas.InsertBitmap(Bitmap(3, 4));

        //Assert
        a.Rect.Should().Be(new AtlasRect(0, 0, 5, 4));
        b.Rect.Should().Be(new AtlasRect(6, 0, 3, 4), "one texel of padding between glyphs");
        (a.Left, a.Top).Should().Be((1, -4));
        atlas.Revision.Should().BeGreaterThan(revision);
        atlas.DirtyRegion.Should().Be(new AtlasRect(0, 0, 9, 4));
        byte[] texels = atlas.RegionPixels(atlas.DirtyRegion.Value);
        texels.Length.Should().Be(9 * 4 * 4);
        texels[3].Should().Be(1, "the first glyph's first coverage byte, as alpha");
        texels[(6 * 4) + 3].Should().Be(1, "the second glyph's first coverage byte");
        atlas.TakeDirty().Should().Be(new AtlasRect(0, 0, 9, 4));
        atlas.TakeDirty().Should().BeNull();
        atlas.InsertBitmap(GlyphBitmap.Empty).Rect.IsEmpty.Should().BeTrue("a glyph without ink takes no texel");
        atlas.TakeDirty().Should().BeNull();
    }

    [Fact]
    public void the_atlas_grows_taller_then_wider_and_keeps_every_texel_where_it_was()
    {
        //Arrange
        GlyphAtlas atlas = new GlyphAtlas(new GlyphAtlasOptions { Width = 16, Height = 16, MaxWidth = 32, MaxHeight = 32, Padding = 0 });
        AtlasGlyph first = atlas.InsertBitmap(Bitmap(16, 16));
        byte[] before = atlas.RegionPixels(first.Rect);
        atlas.TakeDirty();

        //Act
        AtlasGlyph second = atlas.InsertBitmap(Bitmap(16, 16));
        (int, int) afterTaller = (atlas.Width, atlas.Height);
        AtlasRect? dirty = atlas.TakeDirty();
        AtlasGlyph third = atlas.InsertBitmap(Bitmap(16, 16));

        //Assert
        afterTaller.Should().Be((16, 32));
        dirty.Should().Be(new AtlasRect(0, 0, 16, 32), "after a growth the whole atlas is dirty");
        second.Rect.Should().Be(new AtlasRect(0, 16, 16, 16));
        (atlas.Width, atlas.Height).Should().Be((32, 32));
        third.Rect.X.Should().Be(16);
        atlas.RegionPixels(first.Rect).Should().Equal(before, "the first glyph did not move");
        atlas.Pixels.Length.Should().Be(32 * 32 * 4);
    }

    [Fact]
    public void a_full_atlas_and_a_glyph_too_large_are_refused_with_what_to_do()
    {
        //Arrange
        GlyphAtlas atlas = new GlyphAtlas(new GlyphAtlasOptions { Width = 16, Height = 16, MaxWidth = 16, MaxHeight = 16, Padding = 0 });
        atlas.InsertBitmap(Bitmap(16, 16));

        //Act
        GlyphAtlasException full = Assert.Throws<GlyphAtlasException>(() => atlas.InsertBitmap(Bitmap(2, 2)));
        GlyphAtlasException large = Assert.Throws<GlyphAtlasException>(() => atlas.InsertBitmap(Bitmap(17, 2)));

        //Assert
        (full.Error, full.Width, full.Height).Should().Be((GlyphAtlasError.Full, 16, 16));
        full.Message.Should().Contain("Clear() it");
        (large.Error, large.Width).Should().Be((GlyphAtlasError.GlyphTooLarge, 17));
        large.Message.Should().Contain("smaller size");
        atlas.Clear();
        atlas.GlyphCount.Should().Be(0);
        atlas.InsertBitmap(Bitmap(2, 2)).Rect.Should().Be(new AtlasRect(0, 0, 2, 2), "room again after Clear()");
    }

    [Fact]
    public void InsertBitmap_packs_a_bitmap_of_the_callers_own_without_keeping_it_under_a_key()
    {
        //Arrange
        GlyphAtlas atlas = new GlyphAtlas(new GlyphAtlasOptions { Width = 16, Height = 16, MaxWidth = 16, MaxHeight = 16, Padding = 0, Format = AtlasPixelFormat.Alpha8 });
        GlyphBitmap own = GlyphRasterizer.RasterizeOutline(GlyphOutline.FromCommands(GlyphRasterizerTests.Square(0f, 0f, 4f, 4f, false)), 1f, 1f);
        atlas.TakeDirty();

        //Act
        AtlasGlyph placed = atlas.InsertBitmap(own);
        AtlasGlyph empty = atlas.InsertBitmap(new GlyphBitmap(0, 0, 3, -2, Array.Empty<byte>()));
        Action full = () => atlas.InsertBitmap(Bitmap(16, 16));

        //Assert
        placed.Rect.Should().Be(new AtlasRect(0, 0, own.Width, own.Height));
        (placed.Left, placed.Top).Should().Be((own.Left, own.Top));
        atlas.RegionPixels(placed.Rect).Should().Equal(own.Coverage, "the caller's coverage, texel for texel");
        atlas.TakeDirty().Should().Be(placed.Rect, "its texels are dirty, as any glyph's");
        atlas.GlyphCount.Should().Be(0, "the atlas keeps no key for it");
        empty.Rect.IsEmpty.Should().BeTrue();
        (empty.Left, empty.Top).Should().Be((3, -2), "an empty bitmap takes no room");
        full.Should().Throw<GlyphAtlasException>();
    }

    [Fact]
    public void the_options_are_kept_within_their_limits()
    {
        //Act
        GlyphAtlas atlas = new GlyphAtlas(new GlyphAtlasOptions { Width = 1, Height = 0, MaxWidth = 4, MaxHeight = 4, SubpixelPositions = 9 });

        //Assert
        (atlas.Width, atlas.Height).Should().Be((16, 16));
        (atlas.Options.MaxWidth, atlas.Options.MaxHeight).Should().Be((16, 16));
        atlas.Options.SubpixelPositions.Should().Be(4);
        new GlyphAtlas(new GlyphAtlasOptions { SubpixelPositions = 0 }).Options.SubpixelPositions.Should().Be(1);
        new GlyphAtlas().Format.Should().Be(AtlasPixelFormat.Rgba8);
    }

    [Fact]
    public void SizeKey_keeps_sizes_to_the_nearest_sixty_fourth_of_a_pixel()
    {
        //Assert
        GlyphAtlas.SizeKey(16f).Should().Be(1024);
        GlyphAtlas.SizeKey(16.004f).Should().Be(1024);
        GlyphAtlas.SizeKey(16.01f).Should().Be(1025);
        GlyphAtlas.SizeKey(0.001f).Should().Be(1, "a tiny size still has a key");
        foreach (float size in new[] { 0f, -1f, float.NaN, 2049f }) GlyphAtlas.SizeKey(size).Should().BeNull();
    }

    [Fact]
    public void AtlasRect_joins_and_gives_texture_coordinates()
    {
        //Arrange
        AtlasRect a = new AtlasRect(2, 3, 4, 5);
        AtlasRect b = new AtlasRect(10, 1, 2, 2);

        //Assert
        a.Union(b).Should().Be(new AtlasRect(2, 1, 10, 7));
        a.Union(default).Should().Be(a);
        default(AtlasRect).Union(b).Should().Be(b);
        new AtlasRect(64, 32, 64, 32).Uv(256, 128).Should().Be((0.25f, 0.25f, 0.5f, 0.5f));
    }

    [Fact]
    public void LayoutText_puts_quads_on_whole_pixels_and_keeps_each_glyph_once_per_size()
    {
        //Arrange
        Font roboto = TestFonts.Roboto;
        GlyphAtlas atlas = new GlyphAtlas();
        atlas.TakeDirty();

        //Act
        TextQuads first = atlas.LayoutText(roboto, "Hello, world", 24f);
        int glyphs = atlas.GlyphCount;
        AtlasRect? dirty = atlas.TakeDirty();
        long revision = atlas.Revision;
        TextQuads again = atlas.LayoutText(roboto, "Hello, world", 24f);
        long afterAgain = atlas.Revision;
        TextQuads larger = atlas.LayoutText(roboto, "Hello", 48f);

        //Assert
        first.Quads.Count.Should().Be(11, "every glyph with ink: the space has none");
        glyphs.Should().Be(9, "H e l o , w r d and the space, each once");
        dirty.HasValue.Should().BeTrue();
        again.Quads.Should().Equal(first.Quads, "the same text at the same size gives the same quads");
        afterAgain.Should().Be(revision, "the second layout added nothing");
        atlas.GlyphCount.Should().Be(glyphs + 4, "the larger size added its own H e l o");
        foreach (GlyphQuad quad in first.Quads)
        {
            (quad.X % 1f, quad.Y % 1f).Should().Be((0f, 0f));
            (quad.Width, quad.Height).Should().Be(((float)quad.Source.Width, (float)quad.Source.Height));
            quad.Y.Should().BeLessThan(0f, "ink above the baseline");
            quad.Line.Should().Be(0);
        }

        float width = roboto.ShapeText("Hello, world", 24f).Width;
        first.Metrics.Width.Should().Be(width);
        first.Lines.Count.Should().Be(1);
        (first.Lines[0].FirstQuad, first.Lines[0].QuadCount, first.Lines[0].TextEnd).Should().Be((0, 11, 12));
        (float left, float top, float right, float bottom) = first.InkBounds().Value;
        left.Should().BeLessThanOrEqualTo(2f);
        right.Should().BeGreaterThanOrEqualTo(width - 2f);
        top.Should().BeLessThan(-15f);
        bottom.Should().BeGreaterThan(0f);
        larger.Quads[0].Height.Should().BeGreaterThan(first.Quads[0].Height * 1.8f);
    }

    [Fact]
    public void LayoutText_rasterises_a_glyph_once_per_subpixel_step()
    {
        //Arrange
        Font roboto = TestFonts.Roboto;
        GlyphAtlas whole = new GlyphAtlas();
        GlyphAtlas quarter = new GlyphAtlas(new GlyphAtlasOptions { SubpixelPositions = 4 });

        //Act
        whole.LayoutText(roboto, "llllllllll", 13f);
        TextQuads quads = quarter.LayoutText(roboto, "llllllllll", 13f);

        //Assert
        whole.GlyphCount.Should().Be(1);
        quarter.GlyphCount.Should().BeInRange(2, 4);
        quads.Quads.Should().OnlyContain(quad => quad.X % 1f == 0f);
    }

    [Fact]
    public void LayoutText_draws_a_missing_character_as_notdef_when_it_has_ink_and_reports_it_either_way()
    {
        //Arrange
        GlyphAtlas atlas = new GlyphAtlas();

        //Act
        TextQuads r = atlas.LayoutText(TestFonts.Roboto, "A日B", 32f);
        TextQuads o = atlas.LayoutText(TestFonts.OpenSans, "A日B", 32f);

        //Assert
        r.Quads.Count.Should().Be(3);
        r.Quads[1].IsMissing.Should().BeTrue("Roboto's box");
        r.Quads[1].GlyphId.Should().Be(0);
        o.Quads.Count.Should().Be(2, "Open Sans's .notdef has no ink: nothing to draw");
        foreach (TextQuads laid in new[] { r, o })
        {
            laid.Missing.Should().Equal(new MissingCharacter(1, new Rune('日')));
            laid.HasMissingCharacters.Should().BeTrue();
        }
    }

    [Fact]
    public void LayoutText_breaks_lines_at_line_feeds_with_baselines_on_whole_pixels()
    {
        //Arrange
        GlyphAtlas atlas = new GlyphAtlas();

        //Act: line height at 25 pixels is 2400 * 25 / 2048 = 29.297
        TextQuads laid = atlas.LayoutText(TestFonts.Roboto, "Top\n\nBottom 日", 25f);

        //Assert
        laid.Lines.Count.Should().Be(3);
        laid.Lines.Select(line => line.Baseline).Should().Equal(0f, 29f, 59f);
        laid.Lines[1].QuadCount.Should().Be(0, "an empty line");
        (laid.Lines[2].TextStart, laid.Lines[2].TextEnd).Should().Be((5, 13));
        laid.Metrics.LineCount.Should().Be(3);
        laid.Quads.Where(quad => quad.Line == 2).Should().OnlyContain(quad => quad.Y > 29f && quad.Y < 59f && quad.Y + quad.Height >= 59f, "the third line's ink sits on its own baseline");
        laid.Missing.Should().Equal(new MissingCharacter(12, new Rune('日')));
        TextLine third = laid.Lines[2];
        laid.Quads.Skip(third.FirstQuad).Take(third.QuadCount).Should().OnlyContain(quad => quad.Line == 2 && quad.TextIndex >= 5);
    }

    [Fact]
    public void LayoutText_refuses_a_size_that_cannot_be_drawn()
    {
        //Arrange
        GlyphAtlas atlas = new GlyphAtlas();

        //Act
        Action zero = () => atlas.LayoutText(TestFonts.Roboto, "A", 0f);
        Action nan = () => atlas.Glyph(TestFonts.Roboto, 1, float.NaN);

        //Assert
        zero.Should().Throw<GlyphAtlasException>().WithMessage("*above 0*");
        nan.Should().Throw<GlyphAtlasException>();
    }

    [Fact]
    public void constructor_refuses_a_starting_size_whose_pixel_buffer_cannot_exist()
    {
        //Arrange - 50000 x 50000 RGBA texels: 10 GB, and an int overflow if the sizes were multiplied as ints
        GlyphAtlasOptions options = new GlyphAtlasOptions { Width = 50000, Height = 50000, MaxWidth = 50000, MaxHeight = 50000 };

        //Act
        Action make = () => _ = new GlyphAtlas(options);

        //Assert
        make.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*start smaller*");
    }

    [Fact]
    public void BufferFits_multiplies_the_sizes_without_overflowing()
    {
        //Assert - the int product of 50000 x 50000 x 4 wraps; the check must not
        GlyphAtlas.BufferFits(AtlasPixelFormat.Rgba8, 2048, 2048).Should().BeTrue();
        GlyphAtlas.BufferFits(AtlasPixelFormat.Alpha8, 40000, 40000).Should().BeTrue();
        GlyphAtlas.BufferFits(AtlasPixelFormat.Rgba8, 50000, 50000).Should().BeFalse();
        GlyphAtlas.BufferFits(AtlasPixelFormat.Rgba8, 32768, 16384).Should().BeFalse();
        GlyphAtlas.BufferFits(AtlasPixelFormat.Rgba8, int.MaxValue, 2).Should().BeFalse();
    }
}
