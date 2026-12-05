using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using CodeBrix.WebGpu.Graphics.Text;
using WebGpuGraphicsDemo.Hud;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// CodeBrix.WebGpu.Graphics' own text, every way it can be used: the HUD (atlas text through the sprite batch - all of
/// this demo's HUD is drawn so), labels that follow 3D points (WorldToScreenPoint, laid out once, drawn every frame),
/// a paragraph wrapped in a box whose width and alignment change, a paragraph shrunk to fit its box (FitParagraph), a
/// size waterfall, a missing-character report, and a SIGN IN 3D: a text texture (CreateTextTexture) as the base
/// colour of an unlit, blended quad model. Roboto, read from the sample's font files.
/// </summary>
internal sealed class TextScene : DemoScene
{
    private const string Story = "The fox, the dog and the cat walk round the camp fire every evening. Nobody knows why; they seem to like it.";
    private const string FitText = "Shrunk to fit: the largest size at which this whole text fits three lines of the box.";
    private readonly List<ModelInstance> instances = new List<ModelInstance>();
    private readonly List<(ModelInstance Instance, string Name, float Phase)> walkers = new List<(ModelInstance, string, float)>();
    private readonly Camera camera = new Camera { FieldOfView = 0.8f, NearPlane = 0.1f, FarPlane = 200f };
    private ModelRenderer models;
    private Model ground;
    private Model sign;
    private Model board;
    private TextTexture signText;
    private SceneLighting lighting;
    private double time;

    /// <inheritdoc />
    public override string Key => "text";

