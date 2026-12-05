using System.Collections.Generic;
using System.Numerics;
using CodeBrix.Imaging.Fonts;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>
/// Receives one glyph outline from CodeBrix.Imaging (<c>Font.RenderGlyphOutline</c> at a size of one em per font unit
/// and 72 DPI, so the points are font units with y DOWN) and records it as <see cref="OutlineCommand" />s, y UP.
/// </summary>
internal sealed class OutlineRecorder : IGlyphRenderer
{
    private bool open;

    /// <summary>The commands recorded.</summary>
    public List<OutlineCommand> Commands { get; } = new List<OutlineCommand>();

    public void BeginText(FontRectangle bounds)
    {
    }

    public bool BeginGlyph(FontRectangle bounds, GlyphRendererParameters parameters) => true;

    public void BeginFigure()
    {
    }

    public void MoveTo(Vector2 point)
    {
        CloseOpen();
        Commands.Add(OutlineCommand.MoveTo(point.X, -point.Y));
        open = true;
    }

    public void LineTo(Vector2 point) => Commands.Add(OutlineCommand.LineTo(point.X, -point.Y));

    public void QuadraticBezierTo(Vector2 secondControlPoint, Vector2 point) => Commands.Add(OutlineCommand.QuadTo(secondControlPoint.X, -secondControlPoint.Y, point.X, -point.Y));

    public void CubicBezierTo(Vector2 secondControlPoint, Vector2 thirdControlPoint, Vector2 point) =>
        Commands.Add(OutlineCommand.CurveTo(secondControlPoint.X, -secondControlPoint.Y, thirdControlPoint.X, -thirdControlPoint.Y, point.X, -point.Y));

    public void EndFigure() => CloseOpen();

    public void EndGlyph() => CloseOpen();

    public void EndText()
    {
    }

    private void CloseOpen()
    {
        if (!open) return;
        Commands.Add(OutlineCommand.Close());
        open = false;
    }
}
