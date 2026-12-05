using System;
using System.Drawing;
using System.Numerics;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>How <see cref="GraphicsContext.CreateTextTexture" /> and <see cref="GraphicsContext.CreateParagraphTexture" /> make their texture.</summary>
public sealed class TextTextureOptions
{
    /// <summary>The paragraph layout for <see cref="GraphicsContext.CreateTextTexture" /> (box width, alignment, limits, shaping), or null (the default): no wrapping, lines break at <c>\n</c>, left-aligned.</summary>
    public ParagraphOptions Paragraph { get; set; }

    /// <summary>The colour baked into the texels (default white: draw it with a tint, as the sprite batch does).</summary>
    public Color4 Color { get; set; } = Color4.White;

    /// <summary>
    /// False (the default): STRAIGHT alpha - the colour in every texel, the coverage (times the colour's alpha) as alpha;
    /// the form <see cref="SpriteBatch" />'s default <see cref="BlendPreset.AlphaBlend" /> draws. True: PREMULTIPLIED
    /// alpha (colour times alpha), for <see cref="BlendPreset.PremultipliedAlpha" /> and premultiplied materials.
    /// </summary>
    public bool Premultiplied { get; set; }

    /// <summary>Empty pixels kept round the text's box and ink (default 1; at least 0).</summary>
    public int Padding { get; set; } = 1;

    /// <summary>True for a full mip chain (text on a mesh seen at a distance); default false (2D text drawn at its size).</summary>
    public bool Mipmaps { get; set; }

    /// <summary>True for an RGBA8UnormSrgb texture (the colour is then sRGB-encoded data that sampling turns linear); default false (RGBA8Unorm).</summary>
    public bool Srgb { get; set; }

    /// <summary>A label for the texture, or null.</summary>
    public string Label { get; set; }
}

/// <summary>
/// Text rendered into a texture (<see cref="GraphicsContext.CreateTextTexture" />): the texture, where the text's origin
/// is in it, and the paragraph it shows. Draw it with the sprite batch at <c>position - Origin</c> (the text's origin
/// then lands on <c>position</c>), or put it on a mesh. Owns its texture: dispose it when done.
/// </summary>
public sealed class TextTexture : IDisposable
{
    internal TextTexture(GpuTexture texture, Vector2 origin, Paragraph paragraph)
    {
        Texture = texture;
        Origin = origin;
        Paragraph = paragraph;
    }

    /// <summary>The texture (RGBA8; white text unless <see cref="TextTextureOptions.Color" /> said otherwise).</summary>
    public GpuTexture Texture { get; }

    /// <summary>Where the text's origin (the box's left edge on the first baseline) is in the texture, in texels from its top-left corner.</summary>
    public Vector2 Origin { get; }

    /// <summary>The paragraph the texture shows (its lines, sizes and missing characters).</summary>
    public Paragraph Paragraph { get; }

    /// <summary>The texture's width in texels.</summary>
    public int Width => Texture.Width;

    /// <summary>The texture's height in texels.</summary>
    public int Height => Texture.Height;

    /// <summary>The rectangle to draw the texture into so that the text's origin lands on <paramref name="position" /> at <paramref name="scale" /> (1 = crisp, texel for pixel).</summary>
    /// <param name="position">Where the text's origin goes, pixels.</param>
    /// <param name="scale">The scale (default 1).</param>
    /// <returns>The destination rectangle.</returns>
    public RectangleF DestinationAt(Vector2 position, float scale = 1f) =>
        new RectangleF(position.X - (Origin.X * scale), position.Y - (Origin.Y * scale), Width * scale, Height * scale);

    /// <summary>Disposes the texture.</summary>
    public void Dispose() => Texture.Dispose();
}
