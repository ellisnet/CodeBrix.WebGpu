using System;
using System.Collections.Generic;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>
/// Glyphs rasterised once and packed into ONE pixel buffer, incrementally: a glyph is rasterised and placed the first
/// time it is asked for, at a size and a subpixel step, and kept. The atlas itself never needs a GPU: the CALLER
/// uploads its pixels (all of them once, then the changed region, <see cref="TakeDirty" />) into a texture, or lets
/// <see cref="CreateTexture" /> and <see cref="UploadTo" /> do it. <see cref="LayoutText" /> and
/// <see cref="ParagraphQuads" /> turn text into quads out of the atlas; <see cref="SpriteBatch.DrawText(GpuTexture, TextQuads, System.Numerics.Vector2, Color4)" /> draws them.
/// </summary>
/// <remarks>
/// <para>THE UPLOAD CONTRACT. <see cref="Pixels" /> is the whole atlas, <see cref="Width" /> x <see cref="Height" />
/// texels of <see cref="Format" />, rows from the top, tightly packed. Keep ONE texture of the atlas's size. Whenever
/// the atlas changed - after laying text out - call <see cref="TakeDirty" />: null means nothing changed; a rectangle is
/// the region to write (<see cref="RegionPixels" /> gives its texels). When the atlas has GROWN (its size differs from
/// the texture's) make the texture again at the new size from all the pixels. A glyph already placed never moves, so
/// quads laid out earlier stay right after a growth (they hold texels, not normalised coordinates).</para>
/// <para>THE SIZE KEY. Each glyph is kept once per (font, glyph, size, subpixel step); sizes are taken to the nearest
/// 1/64 pixel. Every new size adds a full set of glyphs: draw text that grows or shrinks over time at one size and
/// scale its quads, rather than laying it out at every size. Not thread-safe.</para>
/// </remarks>
public sealed partial class GlyphAtlas
{
    private readonly GlyphAtlasOptions options;
    private readonly Dictionary<(long Font, int Glyph, int Size, int Step), AtlasGlyph> glyphs = new Dictionary<(long, int, int, int), AtlasGlyph>();
    private readonly ShelfPacker packer;
    private byte[] pixels;
    private AtlasRect? dirty;

