using SkiaSharp;
using WebGpuGraphicsDemo.Rendering;
using ImagingColor = CodeBrix.Imaging.Color;

namespace WebGpuGraphicsDemo.Scenes.Compositing;

#if !DRAWING_NOSKIA
/// <summary>
/// ROUTE 2 - THE SKIA CANVAS: the final target is a zero-copy WebGpuSkiaTarget, so after the WebGPU frame has been
/// submitted the Skia flavour of CodeBrix.Imaging.Drawing draws its animation STRAIGHT ONTO THE SAME GPU TEXTURE through
/// the target's canvas (DrawingSession.Render with clearCanvas: false) - no read-back, no upload. The order matters:
/// the WebGPU picture first (its tone-map pass writes every pixel), the overlay after; the next WebGPU frame (the HUD)
/// begins by flushing Skia's work, so it lands on top of both. Skia flavour only.
/// </summary>
internal sealed class SkiaCanvasCompositeScene : CompositeSceneBase
{
    private DrawingAnimation animation;

    /// <inheritdoc />
    public override string Key => "compose-skia";

    /// <inheritdoc />
    public override string Title => "Drawing over 3D: on the Skia canvas";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "Route 2: the Skia flavour draws the animation straight onto the frame's GPU texture (the WebGpuSkiaTarget's canvas).",
        "No read-back and no upload: one GPU device, one texture; WebGPU's picture first, the Skia overlay after it.",
        "Skia flavour of CodeBrix.Imaging.Drawing only (a NoSkia build of this demo leaves this scene out).",
    };

    /// <inheritdoc />
    public override void AfterScene(SceneFrame frame)
    {
        if (animation == null || animation.Width != frame.Width || animation.Height != frame.Height)
        {
            animation?.Dispose();
            animation = new DrawingAnimation(Demo.Assets.FontFolder, frame.Width, frame.Height, ImagingColor.Transparent, compact: false);
        }

        animation.SetTime(frame.Time);
        animation.Session.Render(Demo.Target.Surface.Canvas, new SKImageInfo(frame.Width, frame.Height), clearCanvas: false);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        animation?.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override void Setup() => CreateBackdrop();
}
#endif
