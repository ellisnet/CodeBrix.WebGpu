using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using CodeBrix.WebGpu.Graphics.Text;

namespace WebGpuModelViewer.Hud;

/// <summary>
/// The viewer's text, drawn with CodeBrix.WebGpu.Graphics' own text: Roboto Mono Bold (the statistics) and Roboto
/// (the overlay panel) read from the sample's font files - never a system font - ONE glyph atlas for every string, and
/// <see cref="SpriteBatch.DrawText(GpuTexture, TextQuads, Vector2, Color4)" />. Strings are laid out when asked for
/// (and kept while they stay the same); the draws are collected and made by <see cref="Flush" />, after the atlas
/// texture has received any glyph that was new - so all the HUD text and shapes are still one sprite batch.
/// </summary>
internal sealed class HudText : IDisposable
{
    private readonly GraphicsContext context;
    private readonly GlyphAtlas atlas = new GlyphAtlas();
    private readonly Dictionary<(long Font, string Text, float Size), TextQuads> layouts = new Dictionary<(long, string, float), TextQuads>();
    private readonly List<(TextQuads Quads, Vector2 Origin, Color4 Color)> pending = new List<(TextQuads, Vector2, Color4)>();
    private readonly List<GpuTexture> retired = new List<GpuTexture>();
    private SpriteBatch lastBatch;
    private GpuTexture texture;

    /// <summary>Reads the fonts from the Assets folder.</summary>
    /// <param name="context">The context.</param>
    /// <param name="assets">The Assets folder (fonts-roboto-mono/ and fonts-roboto/ in it).</param>
    public HudText(GraphicsContext context, string assets)
    {
        this.context = context;
        MonoBold = Font.FromFile(Path.Combine(assets, "fonts-roboto-mono", "RobotoMono-Bold.ttf"));
        Bold = Font.FromFile(Path.Combine(assets, "fonts-roboto", "Roboto-Bold.ttf"));
        Regular = Font.FromFile(Path.Combine(assets, "fonts-roboto", "Roboto-Regular.ttf"));
    }

    /// <summary>Roboto Mono Bold.</summary>
    public Font MonoBold { get; }

    /// <summary>Roboto Bold.</summary>
    public Font Bold { get; }

    /// <summary>Roboto Regular.</summary>
    public Font Regular { get; }

    /// <summary>Lays a string out (once; the same font, text and size give the same quads again).</summary>
    /// <param name="font">The font.</param>
    /// <param name="text">The text.</param>
    /// <param name="size">The size in pixels.</param>
    /// <returns>The quads (Metrics.Width is the width).</returns>
    public TextQuads Layout(Font font, string text, float size)
    {
        (long, string, float) key = (font.Id, text, size);
        if (layouts.TryGetValue(key, out TextQuads quads)) return quads;

        // The numbers change every frame: forget old strings now and then (their glyphs stay in the atlas).
        if (layouts.Count > 2000) layouts.Clear();
        quads = atlas.LayoutText(font, text, size);
        layouts[key] = quads;
        return quads;
    }

    /// <summary>Queues a string with its top-left corner at <paramref name="topLeft" />.</summary>
    /// <param name="font">The font.</param>
    /// <param name="text">The text.</param>
    /// <param name="size">The size in pixels.</param>
    /// <param name="topLeft">The top-left corner of its line box.</param>
    /// <param name="color">The colour.</param>
    public void Draw(Font font, string text, float size, Vector2 topLeft, Color4 color)
    {
        TextQuads quads = Layout(font, text, size);
        DrawAtBaseline(quads, new Vector2(topLeft.X, topLeft.Y + quads.Metrics.Ascent), color);
    }

    /// <summary>Queues laid-out quads with their origin (the start of the first baseline) at a point, rounded to a whole pixel.</summary>
    /// <param name="quads">The quads.</param>
    /// <param name="origin">The origin.</param>
    /// <param name="color">The colour.</param>
    public void DrawAtBaseline(TextQuads quads, Vector2 origin, Color4 color) => pending.Add((quads, new Vector2(MathF.Round(origin.X), MathF.Round(origin.Y)), color));

    /// <summary>Uploads what is new in the atlas (making the texture again after a growth) and makes the queued draws.</summary>
    /// <param name="batch">A batch between Begin and End (AlphaBlend: the atlas is white with straight alpha).</param>
    public void Flush(SpriteBatch batch)
    {
        lastBatch = batch;
        if (texture == null || texture.Width != atlas.Width || texture.Height != atlas.Height)
        {
            if (texture != null)
            {
                // Draws queued earlier in this frame may still use the old texture: it goes after the frame.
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
