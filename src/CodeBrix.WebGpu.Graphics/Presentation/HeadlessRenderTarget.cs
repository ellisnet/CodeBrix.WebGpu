using System;
using CodeBrix.Imaging;
using CodeBrix.Imaging.PixelFormats;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>
/// An off-screen colour texture (and optional depth texture) to render into and read back as bytes or RGBA pixels -
/// for tests, servers, thumbnails and video frames. Create one with
/// <see cref="GraphicsContext.CreateHeadlessTarget(int, int, TextureFormat, bool, TextureFormat)" /> (1 sample per
/// pixel) or <see cref="GraphicsContext.CreateHeadlessTargetWithSamples" />.
/// </summary>
/// <remarks>
/// MULTISAMPLING: with a sample count of 4 (<see cref="SetSampleCount" />, or
/// <see cref="GraphicsContext.CreateHeadlessTargetWithSamples" />) the target also holds a multisampled colour texture
/// and, with depth, a multisampled depth texture; <see cref="View" /> then hands out a multisampled target whose every
/// render pass ENDS BY RESOLVING into <see cref="Color" />, which stays an ordinary texture: tone map it, sample it,
/// read it and save it exactly as with 1 sample. The library's renderers pick their 4-sample pipelines by themselves.
/// The buffers of a count are made the first time it is used and KEPT while the target lives (switching back and forth
/// makes nothing new; <see cref="ReleaseUnusedBuffers" /> frees the other count's). With 4 samples a pass that LOADS
/// continues from what the previous pass on this target left in the multisampled buffer: something written into
/// <see cref="Color" /> another way (a copy, a compute pass) is not seen by a later pass on the target and is
/// overwritten by its resolve. Only geometric edges are smoothed (texture shimmer is the mipmaps' job), and on the HDR
/// path the resolve averages BEFORE tone mapping, so very bright edges stay slightly rough.
/// </remarks>
public sealed class HeadlessRenderTarget : GraphicsResource
{
    private readonly bool withDepth;
    private readonly TextureFormat depthFormat;
    private GpuTexture singleDepth;
    private GpuTexture multiColor;
    private GpuTexture multiDepth;

    internal HeadlessRenderTarget(GraphicsContext context, int width, int height, TextureFormat format, bool withDepth, TextureFormat depthFormat, int sampleCount = 1)
        : base(context, "headless target")
    {
        Multisampling.CheckSampleCount(sampleCount, "a headless render target", nameof(sampleCount));
        this.withDepth = withDepth;
        this.depthFormat = depthFormat;
        Color = context.CreateRenderTexture(width, height, format, "headless colour");
        SampleCount = 1;
        SetSampleCount(sampleCount);
    }

    /// <summary>
    /// The colour texture (render attachment, sampled, copyable). With 4 samples it is the RESOLVED picture, an
    /// ordinary single-sampled texture: what every pass resolves into.
    /// </summary>
    public GpuTexture Color { get; private set; }

    /// <summary>
    /// The depth texture the passes use, or null: with 4 samples the MULTISAMPLED depth texture (neither readable nor
    /// sampled as a plain texture).
    /// </summary>
    public GpuTexture Depth => SampleCount > 1 ? multiDepth : singleDepth;

    /// <summary>The multisampled colour texture the passes draw into with 4 samples; null with 1.</summary>
    public GpuTexture MultisampledColor => SampleCount > 1 ? multiColor : null;

    /// <summary>The samples per pixel the passes draw with: 1 (the default) or 4.</summary>
    public int SampleCount { get; private set; }

    /// <summary>The width in pixels.</summary>
    public int Width => Color.Width;

    /// <summary>The height in pixels.</summary>
    public int Height => Color.Height;

    /// <summary>The colour format.</summary>
    public TextureFormat Format => Color.Format;

    /// <summary>
    /// The target to pass to <see cref="GraphicsFrame.BeginRenderPass(RenderTargetView, Color4?, float?)" />: the colour
    /// and, if there is one, the depth. With 4 samples: the multisampled colour and depth, resolving into
    /// <see cref="Color" />.
    /// </summary>
    public RenderTargetView View
    {
        get
        {
            ThrowIfDisposed();
            if (SampleCount > 1)
            {
                RenderTargetView multisampled = new RenderTargetView(multiColor.View, multiColor.Format, Width, Height, TextureView.Null, TextureFormat.Undefined, SampleCount, Color.View);
                return multisampled.WithDepth(multiDepth);
            }

            RenderTargetView single = new RenderTargetView(Color.View, Color.Format, Width, Height, TextureView.Null, TextureFormat.Undefined, 1, TextureView.Null);
            return single.WithDepth(singleDepth);
        }
    }

