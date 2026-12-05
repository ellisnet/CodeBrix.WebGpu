using System;
using System.Linq;
using System.Numerics;
using System.Text;
using CodeBrix.WebGpu.Graphics.Text;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Text on the GPU: atlas text drawn through the sprite batch at whole-pixel positions matches the atlas's coverage
/// texel for texel (1 and 4 samples, straight and premultiplied forms), growth keeps earlier glyphs valid, the upload
/// helpers' refusals, missing characters drawn and reported, and text-to-texture drawing readable text where it was
/// laid out.
/// </summary>
public class TextDrawingTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Width = 160;
    private const int Height = 64;
    private readonly GraphicsGpuFixture gpu;

    public TextDrawingTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    private byte[] Render(int samples, Action<SpriteBatch> draw, BlendPreset blend = BlendPreset.AlphaBlend)
    {
        GraphicsContext context = gpu.Context;
        using HeadlessRenderTarget target = context.CreateHeadlessTargetWithSamples(Width, Height, samples);
        using SpriteBatch batch = new SpriteBatch(context);
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black))
            {
                batch.Begin(pass, null, blend);
                draw(batch);
                batch.End();
            }

            frame.Submit();
        }

        context.TakeErrors().Should().BeEmpty();
        return target.ReadRgba();
    }

    /// <summary>The picture white text out of the atlas makes over black, worked out on the CPU (each quad blended over what is stored, as the GPU does).</summary>
    private static byte[] Expected(GlyphAtlas atlas, TextQuads quads, Vector2 origin)
    {
        byte[] gray = new byte[Width * Height];
        ReadOnlySpan<byte> pixels = atlas.Pixels;
        foreach (GlyphQuad quad in quads.Quads)
        {
            for (int y = 0; y < quad.Source.Height; y++)
            {
                for (int x = 0; x < quad.Source.Width; x++)
                {
                    int px = (int)(origin.X + quad.X) + x;
                    int py = (int)(origin.Y + quad.Y) + y;
                    if (px < 0 || py < 0 || px >= Width || py >= Height) continue;
                    float a = pixels[((((quad.Source.Y + y) * atlas.Width) + quad.Source.X + x) * 4) + 3] / 255f;
                    float d = gray[(py * Width) + px] / 255f;
                    gray[(py * Width) + px] = (byte)MathF.Round((a + (d * (1f - a))) * 255f);
                }
            }
        }

        return gray;
    }

    private static int MaxDifference(byte[] rgba, byte[] gray)
    {
        int worst = 0;
        for (int index = 0; index < gray.Length; index++) worst = Math.Max(worst, Math.Abs(rgba[index * 4] - gray[index]));
        return worst;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void DrawText_at_whole_pixels_matches_the_atlas_coverage_texel_for_texel(int samples)
    {
        //Arrange
        gpu.RequireDevice();
        GlyphAtlas atlas = new GlyphAtlas();
        TextQuads quads = atlas.LayoutText(TestFonts.Roboto, "Hamburg 123, Wave!", 16f);
        using GpuTexture texture = atlas.CreateTexture(gpu.Context);
        Vector2 origin = new Vector2(6f, 30f);

        //Act
        byte[] rgba = Render(samples, batch => batch.DrawText(texture, quads, origin, Color4.White));

        //Assert
        byte[] expected = Expected(atlas, quads, origin);
        expected.Count(value => value > 0).Should().BeGreaterThan(300, "the text has ink");
        MaxDifference(rgba, expected).Should().BeLessThanOrEqualTo(1, "1:1 texels on whole pixels are copied, not filtered");
    }

    [Fact]
    public void DrawText_of_the_premultiplied_form_with_premultiplied_blending_draws_the_same_picture()
    {
        //Arrange
        gpu.RequireDevice();
        GlyphAtlas straight = new GlyphAtlas();
        GlyphAtlas premultiplied = new GlyphAtlas(new GlyphAtlasOptions { Format = AtlasPixelFormat.Rgba8Premultiplied });
        TextQuads a = straight.LayoutText(TestFonts.OpenSans, "Open Sans 14 px", 14f);
        TextQuads b = premultiplied.LayoutText(TestFonts.OpenSans, "Open Sans 14 px", 14f);
        using GpuTexture straightTexture = straight.CreateTexture(gpu.Context);
        using GpuTexture premultipliedTexture = premultiplied.CreateTexture(gpu.Context);

        //Act
        byte[] one = Render(1, batch => batch.DrawText(straightTexture, a, new Vector2(4f, 30f), Color4.White));
        byte[] two = Render(1, batch => batch.DrawText(premultipliedTexture, b, new Vector2(4f, 30f), Color4.White), BlendPreset.PremultipliedAlpha);

        //Assert
        one.Zip(two, (x, y) => Math.Abs(x - y)).Max().Should().BeLessThanOrEqualTo(1);
        one.Count(value => value > 128).Should().BeGreaterThan(100);
    }

    [Fact]
    public void a_growing_atlas_keeps_earlier_glyphs_valid_for_quads_laid_out_before()
    {
        //Arrange
        gpu.RequireDevice();
        GlyphAtlas atlas = new GlyphAtlas(new GlyphAtlasOptions { Width = 128, Height = 128 });
        TextQuads early = atlas.LayoutText(TestFonts.Roboto, "Early text", 18f);
        byte[] earlyTexels = atlas.RegionPixels(early.Quads[0].Source);
        using GpuTexture first = atlas.CreateTexture(gpu.Context);

        //Act
        string alphabet = new string(Enumerable.Range('A', 58).Select(c => (char)c).ToArray());
        foreach (float size in new[] { 30f, 40f }) atlas.LayoutText(TestFonts.OpenSans, alphabet, size);
        Action stale = () => atlas.UploadTo(first);
        using GpuTexture grown = atlas.CreateTexture(gpu.Context);
        byte[] rgba = Render(1, batch => batch.DrawText(grown, early, new Vector2(8f, 40f), Color4.White));

        //Assert
        (atlas.Width * atlas.Height).Should().BeGreaterThan(128 * 128, "the atlas grew");
        stale.Should().Throw<InvalidOperationException>().WithMessage("*has grown*");
        atlas.RegionPixels(early.Quads[0].Source).Should().Equal(earlyTexels, "placed glyphs never move");
        MaxDifference(rgba, Expected(atlas, early, new Vector2(8f, 40f))).Should().BeLessThanOrEqualTo(1);
    }

    [Fact]
    public void UploadTo_writes_only_when_something_changed_and_refuses_a_texture_that_does_not_fit()
    {
        //Arrange
        gpu.RequireDevice();
        GlyphAtlas atlas = new GlyphAtlas(new GlyphAtlasOptions { Width = 128, Height = 128 });
        using GpuTexture texture = atlas.CreateTexture(gpu.Context);
        using GpuTexture alpha = new GlyphAtlas(new GlyphAtlasOptions { Width = 128, Height = 128, Format = AtlasPixelFormat.Alpha8 }).CreateTexture(gpu.Context);

        //Act
        bool nothing = atlas.UploadTo(texture);
        atlas.LayoutText(TestFonts.Roboto, "new", 20f);
        bool written = atlas.UploadTo(texture);
        Action wrongFormat = () => atlas.UploadTo(alpha);

        //Assert
        nothing.Should().BeFalse();
        written.Should().BeTrue();
        atlas.DirtyRegion.Should().BeNull();
        alpha.Format.Should().Be(TextureFormat.R8Unorm);
        wrongFormat.Should().Throw<InvalidOperationException>().WithMessage("*format*");
        gpu.Context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void a_missing_character_is_drawn_as_notdef_and_reported()
    {
        //Arrange
        gpu.RequireDevice();
        GlyphAtlas atlas = new GlyphAtlas();
        TextQuads quads = atlas.LayoutText(TestFonts.Roboto, "A日B", 24f);
        using GpuTexture texture = atlas.CreateTexture(gpu.Context);
        Vector2 origin = new Vector2(10f, 40f);

        //Act
        byte[] rgba = Render(1, batch => batch.DrawText(texture, quads, origin, Color4.White));

        //Assert
        quads.Missing.Should().Equal(new MissingCharacter(1, new Rune('日')));
        GlyphQuad box = quads.Quads[1];
        box.IsMissing.Should().BeTrue();
        int ink = 0;
        for (int y = 0; y < (int)box.Height; y++)
        {
            for (int x = 0; x < (int)box.Width; x++)
            {
                if (TestPixels.At(rgba, Width, (int)(origin.X + box.X) + x, (int)(origin.Y + box.Y) + y).R > 128) ink++;
            }
        }

        ink.Should().BeGreaterThan(20, "Roboto's .notdef box is drawn");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void CreateTextTexture_draws_readable_text_where_it_was_laid_out(int samples)
    {
        //Arrange
        gpu.RequireDevice();
        Font roboto = TestFonts.Roboto;
        using TextTexture text = gpu.Context.CreateTextTexture(roboto, "Hello", 32f);
        Vector2 position = new Vector2(20f, 44f);
        float width = roboto.ShapeText("Hello", 32f).Width;
        FontMetrics metrics = roboto.GetMetrics(32f);

        //Act
        byte[] rgba = Render(samples, batch => batch.Draw(text.Texture, text.DestinationAt(position), Color4.White));

        //Assert
        text.Origin.X.Should().BeGreaterThanOrEqualTo(1f);
        text.Origin.Y.Should().BeGreaterThan(metrics.Ascent);
        text.Paragraph.Missing.Should().BeEmpty();
        int inside = 0;
        int outside = 0;
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                bool ink = TestPixels.At(rgba, Width, x, y).R > 64;
                if (!ink) continue;
                bool inBox = x >= position.X - 1 && x <= position.X + width + 1 && y >= position.Y - metrics.Ascent - 1 && y <= position.Y + metrics.Descent + 1;
                if (inBox) inside++;
                else outside++;
            }
        }

        inside.Should().BeGreaterThan(250, "the text is drawn");
        outside.Should().Be(0, "nothing outside the line's box");
        TestPixels.At(rgba, Width, (int)position.X + 3, (int)position.Y - 12).R.Should().BeGreaterThan(200, "the H's left stem");
    }

    [Fact]
    public void CreateTextTexture_bakes_the_colour_and_premultiplies_on_request()
    {
        //Arrange
        gpu.RequireDevice();
        TextTextureOptions options = new TextTextureOptions { Color = new Color4(1f, 0.5f, 0f, 1f), Premultiplied = true, Paragraph = new ParagraphOptions { Width = 60f } };

        //Act
        using TextTexture text = gpu.Context.CreateTextTexture(TestFonts.OpenSans, "two words", 20f, options);
        byte[] straight = GraphicsContext.TextPixels(new byte[] { 255, 128 }, options.Color, false);
        byte[] premultiplied = GraphicsContext.TextPixels(new byte[] { 255, 128 }, options.Color, true);

        //Assert
        text.Paragraph.Lines.Count.Should().Be(2, "the paragraph options wrap it");
        straight.Should().Equal(255, 128, 0, 255, 255, 128, 0, 128);
        premultiplied.Should().Equal(255, 128, 0, 255, 128, 64, 0, 128);
        gpu.Context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void CreateTextTexture_refuses_text_larger_than_the_largest_texture()
    {
        //Arrange - one unwrapped line far wider than any device's largest 2D texture
        gpu.RequireDevice();
        uint largest = gpu.Context.Limits.MaxTextureDimension2D;
        string line = new string('M', 40);
        float size = 2f * Math.Max(largest, 8192u) / line.Length;

        //Act
        Action create = () => gpu.Context.CreateTextTexture(TestFonts.Roboto, line, size).Dispose();

        //Assert
        create.Should().Throw<ArgumentException>().WithMessage("*at most*on a side*");
        gpu.Context.TakeErrors().Should().BeEmpty();
    }
}
