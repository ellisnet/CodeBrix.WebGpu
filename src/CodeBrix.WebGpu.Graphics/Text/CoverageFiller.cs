using System;
using System.Collections.Generic;
using System.Numerics;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>
/// The scanline polygon filler that turns glyph outlines (already flattened to polygons in bitmap pixels, y down) into
/// COVERAGE: one byte a pixel, 0 nothing to 255 fully inside, NON-ZERO winding (overlapping contours of one direction
/// count once; a contour wound the other way cuts a hole). Each pixel row is sampled on several sub-lines; on each
/// sub-line the horizontal span coverage is exact (analytic), so vertical edges and subpixel offsets come out exact
/// and horizontal edges to 1/<see cref="SubsampleCount" /> of a pixel.
/// </summary>
internal static class CoverageFiller
{
    /// <summary>Sub-lines sampled per pixel row (16: an edge's height to 1/16 of a pixel - enough for text at 9 px and up).</summary>
    public const int SubsampleCount = 16;

    private struct Edge
    {
        public float X;          //X at the current subsample line
        public float StepX;      //X advance per subsample line
        public int EndSubline;   //First subsample line index NOT covered by this edge
        public int Winding;      //+1 downward, -1 upward
    }

    /// <summary>Fills polygons (closed implicitly) into a new coverage bitmap.</summary>
    /// <param name="width">The bitmap width, pixels.</param>
    /// <param name="height">The bitmap height, pixels.</param>
    /// <param name="polygons">The polygons, in bitmap pixels (x right, y down).</param>
    /// <returns><paramref name="width" /> x <paramref name="height" /> bytes of coverage, rows from the top.</returns>
    public static byte[] Fill(int width, int height, List<List<Vector2>> polygons)
    {
        byte[] coverage = new byte[width * height];
        Scan(width, height, polygons, (row, values, minX, maxX) =>
        {
            int rowOffset = row * width;
            for (int x = minX; x <= maxX; x++)
            {
                // The accumulated coverage can exceed 1 where contours overlap (non-zero fill).
                float value = Math.Min(Math.Abs(values[x]), 1f);
                coverage[rowOffset + x] = (byte)((value * 255f) + 0.5f);
            }
        });
        return coverage;
    }

    private static void Scan(int width, int height, List<List<Vector2>> polygons, Action<int, float[], int, int> emitRow)
    {
        if (polygons.Count == 0 || width < 1 || height < 1) { return; }

        int totalSublines = height * SubsampleCount;

        //Collect the edges of every polygon, bucketed by the first subsample line they cover
        var edges = new List<(int StartSubline, Edge Edge)>();
        float maxYf = float.MinValue;

        foreach (List<Vector2> polygon in polygons)
        {
            for (int i = 0; i < polygon.Count; i++)
            {
                Vector2 from = polygon[i];
                Vector2 to = polygon[(i + 1) % polygon.Count];
                if (from.Y == to.Y) { continue; } //Horizontal edges never cross a scanline

                int winding = from.Y < to.Y ? 1 : -1;
                Vector2 top = winding > 0 ? from : to;
                Vector2 bottom = winding > 0 ? to : from;

                maxYf = Math.Max(maxYf, bottom.Y);

                //Subsample line k samples at y = (k + 0.5) / SubsampleCount
                int startSubline = (int)MathF.Ceiling((top.Y * SubsampleCount) - 0.5f);
                int endSubline = (int)MathF.Ceiling((bottom.Y * SubsampleCount) - 0.5f);
                int clippedStart = Math.Max(startSubline, 0);
                endSubline = Math.Min(endSubline, totalSublines);
                if (clippedStart >= endSubline) { continue; }

                float inverseSlope = (bottom.X - top.X) / (bottom.Y - top.Y);
                float firstY = (clippedStart + 0.5f) / SubsampleCount;
                edges.Add((clippedStart, new Edge
                {
                    X = top.X + ((firstY - top.Y) * inverseSlope),
                    StepX = inverseSlope / SubsampleCount,
                    EndSubline = endSubline,
                    Winding = winding,
                }));
            }
        }

        if (edges.Count == 0) { return; }
        edges.Sort((a, b) => a.StartSubline.CompareTo(b.StartSubline));

        int firstRow = edges[0].StartSubline / SubsampleCount;
        int lastRow = Math.Min(height - 1, (int)MathF.Floor(maxYf));
        if (lastRow < firstRow) { return; }

        var active = new List<Edge>();
        var crossings = new List<(float X, int Winding)>();
        var coverage = new float[width];
        float subWeight = 1f / SubsampleCount;
        int nextEdgeIndex = 0;
        int rowMinX = width;
        int rowMaxX = -1;

        for (int row = firstRow; row <= lastRow; row++)
        {
            for (int sub = 0; sub < SubsampleCount; sub++)
            {
                int subline = (row * SubsampleCount) + sub;

                while (nextEdgeIndex < edges.Count && edges[nextEdgeIndex].StartSubline <= subline)
                {
                    active.Add(edges[nextEdgeIndex].Edge);
                    nextEdgeIndex++;
                }

                if (active.Count > 0)
                {
                    crossings.Clear();
                    for (int i = active.Count - 1; i >= 0; i--)
                    {
                        Edge edge = active[i];
                        if (edge.EndSubline <= subline)
                        {
                            active.RemoveAt(i);
                            continue;
                        }
                        crossings.Add((edge.X, edge.Winding));
                        edge.X += edge.StepX;
                        active[i] = edge;
                    }

                    if (crossings.Count > 1)
                    {
                        crossings.Sort((a, b) => a.X.CompareTo(b.X));

                        int winding = 0;
                        for (int i = 0; i < crossings.Count - 1; i++)
                        {
                            winding += crossings[i].Winding;
                            if (winding == 0) { continue; } //Non-zero fill

                            AddSpan(coverage, width, crossings[i].X, crossings[i + 1].X, subWeight,
                                ref rowMinX, ref rowMaxX);
                        }
                    }
                }
            }

            if (rowMaxX >= rowMinX)
            {
                emitRow(row, coverage, rowMinX, rowMaxX);
                Array.Clear(coverage, rowMinX, rowMaxX - rowMinX + 1);
                rowMinX = width;
                rowMaxX = -1;
            }
        }
    }

    private static void AddSpan(float[] coverage, int width, float spanStart, float spanEnd, float weight,
        ref int rowMinX, ref int rowMaxX)
    {
        if (spanEnd <= 0 || spanStart >= width) { return; }
        spanStart = Math.Max(spanStart, 0);
        spanEnd = Math.Min(spanEnd, width);
        if (spanEnd <= spanStart) { return; }

        int firstPixel = (int)spanStart;
        int lastPixel = (int)MathF.Ceiling(spanEnd) - 1;
        if (lastPixel >= width) { lastPixel = width - 1; }
        if (lastPixel < firstPixel) { lastPixel = firstPixel; }

        if (firstPixel == lastPixel)
        {
            coverage[firstPixel] += (spanEnd - spanStart) * weight;
        }
        else
        {
            coverage[firstPixel] += (firstPixel + 1 - spanStart) * weight;
            for (int i = firstPixel + 1; i < lastPixel; i++)
            {
                coverage[i] += weight;
            }
            coverage[lastPixel] += (spanEnd - lastPixel) * weight;
        }

        rowMinX = Math.Min(rowMinX, firstPixel);
        rowMaxX = Math.Max(rowMaxX, lastPixel);
    }
}
