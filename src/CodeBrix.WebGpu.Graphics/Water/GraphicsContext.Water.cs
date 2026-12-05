using System;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

public sealed partial class GraphicsContext
{
    /// <summary>Creates a calm <see cref="WaveField" /> of <paramref name="options" />.</summary>
    /// <param name="options">The options (copied), or null for the defaults.</param>
    /// <returns>The wave field.</returns>
    /// <exception cref="ArgumentException">
    /// A grid outside <see cref="WaveField.MinGridSize" /> to <see cref="WaveField.MaxGridSize" />, a size that is not
    /// positive, a rate or step cap out of range, or a wave speed too fast for the rate (the message names the lowest
    /// StepsPerSecond that holds it).
    /// </exception>
    public WaveField CreateWaveField(WaveFieldOptions options = null) => new WaveField(this, options);

    /// <summary>Creates a <see cref="WaterRenderer" /> that draws <see cref="WaterSurface" />s.</summary>
    /// <returns>The water renderer.</returns>
    public WaterRenderer CreateWaterRenderer() => new WaterRenderer(this);

    /// <summary>
    /// The GPU picture of a <see cref="WaterCoverage" /> as a <see cref="WaterMask" />: an R8Unorm texture of its cells,
    /// threshold 0, the coverage kept for the surface's CPU answers. The mask owns the texture: dispose the mask when done.
    /// </summary>
    /// <param name="coverage">The coverage.</param>
    /// <returns>The mask.</returns>
    public WaterMask CreateWaterMask(WaterCoverage coverage)
    {
        ArgumentNullException.ThrowIfNull(coverage);
        ThrowIfDisposed();
        GpuTexture texture = CreateTexture2D(coverage.Columns, coverage.Rows, TextureFormat.R8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, 1, "water mask");
        try
        {
            texture.Write(coverage.Cells);
        }
        catch
        {
            texture.Dispose();
            throw;
        }

        return new WaterMask(texture, coverage, true);
    }
}
