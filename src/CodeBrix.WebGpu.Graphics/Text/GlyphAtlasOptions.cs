namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>How a <see cref="GlyphAtlas" /> is made.</summary>
public sealed class GlyphAtlasOptions
{
    /// <summary>The starting width in texels (default 512; at least 16).</summary>
    public int Width { get; set; } = 512;

    /// <summary>The starting height in texels (default 512; at least 16).</summary>
    public int Height { get; set; } = 512;

    /// <summary>How wide the atlas may grow (default 2048; never below <see cref="Width" />). WebGPU guarantees 8192.</summary>
    public int MaxWidth { get; set; } = 2048;

    /// <summary>How tall the atlas may grow (default 2048; never below <see cref="Height" />).</summary>
    public int MaxHeight { get; set; } = 2048;

    /// <summary>Empty texels kept between glyphs (default 1; at least 0), on top of the one empty pixel every glyph bitmap keeps round its ink.</summary>
    public int Padding { get; set; } = 1;

    /// <summary>The texel format of the pixel buffer (default <see cref="AtlasPixelFormat.Rgba8" />).</summary>
    public AtlasPixelFormat Format { get; set; } = AtlasPixelFormat.Rgba8;

    /// <summary>
    /// Horizontal subpixel steps per pixel that <see cref="GlyphAtlas.LayoutText" /> places glyphs at: 1 (the default)
    /// puts every glyph on a whole pixel; 2, 3 or 4 rasterise a glyph once per step (sharper spacing in small text, up
    /// to that many more atlas entries). Taken as 1 to 4.
    /// </summary>
    public int SubpixelPositions { get; set; } = 1;

    /// <summary>A copy of these options.</summary>
    /// <returns>The copy.</returns>
    public GlyphAtlasOptions Clone() => new GlyphAtlasOptions
    {
        Width = Width,
        Height = Height,
        MaxWidth = MaxWidth,
        MaxHeight = MaxHeight,
        Padding = Padding,
        Format = Format,
        SubpixelPositions = SubpixelPositions,
    };
}
