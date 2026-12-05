using System.Drawing;
using CodeBrix.WebGpu.Graphics;
using WebGpuGraphicsDemo.Hud;
using WebGpuGraphicsDemo.Rendering;
using ImagingColor = CodeBrix.Imaging.Color;
using ImagingSize = CodeBrix.Imaging.Size;

namespace WebGpuGraphicsDemo.Scenes.Compositing;

/// <summary>
/// ROUTE 1 - READ BACK: the WebGPU frame is read back to the CPU and handed to the drawing session as its background
/// image (DrawingSession.SetBackgroundImage with the frame's raw BGRA pixels); the session then exports the whole
/// composite (ExportPixels: RGBA, straight alpha) and the result is uploaded into a texture and drawn over the frame.
/// Works with BOTH Drawing flavours (Skia and NoSkia) - only managed pixels cross between the libraries. The cost is
/// a full-frame read-back, a CPU composite and an upload per frame.
/// </summary>
internal sealed class ReadbackCompositeScene : CompositeSceneBase
{
    private DrawingAnimation animation;
    private GpuTexture composite;
    private byte[] frameBytes;
    private byte[] compositeBytes;

    /// <inheritdoc />
    public override string Key => "compose-readback";

    /// <inheritdoc />
    public override string Title => "Drawing over 3D: read back, background";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "Route 1: the 3D frame is read back and becomes the drawing session's BACKGROUND (raw BGRA pixels, no file).",
        "The session draws its animation over it on the CPU, exports RGBA, and that is uploaded and shown. Either Drawing flavour.",
        "Costs a read-back, a CPU composite and an upload per frame - right for rendering video frames, heavy for a window.",
    };

    /// <inheritdoc />
    public override void AfterScene(SceneFrame frame)
    {
        int width = frame.Width;
        int height = frame.Height;
        if (animation == null || animation.Width != width || animation.Height != height)
        {
            animation?.Dispose();
            composite?.Dispose();
            animation = new DrawingAnimation(Demo.Assets.FontFolder, width, height, ImagingColor.Transparent, compact: false);
            frameBytes = new byte[width * height * 4];
            compositeBytes = new byte[width * height * 4];
            composite = Gpu.CreateTextureFromRgba(width, height, compositeBytes, label: "route 1 composite");
        }

        // The finished, tone-mapped frame back on the CPU, in BGRA order (what SetBackgroundImage takes).
        Demo.ReadPixels(frameBytes);
        if (!Demo.TargetIsBgra) SwapRedBlue(frameBytes);
        animation.Session.SetBackgroundImage(frameBytes, width, height);
        animation.SetTime(frame.Time);
        animation.Session.ExportPixels(compositeBytes, new ImagingSize(width, height), includeBackground: true);
        composite.Write(compositeBytes);
    }

    /// <inheritdoc />
    public override void DrawOverlay(SpriteBatch batch, HudText text, SceneFrame frame)
    {
        // The composite replaces the frame (it holds the frame itself as its background).
        batch.Draw(composite, new RectangleF(0, 0, frame.Width, frame.Height), Color4.White);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        animation?.Dispose();
        composite?.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override void Setup() => CreateBackdrop();

    private static void SwapRedBlue(byte[] pixels)
    {
        for (int index = 0; index < pixels.Length; index += 4) (pixels[index], pixels[index + 2]) = (pixels[index + 2], pixels[index]);
    }
}
