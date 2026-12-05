using System;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Text;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

public sealed partial class GraphicsContext
{
    /// <summary>
    /// Lays out <paramref name="text" /> in <paramref name="font" /> at an em size in pixels (one line per <c>\n</c>, or
    /// a wrapped paragraph with <see cref="TextTextureOptions.Paragraph" />), rasterises it at its EXACT glyph positions
    /// and uploads it as a texture: a label, a sign on a mesh, a HUD line that seldom changes. Fonts come from bytes
    /// (<see cref="Font.FromBytes" />); a character the font lacks is drawn as its <c>.notdef</c> glyph and reported in
    /// <see cref="Paragraph.Missing" /> of the result. For text that changes every frame, or many strings, use a
    /// <see cref="GlyphAtlas" /> and <see cref="SpriteBatch.DrawText(GpuTexture, TextQuads, System.Numerics.Vector2, Color4)" /> instead.
    /// </summary>
    /// <param name="font">The font.</param>
    /// <param name="text">The text.</param>
    /// <param name="size">The em size in pixels.</param>
    /// <param name="options">The layout and texture options, or null for the defaults (white, straight alpha, no wrapping).</param>
    /// <returns>The texture and where the text's origin is in it (the caller owns it).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="font" /> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The size is not a positive number, or above <see cref="GlyphRasterizer.MaxRasterSize" />.</exception>
    /// <exception cref="ArgumentException">The texture would be larger than the device's largest 2D texture.</exception>
    public TextTexture CreateTextTexture(Font font, string text, float size, TextTextureOptions options = null)
    {
        ArgumentNullException.ThrowIfNull(font);
        if (!float.IsFinite(size) || size <= 0f || size > GlyphRasterizer.MaxRasterSize) throw new ArgumentOutOfRangeException(nameof(size), size, "Pass an em size in pixels above 0 and at most " + GlyphRasterizer.MaxRasterSize + ".");
        Paragraph paragraph = font.LayoutParagraph(text ?? string.Empty, size, options?.Paragraph);
        return CreateParagraphTexture(font, paragraph, options);
    }

    /// <summary>
    /// Rasterises a laid-out paragraph (<see cref="Font.LayoutParagraph" />, <see cref="Font.FitParagraph" />) at its
    /// exact glyph positions and uploads it as a texture covering the paragraph's box and all of its ink. See
    /// <see cref="CreateTextTexture" />.
    /// </summary>
    /// <param name="font">The font the paragraph was laid out in.</param>
    /// <param name="paragraph">The paragraph.</param>
    /// <param name="options">The texture options (its Paragraph is ignored), or null for the defaults.</param>
    /// <returns>The texture and where the text's origin is in it (the caller owns it).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="font" /> or <paramref name="paragraph" /> is null.</exception>
    /// <exception cref="ArgumentException">The texture would be larger than the device's largest 2D texture.</exception>
    public TextTexture CreateParagraphTexture(Font font, Paragraph paragraph, TextTextureOptions options = null)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(paragraph);
        options ??= new TextTextureOptions();
        GlyphBitmap bitmap = GlyphRasterizer.RasterizeParagraph(font, paragraph, options.Padding);
        if (bitmap.IsEmpty) bitmap = new GlyphBitmap(1, 1, 0, 0, new byte[1]);
        uint limit = Limits.MaxTextureDimension2D == 0 || Limits.MaxTextureDimension2D == Constants.LimitU32Undefined ? 8192u : Limits.MaxTextureDimension2D;
        if ((uint)bitmap.Width > limit || (uint)bitmap.Height > limit)
        {
            throw new ArgumentException("The text would make a texture of " + bitmap.Width + " x " + bitmap.Height + " pixels, and this device's textures are at most " + limit + " on a side; wrap it in a narrower box (TextTextureOptions.Paragraph), draw it at a smaller size, or split it into several textures.", nameof(paragraph));
        }

        byte[] rgba = TextPixels(bitmap.Coverage, options.Color, options.Premultiplied);
        GpuTexture texture = CreateTextureFromRgba(bitmap.Width, bitmap.Height, rgba, options.Mipmaps, options.Srgb, options.Label ?? "text");
        return new TextTexture(texture, new Vector2(-bitmap.Left, -bitmap.Top), paragraph);
    }

    /// <summary>RGBA texels of coverage in a colour, straight or premultiplied alpha.</summary>
    /// <param name="coverage">The coverage bytes.</param>
    /// <param name="color">The colour.</param>
    /// <param name="premultiplied">True for premultiplied alpha.</param>
    /// <returns>Four bytes a texel.</returns>
    internal static byte[] TextPixels(byte[] coverage, Color4 color, bool premultiplied)
    {
        byte[] rgba = new byte[coverage.Length * 4];
        float r = Math.Clamp(color.R, 0f, 1f);
        float g = Math.Clamp(color.G, 0f, 1f);
        float b = Math.Clamp(color.B, 0f, 1f);
        float a = Math.Clamp(color.A, 0f, 1f);
        for (int index = 0; index < coverage.Length; index++)
        {
            float alpha = coverage[index] / 255f * a;
            float scale = premultiplied ? alpha : 1f;
            int at = index * 4;
            rgba[at] = (byte)((r * scale * 255f) + 0.5f);
            rgba[at + 1] = (byte)((g * scale * 255f) + 0.5f);
            rgba[at + 2] = (byte)((b * scale * 255f) + 0.5f);
            rgba[at + 3] = (byte)((alpha * 255f) + 0.5f);
        }

        return rgba;
    }
}
