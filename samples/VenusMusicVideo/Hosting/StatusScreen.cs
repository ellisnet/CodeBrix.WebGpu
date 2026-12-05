using System;
using System.Globalization;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using SkiaSharp;
using VenusMusicVideo.Rendering;

namespace VenusMusicVideo.Hosting;

/// <summary>
/// The first-run screen: what is being downloaded or built, with progress bars. SkiaSharp draws the bars; the text is
/// CodeBrix.WebGpu.Graphics text, queued here and drawn over them by the caller (<see cref="VenusRenderer.FlushText" />).
/// </summary>
internal static class StatusScreen
{
    /// <summary>Draws the screen onto a black frame.</summary>
    public static void Draw(SKCanvas canvas, TextLayer text, int width, int height, string title, string detail, double? step, double? overall)
    {
        float scale = width / 1080f;
        float left = 90 * scale;
        float barWidth = width - (2 * left);
        float y = height * 0.42f;
        Color4 warm = Color4.FromBytes(255, 196, 120);
        Color4 light = Color4.FromBytes(240, 226, 214);
        Color4 dim = Color4.FromBytes(150, 130, 140);
        using SKPaint track = new SKPaint { Color = new SKColor(48, 30, 44), IsAntialias = true };
        using SKPaint bar = new SKPaint { Color = new SKColor(255, 120, 60), IsAntialias = true };
        using SKPaint overallBar = new SKPaint { Color = new SKColor(200, 70, 150), IsAntialias = true };
        void Line(string line, float size, Color4 color, float baseline) => text.Draw(text.Layout(text.Regular, line, size), new Vector2(left, baseline), color);

        Line("Venus", 46 * scale, warm, y);
        y += 64 * scale;
        Line(title + "...", 30 * scale, light, y);
        y += 30 * scale;
        if (step.HasValue)
        {
            DrawBar(canvas, left, y, barWidth, 14 * scale, step.Value, track, bar);
            y += 48 * scale;
        }

        if (detail != null)
        {
            Line(detail, 24 * scale, dim, y);
            y += 60 * scale;
        }

        if (overall.HasValue)
        {
            Line(string.Format(CultureInfo.InvariantCulture, "First run: preparing the planet  ·  {0:0}%", overall.Value * 100), 24 * scale, dim, y);
            y += 20 * scale;
            DrawBar(canvas, left, y, barWidth, 8 * scale, overall.Value, track, overallBar);
        }

        Line("Magellan data: NASA / JPL / USGS  ·  place names: IAU / USGS", 24 * scale, dim, height - (90 * scale));
        Line("Esc quits (a partial download is discarded)", 24 * scale, dim, height - (54 * scale));
    }

    private static void DrawBar(SKCanvas canvas, float x, float y, float width, float height, double fraction, SKPaint track, SKPaint fill)
    {
        float radius = height / 2;
        canvas.DrawRoundRect(SKRect.Create(x, y, width, height), radius, radius, track);
        float w = (float)(width * Math.Clamp(fraction, 0, 1));
        if (w > 0.5f) canvas.DrawRoundRect(SKRect.Create(x, y, Math.Max(w, height), height), radius, radius, fill);
    }
}