    /// <summary>An empty atlas (every texel empty; the whole atlas dirty, so the first upload writes it).</summary>
    /// <param name="options">The options (copied), or null for the defaults: 512 x 512 growing to 2048 x 2048, padding 1, RGBA with straight alpha, glyphs on whole pixels.</param>
    /// <exception cref="ArgumentOutOfRangeException">The starting size's pixel buffer would be larger than a .NET array can hold.</exception>
    public GlyphAtlas(GlyphAtlasOptions options = null)
    {
        this.options = options?.Clone() ?? new GlyphAtlasOptions();
        this.options.Width = Math.Max(this.options.Width, 16);
        this.options.Height = Math.Max(this.options.Height, 16);
        this.options.MaxWidth = Math.Max(this.options.MaxWidth, this.options.Width);
        this.options.MaxHeight = Math.Max(this.options.MaxHeight, this.options.Height);
        this.options.Padding = Math.Max(this.options.Padding, 0);
        this.options.SubpixelPositions = Math.Clamp(this.options.SubpixelPositions, 1, 4);
        if (!BufferFits(this.options.Format, this.options.Width, this.options.Height))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "A glyph atlas of " + this.options.Width + " x " + this.options.Height + " texels needs a larger pixel buffer than a .NET array can hold; start smaller (GlyphAtlasOptions.Width and Height) and let it grow.");
        }

        Width = this.options.Width;
        Height = this.options.Height;
        pixels = Filled(this.options.Format, Width, Height);
        packer = new ShelfPacker(Width, Height);
        dirty = new AtlasRect(0, 0, Width, Height);
        Revision = 1;
    }

    /// <summary>The options it was made with (sizes raised to their minimums, the steps taken as 1 to 4). A copy: changing it changes nothing.</summary>
    public GlyphAtlasOptions Options => options.Clone();

    /// <summary>The width in texels now (it grows as glyphs are added).</summary>
    public int Width { get; private set; }

    /// <summary>The height in texels now.</summary>
    public int Height { get; private set; }

    /// <summary>The texel format.</summary>
    public AtlasPixelFormat Format => options.Format;

    /// <summary>The whole atlas: <see cref="Width" /> x <see cref="Height" /> x bytes per texel, rows from the top.</summary>
    public ReadOnlySpan<byte> Pixels => pixels;

    /// <summary>How many glyphs it holds (every font, size and step; glyphs without ink included; not the bitmaps of <see cref="InsertBitmap" />).</summary>
    public int GlyphCount => glyphs.Count;

    /// <summary>A number that changes whenever the pixels or the size change (to tell whether an upload is due without taking the dirty region).</summary>
    public long Revision { get; private set; }

    /// <summary>The region changed since the last <see cref="TakeDirty" /> (null: nothing).</summary>
    public AtlasRect? DirtyRegion => dirty;

    /// <summary>Takes the region changed since the last call (null: nothing changed): write it into the texture now.</summary>
    /// <returns>The region, or null.</returns>
    public AtlasRect? TakeDirty()
    {
        AtlasRect? taken = dirty;
        dirty = null;
        return taken;
    }

    /// <summary>Marks the whole atlas changed (after the texture was lost or made again).</summary>
    public void MarkAllDirty() => dirty = new AtlasRect(0, 0, Width, Height);

    /// <summary>The texels of a region, tightly packed rows from its top (what a texture write of that region takes). The region is clipped to the atlas.</summary>
    /// <param name="rect">The region.</param>
    /// <returns>The texels.</returns>
    public byte[] RegionPixels(AtlasRect rect)
    {
        AtlasRect clipped = Clip(rect);
        byte[] texels = new byte[clipped.Width * clipped.Height * Format.BytesPerPixel()];
        CopyRegionPixels(clipped, texels);
        return texels;
    }

    /// <summary>Copies the texels of a region (clipped to the atlas), tightly packed rows from its top, into <paramref name="destination" /> - without allocating.</summary>
    /// <param name="rect">The region.</param>
    /// <param name="destination">At least clipped width x height x bytes per texel bytes.</param>
    /// <returns>The bytes written.</returns>
    /// <exception cref="ArgumentException"><paramref name="destination" /> is too small.</exception>
    public int CopyRegionPixels(AtlasRect rect, Span<byte> destination)
    {
        AtlasRect clipped = Clip(rect);
        int bpp = Format.BytesPerPixel();
        int row = clipped.Width * bpp;
        int total = row * clipped.Height;
        if (destination.Length < total) throw new ArgumentException("The region needs " + total + " bytes; the destination has " + destination.Length + ".", nameof(destination));
        int stride = Width * bpp;
        for (int y = 0; y < clipped.Height; y++)
        {
            pixels.AsSpan(((clipped.Y + y) * stride) + (clipped.X * bpp), row).CopyTo(destination.Slice(y * row, row));
        }

        return total;
    }

    /// <summary>
    /// Forgets every glyph and empties every texel (the size stays; the whole atlas is dirty). Quads laid out before
    /// refer to glyphs that are gone: lay the text out again.
    /// </summary>
    public void Clear()
    {
        glyphs.Clear();
        packer.Clear();
        pixels = Filled(options.Format, Width, Height);
        MarkAllDirty();
        Revision++;
    }

    /// <summary>Glyph <paramref name="glyphId" /> of <paramref name="font" /> at an em size in pixels, on a whole pixel: rasterised and placed the first time, then taken from the atlas. Glyph 0 is the font's <c>.notdef</c> glyph.</summary>
    /// <param name="font">The font.</param>
    /// <param name="glyphId">The glyph.</param>
    /// <param name="size">The em size in pixels.</param>
    /// <returns>The glyph's place.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="font" /> is null.</exception>
    /// <exception cref="GlyphAtlasException">The size cannot be drawn, the glyph is too large, or the atlas is full.</exception>
    public AtlasGlyph Glyph(Font font, int glyphId, float size) => GlyphAtStep(font, glyphId, size, 0);

    /// <summary>
    /// The same, rasterised with its pen moved <c>step / SubpixelPositions</c> of a pixel to the right
    /// (<paramref name="step" /> 0 to SubpixelPositions - 1; larger values are taken modulo the steps).
    /// </summary>
    /// <param name="font">The font.</param>
    /// <param name="glyphId">The glyph.</param>
    /// <param name="size">The em size in pixels.</param>
    /// <param name="step">The subpixel step.</param>
    /// <returns>The glyph's place.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="font" /> is null.</exception>
    /// <exception cref="GlyphAtlasException">The size cannot be drawn, the glyph is too large, or the atlas is full.</exception>
    public AtlasGlyph GlyphAtStep(Font font, int glyphId, float size, int step)
    {
        ArgumentNullException.ThrowIfNull(font);
        int? sizeKey = SizeKey(size);
        if (!sizeKey.HasValue) throw GlyphAtlasException.InvalidSize(size);
        int steps = options.SubpixelPositions;
        step = ((step % steps) + steps) % steps;
        (long, int, int, int) key = (font.Id, glyphId, sizeKey.Value, step);
        if (glyphs.TryGetValue(key, out AtlasGlyph found)) return found;
        GlyphBitmap bitmap = GlyphRasterizer.RasterizeGlyph(font, glyphId, sizeKey.Value / 64f, step / (float)steps);
        AtlasGlyph placed = Insert(bitmap);
        glyphs[key] = placed;
        return placed;
    }

    /// <summary>
    /// Packs a bitmap the CALLER rasterised - an outline of its own through <see cref="GlyphRasterizer.RasterizeOutline" />
    /// (a synthetic box, a changed outline) - growing the atlas when it must, and writes its texels (marked dirty, as for
    /// any glyph). The atlas does NOT remember it under a key: keep the returned <see cref="AtlasGlyph" /> under a key
    /// of your own (it is not counted by <see cref="GlyphCount" />, and <see cref="Clear" /> forgets it too). An empty
    /// bitmap takes no room (an empty Rect).
    /// </summary>
    /// <param name="bitmap">The bitmap.</param>
    /// <returns>Its place.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bitmap" /> is null.</exception>
    /// <exception cref="GlyphAtlasException">The bitmap is too large, or the atlas is full.</exception>
    public AtlasGlyph InsertBitmap(GlyphBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        return Insert(bitmap);
    }

    /// <summary>The size a glyph is rasterised at for a size asked for, in 1/64 pixel; null for a size that cannot be drawn.</summary>
    /// <param name="size">The em size in pixels.</param>
    /// <returns>The key, or null.</returns>
    internal static int? SizeKey(float size)
    {
        if (!float.IsFinite(size) || size <= 0f || size > GlyphRasterizer.MaxRasterSize) return null;
        return Math.Max((int)MathF.Round(size * 64f, MidpointRounding.AwayFromZero), 1);
    }

    /// <summary>Packs a bitmap (growing the atlas when it must) and writes its texels.</summary>
    private AtlasGlyph Insert(GlyphBitmap bitmap)
    {
        if (bitmap.IsEmpty) return new AtlasGlyph(default, bitmap.Left, bitmap.Top);
        int w = bitmap.Width + options.Padding;
        int h = bitmap.Height + options.Padding;
        if (w > options.MaxWidth || h > options.MaxHeight) throw GlyphAtlasException.GlyphTooLarge(w, h, options.MaxWidth, options.MaxHeight);
        (int X, int Y) at;
        while (true)
        {
            (int X, int Y)? place = packer.Place(w, h);
            if (place.HasValue)
            {
                at = place.Value;
                break;
            }

            int width = Width;
            int height = Height;
            if (w > width && width < options.MaxWidth) width = Doubled(width, options.MaxWidth);
            else if (height < options.MaxHeight) height = Doubled(height, options.MaxHeight);
            else if (width < options.MaxWidth) width = Doubled(width, options.MaxWidth);
            else throw GlyphAtlasException.Full(Width, Height, glyphs.Count);

            // A size whose pixel buffer no .NET array can hold counts as full (very large MaxWidth / MaxHeight).
            if (!BufferFits(Format, width, height)) throw GlyphAtlasException.Full(Width, Height, glyphs.Count);
            Grow(width, height);
        }

        Write(at.X, at.Y, bitmap);
        return new AtlasGlyph(new AtlasRect(at.X, at.Y, bitmap.Width, bitmap.Height), bitmap.Left, bitmap.Top);
    }

    /// <summary>Grows the pixel buffer to a new size, keeping every texel where it is.</summary>
    private void Grow(int width, int height)
    {
        int bpp = Format.BytesPerPixel();
        byte[] grown = Filled(Format, width, height);
        int oldStride = Width * bpp;
        int newStride = width * bpp;
        for (int y = 0; y < Height; y++) Array.Copy(pixels, y * oldStride, grown, y * newStride, oldStride);
        pixels = grown;
        Width = width;
        Height = height;
        packer.Grow(width, height);
        MarkAllDirty();
        Revision++;
    }

    /// <summary>Writes a bitmap's texels at (x, y) and marks them dirty.</summary>
    private void Write(int x, int y, GlyphBitmap bitmap)
    {
        int bpp = Format.BytesPerPixel();
        int stride = Width * bpp;
        for (int row = 0; row < bitmap.Height; row++)
        {
            for (int column = 0; column < bitmap.Width; column++)
            {
                byte coverage = bitmap.Coverage[(row * bitmap.Width) + column];
                int at = ((y + row) * stride) + ((x + column) * bpp);
                switch (Format)
                {
                    case AtlasPixelFormat.Alpha8:
                        pixels[at] = coverage;
                        break;
                    case AtlasPixelFormat.Rgba8:
                        pixels[at] = 255;
                        pixels[at + 1] = 255;
                        pixels[at + 2] = 255;
                        pixels[at + 3] = coverage;
                        break;
                    default:
                        pixels[at] = coverage;
                        pixels[at + 1] = coverage;
                        pixels[at + 2] = coverage;
                        pixels[at + 3] = coverage;
                        break;
                }
            }
        }

        AtlasRect rect = new AtlasRect(x, y, bitmap.Width, bitmap.Height);
        dirty = dirty.HasValue ? dirty.Value.Union(rect) : rect;
        Revision++;
    }

    private AtlasRect Clip(AtlasRect rect)
    {
        int x0 = Math.Clamp(rect.X, 0, Width);
        int y0 = Math.Clamp(rect.Y, 0, Height);
        int x1 = (int)Math.Clamp((long)rect.X + Math.Max(rect.Width, 0), x0, Width);
        int y1 = (int)Math.Clamp((long)rect.Y + Math.Max(rect.Height, 0), y0, Height);
        return new AtlasRect(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>True when a pixel buffer of <paramref name="width" /> x <paramref name="height" /> texels of <paramref name="format" /> fits in one .NET array (the sizes multiplied without overflowing).</summary>
    /// <param name="format">The texel format.</param>
    /// <param name="width">The width in texels.</param>
    /// <param name="height">The height in texels.</param>
    /// <returns>True when it fits.</returns>
    internal static bool BufferFits(AtlasPixelFormat format, int width, int height) =>
        width >= 0 && height >= 0 && (long)width * height * format.BytesPerPixel() <= Array.MaxLength;

    /// <summary>Twice <paramref name="size" />, at most <paramref name="max" /> (without overflowing).</summary>
    private static int Doubled(int size, int max) => (int)Math.Min((long)size * 2, max);

    /// <summary>A buffer of empty texels.</summary>
    private static byte[] Filled(AtlasPixelFormat format, int width, int height)
    {
        byte[] buffer = new byte[width * height * format.BytesPerPixel()];
        if (format == AtlasPixelFormat.Rgba8)
        {
            for (int at = 0; at < buffer.Length; at += 4)
            {
                buffer[at] = 255;
                buffer[at + 1] = 255;
                buffer[at + 2] = 255;
            }
        }

        return buffer;
    }
}
