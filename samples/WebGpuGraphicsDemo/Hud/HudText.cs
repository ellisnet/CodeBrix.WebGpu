using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using CodeBrix.WebGpu.Graphics.Text;

namespace WebGpuGraphicsDemo.Hud;

/// <summary>
/// The demo's on-screen text, drawn with CodeBrix.WebGpu.Graphics' own text: Roboto read from the sample's font files
/// (no system font), ONE glyph atlas shared by every string, and <see cref="SpriteBatch.DrawText(GpuTexture, TextQuads, Vector2, Color4)" />.
/// Strings are laid out when asked for (and kept while they stay the same); the draws are collected and made by
/// <see cref="Flush" />, after the atlas texture has received the glyphs that were new since the last flush - so text
/// always finds its glyphs on the GPU, even when the atlas had to grow. Flushing twice in one batch keeps the order:
/// the scene's labels first, the HUD on top.
/// </summary>
internal sealed class HudText : IDisposable
{
    private readonly GraphicsContext context;
    private readonly GlyphAtlas atlas;
    private readonly Dictionary<(long Font, string Text, float Size), TextQuads> layouts = new Dictionary<(long, string, float), TextQuads>();
    private readonly List<(TextQuads Quads, Vector2 Origin, Color4 Color)> pending = new List<(TextQuads, Vector2, Color4)>();
    private readonly List<GpuTexture> retired = new List<GpuTexture>();
    private SpriteBatch lastBatch;
    private GpuTexture texture;

    /// <summary>Reads the fonts and creates the atlas.</summary>
    /// <param name="context">The context.</param>
    /// <param name="fontFolder">The folder holding Roboto-Regular.ttf and Roboto-Bold.ttf.</param>
    public HudText(GraphicsContext context, string fontFolder)
    {
        this.context = context;
        Regular = Font.FromFile(Path.Combine(fontFolder, "Roboto-Regular.ttf"));
        Bold = Font.FromFile(Path.Combine(fontFolder, "Roboto-Bold.ttf"));

        // Four horizontal subpixel steps: even letter spacing at small HUD sizes.
        atlas = new GlyphAtlas(new GlyphAtlasOptions { Width = 1024, Height = 1024, MaxWidth = 4096, MaxHeight = 4096, SubpixelPositions = 4 });
    }

    /// <summary>Roboto Regular.</summary>
    public Font Regular { get; }

    /// <summary>Roboto Bold.</summary>
    public Font Bold { get; }

    /// <summary>Lays a string out (once; later calls with the same font, text and size return the same quads).</summary>
    /// <param name="font">The font.</param>
    /// <param name="text">The text (may hold line breaks).</param>
    /// <param name="size">The size in pixels.</param>
    /// <returns>The quads.</returns>
    public TextQuads Layout(Font font, string text, float size)
    {
        (long, string, float) key = (font.Id, text, size);
        if (layouts.TryGetValue(key, out TextQuads quads)) return quads;
        if (layouts.Count > 4000) layouts.Clear();
        try
        {
            quads = atlas.LayoutText(font, text, size);
        }
        catch (GlyphAtlasException exception) when (exception.Error == GlyphAtlasError.Full)
        {
            // Every glyph is laid out again from an empty atlas (what the exception's message advises).
            atlas.Clear();
            layouts.Clear();
            pending.Clear();
            quads = atlas.LayoutText(font, text, size);
        }

        layouts[key] = quads;
        return quads;
    }

    /// <summary>The atlas quads of a laid-out paragraph (alignment included; origin = the box's left edge on the first baseline).</summary>
    /// <param name="font">The font it was laid out with.</param>
    /// <param name="paragraph">The paragraph.</param>
    /// <returns>The quads.</returns>
    public TextQuads ParagraphQuads(Font font, Paragraph paragraph)
    {
        try
        {
            return atlas.ParagraphQuads(font, paragraph);
        }
        catch (GlyphAtlasException exception) when (exception.Error == GlyphAtlasError.Full)
        {
            atlas.Clear();
            layouts.Clear();
            pending.Clear();
            return atlas.ParagraphQuads(font, paragraph);
        }
    }

    /// <summary>Queues a string with its TOP-LEFT corner at <paramref name="topLeft" /> (the origin is moved down by the ascent).</summary>
    /// <param name="font">The font.</param>
    /// <param name="text">The text.</param>
    /// <param name="size">The size in pixels.</param>
    /// <param name="topLeft">The top-left corner of the first line's box.</param>
    /// <param name="color">The colour.</param>
    /// <returns>The quads (Metrics.Width is the width).</returns>
    public TextQuads Draw(Font font, string text, float size, Vector2 topLeft, Color4 color)
    {
        TextQuads quads = Layout(font, text, size);
        DrawAtOrigin(quads, new Vector2(topLeft.X, topLeft.Y + quads.Metrics.Ascent), color);
        return quads;
    }

    /// <summary>
    /// Queues a string with a dark copy one pixel down and right under it - a drop shadow that keeps light text
    /// legible over a bright picture.
    /// </summary>
    /// <param name="font">The font.</param>
    /// <param name="text">The text.</param>
    /// <param name="size">The size.</param>
    /// <param name="topLeft">The top-left corner.</param>
    /// <param name="color">The colour.</param>
    /// <returns>The quads.</returns>
    public TextQuads DrawShadowed(Font font, string text, float size, Vector2 topLeft, Color4 color)
    {
        TextQuads quads = Layout(font, text, size);
        Vector2 origin = new Vector2(topLeft.X, topLeft.Y + quads.Metrics.Ascent);
        DrawAtOrigin(quads, origin + Vector2.One, new Color4(0f, 0f, 0f, 0.75f * color.A));
        DrawAtOrigin(quads, origin, color);
        return quads;
    }

    /// <summary>Queues laid-out quads with their ORIGIN (the first baseline's start) at a point; it is rounded to a whole pixel.</summary>
    /// <param name="quads">The quads.</param>
    /// <param name="origin">The origin.</param>
    /// <param name="color">The colour.</param>
    public void DrawAtOrigin(TextQuads quads, Vector2 origin, Color4 color) => pending.Add((quads, new Vector2(MathF.Round(origin.X), MathF.Round(origin.Y)), color));

    /// <summary>Uploads what is new in the atlas (making the texture again after a growth) and makes the queued draws.</summary>
    /// <param name="batch">A batch between Begin and End (AlphaBlend: the atlas is white with straight alpha).</param>
    public void Flush(SpriteBatch batch)
    {
        lastBatch = batch;
        if (texture == null || texture.Width != atlas.Width || texture.Height != atlas.Height)
        {
            if (texture != null)
            {
                // Draws already queued this frame may still use the old texture: it is released after the frame.
                batch.Forget(texture);
                retired.Add(texture);
            }

            texture = atlas.CreateTexture(context, "hud glyph atlas");
        }
        else
        {
            atlas.UploadTo(texture);
        }

        foreach ((TextQuads quads, Vector2 origin, Color4 color) in pending) batch.DrawText(texture, quads, origin, color);
        pending.Clear();
    }

    /// <summary>Releases the textures an atlas growth replaced (call after the frame was submitted).</summary>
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