    /// <inheritdoc />
    public override string Title => "Text: HUD, labels, paragraphs, a sign";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "Labels follow the walking animals; the sign is a text texture on a quad model; the HUD itself is atlas text.",
        "Right: a paragraph wrapped in a box of changing width and alignment, and one shrunk to fit (FitParagraph).",
        "Bottom: sizes 9 to 32 px (four subpixel steps); characters Roboto lacks are drawn as its .notdef and reported.",
    };

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        this.time = time;
        camera.Position = new Vector3(MathF.Sin((float)time * 0.1f) * 1.5f, 3.4f, 9.5f);
        camera.Target = new Vector3(0f, 1f, 0f);
        foreach ((ModelInstance instance, string _, float phase) in walkers)
        {
            float angle = phase + ((float)time * 0.35f);
            Vector3 at = new Vector3(MathF.Sin(angle) * 2.6f, 0f, MathF.Cos(angle) * 2.6f);
            instance.World = SceneKit.Standing(instance.Model, at, 0.9f, angle + (MathF.PI / 2f));
        }

        Animate(instances, delta);
    }

    /// <inheritdoc />
    public override void Render(SceneFrame frame)
    {
        DrawModelsAndSky(frame, models, camera, lighting, renderer =>
        {
            foreach (ModelInstance instance in instances) renderer.Draw(instance);
        });
    }

    /// <inheritdoc />
    public override void DrawOverlay(SpriteBatch batch, HudText text, SceneFrame frame)
    {
        float s = DemoHud.Scale(frame.Height);

        // Labels that follow 3D points: laid out once (the cache keeps them), placed every frame, origin on a whole pixel.
        foreach ((ModelInstance instance, string name, float _) in walkers)
        {
            Vector3 head = Vector3.Transform(new Vector3(instance.Model.BoundsCenter.X, instance.Model.BoundsMax.Y, instance.Model.BoundsCenter.Z), instance.World);
            ScreenPoint point = camera.WorldToScreenPoint(head + new Vector3(0f, 0.25f, 0f), frame.Width, frame.Height);
            if (!point.InView) continue;
            float size = MathF.Round(15 * s);
            TextQuads label = text.Layout(text.Bold, name, size);
            Vector2 topLeft = new Vector2(point.X - (label.Metrics.Width / 2f), point.Y - label.Metrics.Height);
            batch.FillRectangle(new RectangleF(topLeft.X - (5 * s), topLeft.Y - (2 * s), label.Metrics.Width + (10 * s), label.Metrics.Height + (4 * s)), new Color4(0f, 0f, 0f, 0.45f));
            text.Draw(text.Bold, name, size, topLeft, Color4.White);
        }

        // A paragraph wrapped in a box whose width and alignment change.
        float right = frame.Width - (12 * s);
        float boxWidth = MathF.Round((200 + (110 * (0.5f + (0.5f * MathF.Sin((float)time * 0.8f))))) * s);
        TextAlign align = (TextAlign)((int)Math.Floor(time / 2.0) % 3);
        Paragraph paragraph = text.Regular.LayoutParagraph(Story, MathF.Round(14 * s), new ParagraphOptions { Width = boxWidth, Align = align });
        RectangleF box = new RectangleF(right - (320 * s), frame.Height * 0.52f, boxWidth, paragraph.Height);
        DrawParagraph(batch, text, paragraph, box, "Paragraph, " + align + ", " + boxWidth.ToString("0", CultureInfo.InvariantCulture) + " px", s);

        // Shrink to fit: the largest size that keeps the whole text within three lines of the box.
        // The width moves in 26 px steps: each fitted size is a new set of glyphs in the atlas, so the sizes are kept few.
        float fitWidth = MathF.Round((180 + (26 * MathF.Round(5 * (0.5f + (0.5f * MathF.Cos((float)time * 0.6f)))))) * s);
        ParagraphFit fit = text.Regular.FitParagraph(FitText, 8f * s, 30f * s, new ParagraphOptions { Width = fitWidth, MaxLines = 3 });
        RectangleF fitBox = new RectangleF(right - (320 * s), box.Bottom + (40 * s), fitWidth, fit.Paragraph.Height);
        DrawParagraph(batch, text, fit.Paragraph, fitBox, "FitParagraph: " + fit.Size.ToString("0.0", CultureInfo.InvariantCulture) + " px" + (fit.Fits ? string.Empty : " (does not fit)"), s);

        // The size waterfall and, above it, the missing characters - left, above the HUD's bottom panel.
        float x = 12 * s;
        float baseline = frame.Height - (78 * s);
        foreach (int size in new[] { 9, 10, 11, 12, 14, 16, 18, 24, 32 })
        {
            TextQuads quads = text.Layout(text.Regular, "Ag" + size, size);
            batch.FillRectangle(new RectangleF(x - 3, baseline - quads.Metrics.Ascent - 2, quads.Metrics.Width + 6, quads.Metrics.Ascent + quads.Metrics.Descent + 4), DemoHud.Panel);
            text.DrawAtOrigin(quads, new Vector2(x, baseline), Color4.White);
            x += quads.Metrics.Width + (12 * s);
        }

        TextQuads missing = text.Layout(text.Regular, "Missing: ✓ 漢 א", MathF.Round(16 * s));
        string report = "  -> reported " + missing.Missing.Count + " (drawn as .notdef)";
        baseline -= 46 * s;
        Vector2 at = new Vector2(12 * s, baseline);
        batch.FillRectangle(new RectangleF(at.X - 3, baseline - missing.Metrics.Ascent - 2, missing.Metrics.Width + 6 + text.Layout(text.Regular, report, MathF.Round(13 * s)).Metrics.Width, missing.Metrics.Ascent + missing.Metrics.Descent + 4), DemoHud.Panel);
        text.DrawAtOrigin(missing, at, DemoHud.Accent);
        text.DrawAtOrigin(text.Layout(text.Regular, report, MathF.Round(13 * s)), at + new Vector2(missing.Metrics.Width, 0), DemoHud.Dim);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        models?.Dispose();
        ground?.Dispose();
        sign?.Dispose();
        board?.Dispose();
        signText?.Dispose();
    }

    /// <inheritdoc />
    protected override void Setup()
    {
        models = Gpu.CreateModelRenderer();
        ground = SceneKit.Ground(Gpu, 80f, SceneKit.Color(110, 168, 84));
        lighting = Demo.DayLighting();
        instances.Add(ground.CreateInstance());
        Model fire = Demo.Assets.Prop("campfire-pit");
        instances.Add(fire.CreateInstance(SceneKit.Standing(fire, Vector3.Zero, 0.5f, 0f)));
        foreach ((string name, float x, float z, float h) in new[] { ("tree", -5f, -4f, 3.4f), ("tree-tall", 5.2f, -4.5f, 4f) })
        {
            Model model = Demo.Assets.Prop(name);
            instances.Add(model.CreateInstance(SceneKit.Standing(model, new Vector3(x, 0f, z), h, x)));
        }

        string[] names = { "fox", "dog", "cat" };
        for (int index = 0; index < names.Length; index++)
        {
            ModelInstance walker = Demo.Assets.Animal(names[index]).CreateInstance();
            walker.Animation.Play("walk", AnimationLoopMode.Loop, 1f, index * 0.25f);
            instances.Add(walker);
            walkers.Add((walker, char.ToUpperInvariant(names[index][0]) + names[index].Substring(1), index * MathF.Tau / names.Length));
        }

        // The sign: a text texture (sRGB, mipmapped - it is a base colour seen at a distance) on a blended, unlit quad,
        // in front of an opaque board. The material is changed right after loading, before the first draw.
        signText = Gpu.CreateTextTexture(Demo.Text.Bold, "WELCOME TO THE CAMP\nmind the fox", 72f, new TextTextureOptions
        {
            Paragraph = new ParagraphOptions { Align = TextAlign.Center },
            Color = new Color4(1f, 0.86f, 0.42f, 1f),
            Mipmaps = true,
            Srgb = true,
            Padding = 8,
        });
        float width = 3.2f;
        float height = width * signText.Height / signText.Width;
        sign = SceneKit.Build(Gpu, "sign", Vector4.One, 0f, 1f, SceneKit.Quad(width, height));
        sign.Materials[0].Unlit = true;
        sign.Materials[0].AlphaMode = MaterialAlphaMode.Blend;
        sign.Materials[0].DoubleSided = true;
        sign.SetMaterialTexture(0, ModelTextureKind.BaseColor, signText.Texture);
        board = SceneKit.Build(Gpu, "board", SceneKit.Color(84, 56, 36), 0f, 0.85f, SceneKit.Quad(width + 0.3f, height + 0.3f));
        Matrix4x4 place = Matrix4x4.CreateRotationY(-0.15f) * Matrix4x4.CreateTranslation(-0.5f, 2.6f, -4.2f);
        instances.Add(board.CreateInstance(Matrix4x4.CreateTranslation(0f, 0f, -0.02f) * place));
        instances.Add(sign.CreateInstance(place));
    }

    private static void DrawParagraph(SpriteBatch batch, HudText text, Paragraph paragraph, RectangleF box, string caption, float s)
    {
        float pad = 8 * s;
        TextQuads title = text.Layout(text.Bold, caption, MathF.Round(12 * s));
        RectangleF panel = new RectangleF(box.Left - pad, box.Top - pad - title.Metrics.Height - (4 * s), Math.Max(box.Width, title.Metrics.Width) + (2 * pad), box.Height + (2 * pad) + title.Metrics.Height + (4 * s));
        batch.FillRectangle(panel, DemoHud.Panel);
        batch.DrawRectangle(box, DemoHud.Accent.WithAlpha(0.5f), 1f);
        text.Draw(text.Bold, caption, MathF.Round(12 * s), new Vector2(box.Left, panel.Top + (pad / 2f)), DemoHud.Accent);
        text.DrawAtOrigin(text.ParagraphQuads(text.Regular, paragraph), new Vector2(box.Left, box.Top + paragraph.Ascent), Color4.White);
    }
}
