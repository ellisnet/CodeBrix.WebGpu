using System;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>Why a glyph could not be put into a <see cref="GlyphAtlas" />.</summary>
public enum GlyphAtlasError
{
    /// <summary>The size is not a positive number, or above <see cref="GlyphRasterizer.MaxRasterSize" />.</summary>
    InvalidSize,

    /// <summary>One glyph is larger than the atlas may ever grow.</summary>
    GlyphTooLarge,

    /// <summary>The atlas is at its largest size and has no room left.</summary>
    Full,
}

/// <summary>A glyph could not be put into a <see cref="GlyphAtlas" />; the message says what to do.</summary>
public sealed class GlyphAtlasException : Exception
{
    internal GlyphAtlasException(GlyphAtlasError error, string message, float size = 0f, int width = 0, int height = 0, int maxWidth = 0, int maxHeight = 0, int glyphs = 0)
        : base(message)
    {
        Error = error;
        Size = size;
        Width = width;
        Height = height;
        MaxWidth = maxWidth;
        MaxHeight = maxHeight;
        Glyphs = glyphs;
    }

    /// <summary>What went wrong.</summary>
    public GlyphAtlasError Error { get; }

    /// <summary>The size asked for (<see cref="GlyphAtlasError.InvalidSize" />).</summary>
    public float Size { get; }

    /// <summary>The glyph's bitmap width with padding (<see cref="GlyphAtlasError.GlyphTooLarge" />), or the atlas's width (<see cref="GlyphAtlasError.Full" />).</summary>
    public int Width { get; }

    /// <summary>The glyph's bitmap height with padding (<see cref="GlyphAtlasError.GlyphTooLarge" />), or the atlas's height (<see cref="GlyphAtlasError.Full" />).</summary>
    public int Height { get; }

    /// <summary>The atlas's largest width (<see cref="GlyphAtlasError.GlyphTooLarge" />).</summary>
    public int MaxWidth { get; }

    /// <summary>The atlas's largest height (<see cref="GlyphAtlasError.GlyphTooLarge" />).</summary>
    public int MaxHeight { get; }

    /// <summary>How many glyphs the atlas holds (<see cref="GlyphAtlasError.Full" />).</summary>
    public int Glyphs { get; }

    internal static GlyphAtlasException InvalidSize(float size) =>
        new GlyphAtlasException(GlyphAtlasError.InvalidSize, "The text size " + size.ToString(System.Globalization.CultureInfo.InvariantCulture) + " cannot be drawn: pass an em size in pixels above 0 and at most " + GlyphRasterizer.MaxRasterSize + ".", size: size);

    internal static GlyphAtlasException GlyphTooLarge(int width, int height, int maxWidth, int maxHeight) =>
        new GlyphAtlasException(GlyphAtlasError.GlyphTooLarge, "A glyph of " + width + " x " + height + " texels does not fit into a glyph atlas of at most " + maxWidth + " x " + maxHeight + ": draw the text at a smaller size and scale it, or allow a larger atlas (GlyphAtlasOptions.MaxWidth and MaxHeight).", width: width, height: height, maxWidth: maxWidth, maxHeight: maxHeight);

    internal static GlyphAtlasException Full(int width, int height, int glyphs) =>
        new GlyphAtlasException(GlyphAtlasError.Full, "The glyph atlas is full (" + width + " x " + height + " texels, " + glyphs + " glyphs): Clear() it and lay the text out again, allow a larger atlas (GlyphAtlasOptions.MaxWidth and MaxHeight), or draw fewer sizes.", width: width, height: height, glyphs: glyphs);
}
