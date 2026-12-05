using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using CodeBrix.WebGpu.Graphics.Text;

namespace VenusMusicVideo.Rendering;

/// <summary>
/// The video's and the preview's text, drawn with CodeBrix.WebGpu.Graphics' own text: Roboto (Regular and Bold) read
/// from the sample's font files in assets/fonts-roboto - never a system font - ONE glyph atlas for every string, and
/// the sprite batch. Text is queued while SkiaSharp draws the shapes it belongs to (the labels' lines, the panels);
/// <see cref="Flush" /> then draws it in a WebGPU pass of its own on the same texture, on top of what SkiaSharp drew.
/// The atlas keeps four horizontal subpixel steps, for even letter spacing; each string's origin goes on a whole
/// pixel (where atlas text is crisp).
/// </summary>
internal sealed class TextLayer : IDisposable
{
    private readonly GraphicsContext context;
    private readonly GlyphAtlas atlas = new GlyphAtlas(new GlyphAtlasOptions { Width = 1024, Height = 1024, MaxWidth = 4096, MaxHeight = 4096, SubpixelPositions = 4 });
    private readonly Dictionary<(long Font, string Text, float Size), TextQuads> layouts = new Dictionary<(long, string, float), TextQuads>();
    private readonly List<(TextQuads Quads, Vector2 Origin, Color4 Color)> pending = new List<(TextQuads, Vector2, Color4)>();
    private readonly List<GpuTexture> retired = new List<GpuTexture>();
    private SpriteBatch lastBatch;
    private GpuTexture texture;

    /// <summary>Reads the fonts.</summary>
    /// <param name="context">The context.</param>
    /// <param name="fontFolder">The folder holding Roboto-Regular.ttf and Roboto-Bold.ttf.</param>
    public TextLayer(GraphicsContext context, string fontFolder)
    {
        this.context = context;
        Regular = Font.FromFile(Path.Combine(fontFolder, "Roboto-Regular.ttf"));
        Bold = Font.FromFile(Path.Combine(fontFolder, "Roboto-Bold.ttf"));
    }

    /// <summary>Roboto Regular.</summary>
    public Font Regular { get; }

    /// <summary>Roboto Bold.</summary>
    public Font Bold { get; }

    /// <summary>True when text is waiting for <see cref="Flush" />.</summary>
    public bool HasPending => pending.Count > 0;

    /// <summary>Lays a string out (once; the same font, text and size give the same quads again).</summary>
    /// <param name="font">The font.</param>
    /// <param name="text">The text.</param>
    /// <param name="size">The size in pixels.</param>
    /// <returns>The quads (Metrics.Width is the advance width).</returns>
    public TextQuads Layout(Font font, string text, float size)
    {
        (long, string, float) key = (font.Id, text, size);
        if (layouts.TryGetValue(key, out TextQuads quads)) return quads;
        if (layouts.Count > 2000) layouts.Clear();
        try
        {
            quads = atlas.LayoutText(font, text, size);
        }
        catch (GlyphAtlasException exception) when (exception.Error == GlyphAtlasError.Full)
        {
            atlas.Clear();
            layouts.Clear();
            pending.Clear();
            quads = atlas.LayoutText(font, text, size);
        }

        layouts[key] = quads;
        return quads;
    }

    /// <summary>Queues laid-out text with its origin (the start of the first baseline) at a point.</summary>
    /// <param name="quads">The quads.</param>
    /// <param name="origin">The origin (rounded to a whole pixel).</param>
    /// <param name="color">The colour.</param>
    public void Draw(TextQuads quads, Vector2 origin, Color4 color) => pending.Add((quads, new Vector2(MathF.Round(origin.X), MathF.Round(origin.Y)), color));

    /// <summary>
    /// Queues text with a dark halo round it - the text drawn eight times, a few pixels out in every direction, in
    /// the halo colour, then once in its own - what keeps a label legible over the bright and the dark parts of the
    /// planet (SkiaSharp drew a stroked outline under the text for the same purpose).
    /// </summary>
    /// <param name="quads">The quads.</param>
    /// <param name="origin">The origin.</param>
    /// <param name="color">The text colour.</param>
    /// <param name="halo">The halo colour (its alpha is per copy).</param>
    /// <param name="radius">How far the halo reaches, in pixels.</param>
    public void DrawWithHalo(TextQuads quads, Vector2 origin, Color4 color, Color4 halo, float radius)
    {
        for (int index = 0; index < 8; index++)
        {
            float angle = index * MathF.PI / 4f;
            Draw(quads, origin + new Vector2(MathF.Round(MathF.Cos(angle) * radius), MathF.Round(MathF.Sin(angle) * radius)), halo);
        }

        Draw(quads, origin, color);
    }

    /// <summary>Uploads what is new in the atlas (making the texture again after a growth) and draws the queued text.</summary>
    /// <param name="batch">A batch between Begin and End (AlphaBlend).</param>
    public void Flush(SpriteBatch batch)
    {
        lastBatch = batch;
        if (texture == null || texture.Width != atlas.Width || texture.Height != atlas.Height)
        {
            if (texture != null)
            {
                batch.Forget(texture);
                retired.Add(texture);
            }

            texture = atlas.CreateTexture(context, "text atlas");
        }
        else
        {
            atlas.UploadTo(texture);
        }

        foreach ((TextQuads quads, Vector2 origin, Color4 color) in pending) batch.DrawText(texture, quads, origin, color);
        pending.Clear();
    }

    /// <summary>Releases the textures an atlas growth replaced (after the frame that drew with them was submitted).</summary>
    public void FrameDone()
    {
        foreach (GpuTexture old in retired)
        {
            // Draws queued before the growth made the batch keep a bind group for the old texture again: drop it too,
            // or the group would hold the old texture's memory for as long as the batch lives.
            lastBatch?.Forget(old);
            old.Dispose();
        }

        retired.Clear();
    }

    /// <summary>Releases the atlas textures.</summary>
    public void Dispose()
    {
        FrameDone();
        texture?.Dispose();
    }
}