    /// <summary>
    /// Sets the samples per pixel, 1 or 4, at any time between frames. The multisampled buffers are made the first time
    /// 4 is used; both counts' buffers are then kept (see <see cref="ReleaseUnusedBuffers" />).
    /// </summary>
    /// <param name="count">1 or 4.</param>
    /// <exception cref="ArgumentOutOfRangeException">The count is not 1 or 4 (the setting is unchanged).</exception>
    /// <exception cref="GraphicsException">A buffer could not be made (the setting is unchanged).</exception>
    public void SetSampleCount(int count)
    {
        ThrowIfDisposed();
        Multisampling.CheckSampleCount(count, "a headless render target", nameof(count));
        (int, int, TextureFormat) size = (Width, Height, Format);
        BufferPlan plan = Multisampling.PlanBuffers(new BufferSets(singleDepth != null, multiColor != null), size, size, count, withDepth);
        if (plan.CreateSingle) singleDepth = Context.CreateDepthTexture(Width, Height, depthFormat, "headless depth");
        if (plan.CreateMulti)
        {
            GpuTexture color = Context.CreateMultisampledTexture(Width, Height, Format, count, "headless multisampled colour");
            try
            {
                multiDepth = withDepth ? Context.CreateMultisampledTexture(Width, Height, depthFormat, count, "headless multisampled depth") : null;
            }
            catch
            {
                color.Dispose();
                throw;
            }

            multiColor = color;
        }

        SampleCount = count;
    }

    /// <summary>
    /// Frees the buffers of the sample count NOT in use (the multisampled ones with 1 sample, the single-sampled depth
    /// with 4); switching back makes them again.
    /// </summary>
    public void ReleaseUnusedBuffers()
    {
        ThrowIfDisposed();
        if (SampleCount > 1)
        {
            singleDepth?.Dispose();
            singleDepth = null;
        }
        else
        {
            multiDepth?.Dispose();
            multiColor?.Dispose();
            multiDepth = null;
            multiColor = null;
        }
    }

    /// <summary>Reads the colour texture (the resolved picture with 4 samples) as tight rows in its own byte order. Waits for submitted GPU work.</summary>
    /// <param name="destination">At least width x height x bytes-per-pixel bytes.</param>
    public void ReadPixels(Span<byte> destination)
    {
        ThrowIfDisposed();
        Color.ReadPixels(destination);
    }

    /// <summary>Reads the colour texture into a new array, in its own byte order.</summary>
    /// <returns>The pixels.</returns>
    public byte[] ReadPixels()
    {
        ThrowIfDisposed();
        return Color.ReadPixels();
    }

    /// <summary>Reads the colour texture (RGBA8 or BGRA8) as RGBA pixels, red first.</summary>
    /// <returns>The pixels.</returns>
    public byte[] ReadRgba()
    {
        ThrowIfDisposed();
        return Color.ReadRgba();
    }

    /// <summary>Reads the depth texture (Depth32Float only) as one float per pixel.</summary>
    /// <returns>The depth values, row by row.</returns>
    /// <exception cref="InvalidOperationException">There is no readable depth texture, or the target draws with 4 samples (WebGPU cannot read a multisampled texture).</exception>
    public float[] ReadDepth()
    {
        ThrowIfDisposed();
        if (SampleCount > 1) throw new InvalidOperationException("The target draws with " + SampleCount + " samples, and WebGPU cannot read a multisampled depth texture; SetSampleCount(1) and draw again to read depth.");
        if (Depth == null || Depth.Format != TextureFormat.Depth32Float) throw new InvalidOperationException("The target has no Depth32Float depth texture.");
        byte[] bytes = Depth.ReadPixels();
        float[] values = new float[Width * Height];
        System.Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
        return values;
    }

    /// <summary>Reads the colour texture (RGBA8 or BGRA8) into a new CodeBrix.Imaging image (see <see cref="GpuTexture.ToImage" />).</summary>
    /// <returns>The image; dispose it.</returns>
    public Image<Rgba32> ToImage()
    {
        ThrowIfDisposed();
        return Color.ToImage();
    }

    /// <summary>Saves the colour texture as a PNG file.</summary>
    /// <param name="path">The file to write.</param>
    public void SaveAsPng(string path)
    {
        ThrowIfDisposed();
        Color.SaveAsPng(path);
    }

    /// <summary>Saves the colour texture to a file whose format is picked from the extension (see <see cref="GpuTexture.SaveAs(string)" />).</summary>
    /// <param name="path">The file to write.</param>
    public void SaveAs(string path)
    {
        ThrowIfDisposed();
        Color.SaveAs(path);
    }

    private protected override void ReleaseNative()
    {
        multiDepth?.Dispose();
        multiColor?.Dispose();
        singleDepth?.Dispose();
        Color?.Dispose();
        multiDepth = null;
        multiColor = null;
        singleDepth = null;
    }
}
