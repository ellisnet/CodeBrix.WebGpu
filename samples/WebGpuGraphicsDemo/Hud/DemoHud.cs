using System;
using System.Collections.Generic;
using System.Drawing;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using CodeBrix.WebGpu.Graphics.Text;
using WebGpuGraphicsDemo.Scenes;

namespace WebGpuGraphicsDemo.Hud;

/// <summary>
/// The heads-up display, all of it sprite-batch panels and atlas text: the scene's title, what to look at and its
/// keys (top left), the list of scenes with the current one marked (top right) and the frame timer's line with the
/// scene's figures (bottom left).
/// </summary>
internal static class DemoHud
{
    private static readonly Dictionary<(long Font, string Line, float Size, float Room), List<string>> Wrapped = new Dictionary<(long, string, float, float), List<string>>();

    /// <summary>The panels' fill.</summary>
    public static readonly Color4 Panel = new Color4(0.04f, 0.05f, 0.08f, 0.72f);

    /// <summary>The accent colour (titles, the current scene).</summary>
    public static readonly Color4 Accent = Color4.FromHex("#FFC857");

    /// <summary>Dim text.</summary>
    public static readonly Color4 Dim = new Color4(0.72f, 0.76f, 0.82f, 1f);

    /// <summary>The text scale for a target height (1 at 600 pixels).</summary>
    /// <param name="height">The height.</param>
    /// <returns>The scale.</returns>
    public static float Scale(int height) => Math.Clamp(height / 600f, 0.85f, 2.5f);

    /// <summary>Draws the HUD.</summary>
    /// <param name="batch">A batch between Begin and End.</param>
    /// <param name="text">The text.</param>
    /// <param name="scene">The current scene.</param>
    /// <param name="sceneIndex">Its index in the catalogue.</param>
    /// <param name="width">The target width.</param>
    /// <param name="height">The target height.</param>
    /// <param name="bottomLines">The frame timer's line and the scene's figures.</param>
    /// <param name="paused">The scene clock is paused.</param>
    public static void Draw(SpriteBatch batch, HudText text, DemoScene scene, int sceneIndex, int width, int height, IReadOnlyList<string> bottomLines, bool paused)
    {
        float s = Scale(height);
        float pad = MathF.Round(10 * s);

        // Top right: the scenes.
        List<(Font, string, float, Color4)> list = new List<(Font, string, float, Color4)>();
        for (int index = 0; index < SceneCatalog.All.Count; index++)
        {
            bool current = index == sceneIndex;
            list.Add((current ? text.Bold : text.Regular, (current ? "> " : "   ") + SceneCatalog.All[index].Title, MathF.Round(12 * s), current ? Accent : Dim));
        }

        float listWidth = BlockWidth(text, list);
        DrawBlock(batch, text, list, new Vector2(width - listWidth - (3 * pad), pad), pad);

        // Top left: the title, the legend, the keys - wrapped to the room left of the list.
        float room = Math.Max(240f, width - listWidth - (7 * pad));
        List<(Font Font, string Text, float Size, Color4 Color)> lines = new List<(Font, string, float, Color4)>
        {
            (text.Bold, (sceneIndex + 1) + " / " + SceneCatalog.All.Count + "   " + scene.Title + (paused ? "   (paused)" : string.Empty), MathF.Round(19 * s), Accent),
        };
        foreach (string line in scene.Legend) Wrap(text, lines, text.Regular, line, MathF.Round(14 * s), Color4.White, room);
        if (scene.Controls != null) Wrap(text, lines, text.Regular, scene.Controls, MathF.Round(13 * s), Dim, room);
        Wrap(text, lines, text.Regular, "Left / Right: scene    Space: pause    H: HUD    Esc: quit", MathF.Round(12 * s), Dim, room);
        DrawBlock(batch, text, lines, new Vector2(pad, pad), pad);

        // Bottom left: timings and figures.
        List<(Font, string, float, Color4)> bottom = new List<(Font, string, float, Color4)>();
        foreach (string line in bottomLines) bottom.Add((text.Regular, line, MathF.Round(13 * s), Color4.White));
        float bottomHeight = BlockHeight(text, bottom) + (2 * pad);
        DrawBlock(batch, text, bottom, new Vector2(pad, height - bottomHeight - pad), pad);
    }

    /// <summary>Adds a line, broken at spaces into as many lines as it takes to stay within <paramref name="room" /> pixels (worked out once per line and width).</summary>
    private static void Wrap(HudText text, List<(Font Font, string Text, float Size, Color4 Color)> lines, Font font, string line, float size, Color4 color, float room)
    {
        (long, string, float, float) key = (font.Id, line, size, room);
        if (!Wrapped.TryGetValue(key, out List<string> parts))
        {
            parts = new List<string>();
            string current = string.Empty;
            foreach (string word in line.Split(' '))
            {
                string candidate = current.Length == 0 ? word : current + " " + word;
                if (current.Length > 0 && font.MeasureText(candidate, size).Width > room)
                {
                    parts.Add(current);
                    current = "   " + word;
                }
                else
                {
                    current = candidate;
                }
            }

            parts.Add(current);
            if (Wrapped.Count > 500) Wrapped.Clear();
            Wrapped[key] = parts;
        }

        foreach (string part in parts) lines.Add((font, part, size, color));
    }

    private static float BlockWidth(HudText text, List<(Font Font, string Text, float Size, Color4 Color)> lines)
    {
        float widest = 0;
        foreach ((Font font, string line, float size, Color4 _) in lines) widest = Math.Max(widest, text.Layout(font, line, size).Metrics.Width);
        return widest;
    }

    private static float BlockHeight(HudText text, List<(Font Font, string Text, float Size, Color4 Color)> lines)
    {
        float total = 0;
        foreach ((Font font, string _, float size, Color4 _) in lines) total += MathF.Round(font.GetMetrics(size).LineHeight);
        return total;
    }

    private static void DrawBlock(SpriteBatch batch, HudText text, List<(Font Font, string Text, float Size, Color4 Color)> lines, Vector2 topLeft, float pad)
    {
        if (lines.Count == 0) return;
        RectangleF panel = new RectangleF(topLeft.X, topLeft.Y, BlockWidth(text, lines) + (2 * pad), BlockHeight(text, lines) + (2 * pad));
        batch.FillRectangle(panel, Panel);
        float y = topLeft.Y + pad;
        foreach ((Font font, string line, float size, Color4 color) in lines)
        {
            text.Draw(font, line, size, new Vector2(topLeft.X + pad, y), color);
            y += MathF.Round(font.GetMetrics(size).LineHeight);
        }
    }
}
