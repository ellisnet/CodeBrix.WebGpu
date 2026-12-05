using System.Drawing;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>
/// The last viewport set on a <see cref="RenderPass" /> with <see cref="RenderPass.SetViewport" />
/// (<see cref="RenderPass.Viewport" />): the rectangle in target pixels and the depth range.
/// </summary>
/// <param name="X">The left edge in pixels.</param>
/// <param name="Y">The top edge in pixels.</param>
/// <param name="Width">The width in pixels.</param>
/// <param name="Height">The height in pixels.</param>
/// <param name="MinDepth">The near depth.</param>
/// <param name="MaxDepth">The far depth.</param>
public readonly record struct RenderPassViewport(float X, float Y, float Width, float Height, float MinDepth, float MaxDepth)
{
    /// <summary>The rectangle in target pixels.</summary>
    public RectangleF Rectangle => new RectangleF(X, Y, Width, Height);
}
