using System;
using System.Collections.Generic;
using System.Numerics;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>
/// Flattens outline commands (lines and quadratic/cubic Bezier curves) into polygons, subdividing curves adaptively
/// until they deviate from their chord by less than a tolerance. Every point is mapped into bitmap pixels BEFORE
/// flattening (a transform of a Bezier's control points transforms the curve exactly, so the tolerance holds in
/// pixels). A contour left open is closed (the polygons are closed implicitly).
/// </summary>
internal static class OutlineFlattener
{
    /// <summary>The flattening tolerance for glyphs, in pixels (fine enough that curves at small sizes show no facets).</summary>
    public const float GlyphTolerance = 0.05f;

    private const int MaxRecursionDepth = 24;

    /// <summary>Appends the outline's contours, as polygons, to <paramref name="polygons" />.</summary>
    /// <param name="commands">The outline's commands.</param>
    /// <param name="map">Maps a point of the outline into bitmap pixels.</param>
    /// <param name="tolerance">The maximum chord deviation, in pixels.</param>
    /// <param name="polygons">Receives the polygons (contours with fewer than three points are left out).</param>
    public static void Flatten(IReadOnlyList<OutlineCommand> commands, Func<Vector2, Vector2> map, float tolerance, List<List<Vector2>> polygons)
    {
        List<Vector2> current = null;
        Vector2 position = Vector2.Zero;

        for (int i = 0; i < commands.Count; i++)
        {
            OutlineCommand command = commands[i];
            switch (command.Kind)
            {
                case OutlineCommandKind.MoveTo:
                {
                    Commit(polygons, current);
                    current = new List<Vector2>();
                    position = map(command.Point);
                    current.Add(position);
                    break;
                }
                case OutlineCommandKind.LineTo:
                {
                    Vector2 end = map(command.Point);
                    current?.Add(end);
                    position = end;
                    break;
                }
                case OutlineCommandKind.QuadTo:
                {
                    Vector2 control = map(command.Control1);
                    Vector2 end = map(command.Point);
                    if (current != null)
                    {
                        FlattenQuad(current, position, control, end, tolerance, 0);
                        current.Add(end);
                    }
                    position = end;
                    break;
                }
                case OutlineCommandKind.CurveTo:
                {
                    Vector2 control1 = map(command.Control1);
                    Vector2 control2 = map(command.Control2);
                    Vector2 end = map(command.Point);
                    if (current != null)
                    {
                        FlattenCubic(current, position, control1, control2, end, tolerance, 0);
                        current.Add(end);
                    }
                    position = end;
                    break;
                }
                case OutlineCommandKind.Close:
                {
                    if (current != null)
                    {
                        if (current.Count > 0) position = current[0];
                        Commit(polygons, current);
                        current = null;
                    }
                    break;
                }
            }
        }

        Commit(polygons, current);
    }

    private static void Commit(List<List<Vector2>> polygons, List<Vector2> contour)
    {
        if (contour != null && contour.Count >= 3) polygons.Add(contour);
    }

    private static void FlattenQuad(List<Vector2> output, Vector2 p0, Vector2 control, Vector2 p1,
        float tolerance, int depth)
    {
        if (depth >= MaxRecursionDepth || DistanceToChord(control, p0, p1) <= tolerance)
        {
            return; //The chord (p0 -> p1) is close enough; the caller appends p1
        }

        Vector2 q0 = (p0 + control) / 2;
        Vector2 q1 = (control + p1) / 2;
        Vector2 mid = (q0 + q1) / 2;

        FlattenQuad(output, p0, q0, mid, tolerance, depth + 1);
        output.Add(mid);
        FlattenQuad(output, mid, q1, p1, tolerance, depth + 1);
    }

    private static void FlattenCubic(List<Vector2> output, Vector2 p0, Vector2 control1, Vector2 control2,
        Vector2 p1, float tolerance, int depth)
    {
        if (depth >= MaxRecursionDepth
            || (DistanceToChord(control1, p0, p1) <= tolerance && DistanceToChord(control2, p0, p1) <= tolerance))
        {
            return; //The chord (p0 -> p1) is close enough; the caller appends p1
        }

        Vector2 q0 = (p0 + control1) / 2;
        Vector2 q1 = (control1 + control2) / 2;
        Vector2 q2 = (control2 + p1) / 2;
        Vector2 r0 = (q0 + q1) / 2;
        Vector2 r1 = (q1 + q2) / 2;
        Vector2 mid = (r0 + r1) / 2;

        FlattenCubic(output, p0, q0, r0, mid, tolerance, depth + 1);
        output.Add(mid);
        FlattenCubic(output, mid, r1, q2, p1, tolerance, depth + 1);
    }

    private static float DistanceToChord(Vector2 point, Vector2 chordStart, Vector2 chordEnd)
    {
        Vector2 chord = chordEnd - chordStart;
        float lengthSquared = chord.LengthSquared();
        if (lengthSquared < 1e-12f)
        {
            return (point - chordStart).Length();
        }

        //Perpendicular distance from the point to the infinite chord line
        float cross = (chord.X * (point.Y - chordStart.Y)) - (chord.Y * (point.X - chordStart.X));
        return MathF.Abs(cross) / MathF.Sqrt(lengthSquared);
    }
}
