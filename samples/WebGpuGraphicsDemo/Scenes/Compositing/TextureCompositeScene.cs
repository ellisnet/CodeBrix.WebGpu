using System;
using System.Drawing;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using WebGpuGraphicsDemo.Hud;
using WebGpuGraphicsDemo.Rendering;
using ImagingColor = CodeBrix.Imaging.Color;
using ImagingSize = CodeBrix.Imaging.Size;

namespace WebGpuGraphicsDemo.Scenes.Compositing;

/// <summary>
/// ROUTE 3 - A TEXTURE: the drawing session renders its animation into a small bitmap of its own (ExportPixels: RGBA,
/// straight alpha) each frame; the bytes are uploaded into textures and used like any picture - drawn with the sprite
/// batch as a 2D panel, and as the base colour of an unlit quad MODEL standing in the 3D scene (a sRGB copy, set on
/// the model's material right after loading), so the animation is lit by nothing, sorted with the blended parts and
/// hidden by what stands in front of it. Works with both Drawing flavours.
/// </summary>
internal sealed class TextureCompositeScene : CompositeSceneBase
{
    private const int PanelWidth = 560;
    private const int PanelHeight = 315;
    private readonly byte[] pixels = new byte[PanelWidth * PanelHeight * 4];
    private DrawingAnimation animation;
    private GpuTexture spriteTexture;
    private GpuTexture screenTexture;
    private Model screen;
    private Model board;

    /// <inheritdoc />
    public override string Key => "compose-texture";

    /// <inheritdoc />
    public override string Title => "Drawing over 3D: as a texture";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "Route 3: the animation is drawn into a 560 x 315 bitmap each frame and uploaded as a texture. Either Drawing flavour.",
        "In the scene: the texture is the base colour of an unlit quad model (a screen on a board) - it moves with the 3D view.",
        "Right: the same texture drawn with the sprite batch as a 2D panel.",
    };

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        // The animation's bitmap for this moment, into both textures (queue writes, before this frame's draws run).
        animation.SetTime(frame.Time);
        animation.Session.ExportPixels(pixels, new ImagingSize(PanelWidth, PanelHeight), includeBackground: true);
        spriteTexture.Write(pixels);
        screenTexture.Write(pixels);
        base.Render(frame);
    }

    /// <inheritdoc />
    public override void DrawOverlay(SpriteBatch batch, HudText text, SceneFrame frame)
    {
        float s = DemoHud.Scale(frame.Height);
        float width = MathF.Round(300 * s);
        float height = MathF.Round(width * PanelHeight / PanelWidth);
        RectangleF panel = new RectangleF(frame.Width - width - (12 * s), frame.Height * 0.5f, width, height);
        batch.Draw(spriteTexture, panel, Color4.White);
        batch.DrawRectangle(panel, DemoHud.Accent, 1.5f);
        text.DrawShadowed(text.Regular, "the same texture, as a sprite", MathF.Round(12 * s), new Vector2(panel.Left, panel.Bottom + (4 * s)), Color4.White);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        base.Dispose();
        screen?.Dispose();
        board?.Dispose();
        animation?.Dispose();
        spriteTexture?.Dispose();
        screenTexture?.Dispose();
    }

    /// <inheritdoc />
    protected override void Setup()
    {
        CreateBackdrop();
        animation = new DrawingAnimation(Demo.Assets.FontFolder, PanelWidth, PanelHeight, ImagingColor.FromRgba(14, 18, 30, 240), compact: true);

        // Display bytes as they are for the sprite batch (8-bit UNORM); a sRGB copy for the model's base colour (the
        // shader works in linear light and encodes again).
        spriteTexture = Gpu.CreateTextureFromRgba(PanelWidth, PanelHeight, pixels, label: "route 3 sprite");
        screenTexture = Gpu.CreateTextureFromRgba(PanelWidth, PanelHeight, pixels, srgb: true, label: "route 3 screen");

        float width = 3.6f;
        float height = width * PanelHeight / PanelWidth;
        screen = SceneKit.Build(Gpu, "screen", Vector4.One, 0f, 1f, SceneKit.Quad(width, height));
        screen.Materials[0].Unlit = true;
        screen.Materials[0].AlphaMode = MaterialAlphaMode.Blend;
        screen.Materials[0].DoubleSided = true;
        screen.SetMaterialTexture(0, ModelTextureKind.BaseColor, screenTexture);
        board = SceneKit.Build(Gpu, "board", SceneKit.Color(70, 50, 34), 0f, 0.85f, SceneKit.Quad(width + 0.25f, height + 0.25f));
        Matrix4x4 place = Matrix4x4.CreateRotationY(0.2f) * Matrix4x4.CreateTranslation(-0.6f, 1.9f, -4.6f);
        Instances.Add(board.CreateInstance(Matrix4x4.CreateTranslation(0f, 0f, -0.03f) * place));
        Instances.Add(screen.CreateInstance(place));
    }
}
