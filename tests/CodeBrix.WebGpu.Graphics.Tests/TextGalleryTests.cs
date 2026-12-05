using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using CodeBrix.Imaging.PixelFormats;
using CodeBrix.WebGpu.Graphics.Text;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;
using ImagingImage = CodeBrix.Imaging.Image<CodeBrix.Imaging.PixelFormats.Rgba32>;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// Opt-in renders for a visual check of the text facility (set CODEBRIX_WEBGPU_RENDER_OUTPUT to a folder): size
/// waterfalls from the atlas in Open Sans and Roboto over light and dark backgrounds with 4x crops of the small sizes,
/// paragraphs in boxes (left, centre, right, truncated), fit-to-box at three box sizes, text-to-texture as a sign in a
/// 3D scene and as a HUD (with atlas labels that follow 3D points), a missing-character example, and the atlas itself.
/// </summary>
public class TextGalleryTests : IClassFixture<GraphicsGpuFixture>
{
    private const string Pangram = "Hamburgefonstiv 0123456789 - The quick brown fox jumps";
    private readonly GraphicsGpuFixture gpu;

    public TextGalleryTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    private static string Asset(string set, string file) => Path.Combine(AppContext.BaseDirectory, "Assets", set, file);

    [Fact]
    public void renders_text_for_a_visual_check()
    {
        //Arrange
        string folder = Environment.GetEnvironmentVariable("CODEBRIX_WEBGPU_RENDER_OUTPUT");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(folder), "Opt-in: set CODEBRIX_WEBGPU_RENDER_OUTPUT to a folder to receive renders of the text facility.");
        gpu.RequireDevice();
        Directory.CreateDirectory(folder);
        GraphicsContext context = gpu.Context;
        using SpriteBatch sprites = context.CreateSpriteBatch();
        GlyphAtlas atlas = new GlyphAtlas();
        GpuTexture atlasTexture = null;

        GpuTexture AtlasTexture()
        {
            if (atlasTexture != null && atlasTexture.Width == atlas.Width && atlasTexture.Height == atlas.Height)
            {
                atlas.UploadTo(atlasTexture);
                return atlasTexture;
            }

            if (atlasTexture != null)
            {
                sprites.Forget(atlasTexture);
                atlasTexture.Dispose();
            }

            atlasTexture = atlas.CreateTexture(context);
            return atlasTexture;
        }

        HeadlessRenderTarget Draw(int width, int height, Color4 background, Action<SpriteBatch> draw, int samples = 1)
        {
            HeadlessRenderTarget target = context.CreateHeadlessTargetWithSamples(width, height, samples);
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(target.View, background))
                {
                    sprites.Begin(pass);
                    draw(sprites);
                    sprites.End();
                }

                frame.Submit();
            }

            context.TakeErrors().Should().BeEmpty();
            return target;
        }

        void Crop(HeadlessRenderTarget source, RectangleF region, int zoom, string name)
        {
            using HeadlessRenderTarget enlarged = context.CreateHeadlessTarget((int)(region.Width * zoom), (int)(region.Height * zoom));
            sprites.UseNearestFiltering = true;
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(enlarged.View, Color4.Black))
                {
                    sprites.Begin(pass);
                    sprites.Draw(source.Color, new RectangleF(0, 0, enlarged.Width, enlarged.Height), region, Color4.White);
                    sprites.End();
                }

                frame.Submit();
            }

            sprites.UseNearestFiltering = false;
            enlarged.SaveAsPng(Path.Combine(folder, name));
        }

        // 1. Size waterfalls 9..48 px from the atlas, whole-pixel origins, over light and dark backgrounds.
        float[] sizes = { 9f, 10f, 11f, 12f, 13f, 14f, 16f, 18f, 20f, 24f, 28f, 32f, 40f, 48f };
        GlyphAtlas quarterSteps = new GlyphAtlas(new GlyphAtlasOptions { SubpixelPositions = 4 });
        foreach ((Font font, string name, GlyphAtlas source) in new[] { (TestFonts.OpenSans, "opensans", atlas), (TestFonts.Roboto, "roboto", atlas), (TestFonts.Roboto, "roboto-subpixel4", quarterSteps) })
        {
            List<(TextQuads Quads, Vector2 Origin)> lines = new List<(TextQuads, Vector2)>();
            float y = 8f;
            foreach (float size in sizes)
            {
                FontMetrics metrics = font.GetMetrics(size);
                y += metrics.Ascent;
                lines.Add((source.LayoutText(font, size.ToString(CultureInfo.InvariantCulture) + " px  " + Pangram, size), new Vector2(10f, MathF.Round(y))));
                y += metrics.Descent + metrics.LineGap + 4f;
            }

            using GpuTexture ownTexture = ReferenceEquals(source, atlas) ? null : source.CreateTexture(context);
            GpuTexture texture = ownTexture ?? AtlasTexture();
            foreach ((string tone, Color4 background, Color4 ink) in new[] { ("light", new Color4(0.96f, 0.95f, 0.92f), new Color4(0.08f, 0.08f, 0.1f)), ("dark", new Color4(0.08f, 0.09f, 0.12f), new Color4(0.95f, 0.95f, 0.95f)) })
            {
                using HeadlessRenderTarget target = Draw(1540, (int)y + 8, background, batch =>
                {
                    foreach ((TextQuads quads, Vector2 origin) in lines) batch.DrawText(texture, quads, origin, ink);
                });
                target.SaveAsPng(Path.Combine(folder, "waterfall-" + name + "-" + tone + ".png"));
                float smallBottom = lines[5].Origin.Y + 6f;
                Crop(target, new RectangleF(0, 0, 360, smallBottom), 4, "waterfall-" + name + "-" + tone + "-small-sizes-crop-4x.png");
                Crop(target, new RectangleF(0, 0, 180, smallBottom), 8, "waterfall-" + name + "-" + tone + "-small-sizes-crop-8x.png");
            }

            if (ownTexture != null) sprites.Forget(ownTexture);
        }

        // 2. Paragraphs in boxes: left, centre, right, and a truncated one (MaxLines 3, an ellipsis drawn where it was cut).
        const string paragraphText = "A paragraph laid out in a box: its lines wrap at spaces, measured with the font's own shaping, and each line is aligned in the box's width. A no-break space keeps 10 km together.";
        {
            Font font = TestFonts.OpenSans;
            const float size = 16f;
            const float boxWidth = 220f;
            List<(TextQuads Quads, Vector2 Origin, RectangleF Box)> blocks = new List<(TextQuads, Vector2, RectangleF)>();
            TextQuads ellipsis = atlas.LayoutText(font, "…", size);
            Vector2 ellipsisAt = Vector2.Zero;
            int column = 0;
            foreach ((TextAlign align, int? maxLines) in new[] { (TextAlign.Left, (int?)null), (TextAlign.Center, null), (TextAlign.Right, null), (TextAlign.Left, 3) })
            {
                Paragraph paragraph = font.LayoutParagraph(paragraphText, size, new ParagraphOptions { Width = boxWidth, Align = align, MaxLines = maxLines });
                TextQuads quads = atlas.ParagraphQuads(font, paragraph);
                float left = 20f + (column * (boxWidth + 30f));
                const float top = 50f;
                Vector2 origin = new Vector2(left, MathF.Round(top + paragraph.Ascent));
                blocks.Add((quads, origin, new RectangleF(left, top, boxWidth, paragraph.Height)));
                if (paragraph.Truncated)
                {
                    ParagraphLine last = paragraph.Lines[^1];
                    ellipsisAt = new Vector2(MathF.Round(origin.X + last.X + last.Width), origin.Y + MathF.Round(last.Baseline));
                }

                column++;
            }

            TextQuads[] labels = { atlas.LayoutText(font, "Left", 14f), atlas.LayoutText(font, "Center", 14f), atlas.LayoutText(font, "Right", 14f), atlas.LayoutText(font, "MaxLines 3 (truncated)", 14f) };
            GpuTexture texture = AtlasTexture();
            using HeadlessRenderTarget target = Draw(20 + (4 * 250), 260, new Color4(0.97f, 0.97f, 0.95f), batch =>
            {
                for (int index = 0; index < blocks.Count; index++)
                {
                    batch.DrawRectangle(blocks[index].Box, new Color4(0.55f, 0.65f, 0.85f), 1f);
                    batch.DrawText(texture, labels[index], new Vector2(blocks[index].Box.Left, 34f), new Color4(0.4f, 0.4f, 0.45f));
                    batch.DrawText(texture, blocks[index].Quads, blocks[index].Origin, new Color4(0.1f, 0.1f, 0.12f));
                }

                batch.DrawText(texture, ellipsis, ellipsisAt, new Color4(0.75f, 0.1f, 0.1f));
            });
            target.SaveAsPng(Path.Combine(folder, "paragraphs-left-center-right-truncated.png"));
        }

        // 3. Fit to box: the largest size (1/64 px steps) at which the whole text fits, in three boxes.
        {
            Font font = TestFonts.Roboto;
            const string text = "Shrink to fit: the largest size at which this whole text fits its box.";
            (float W, float H)[] boxes = { (360f, 90f), (220f, 160f), (150f, 70f) };
            List<(TextQuads Quads, Vector2 Origin, RectangleF Box, TextQuads Label)> blocks = new List<(TextQuads, Vector2, RectangleF, TextQuads)>();
            float left = 20f;
            foreach ((float w, float h) in boxes)
            {
                ParagraphFit fit = font.FitParagraph(text, 6f, 72f, new ParagraphOptions { Width = w, MaxHeight = h, Align = TextAlign.Center });
                fit.Fits.Should().BeTrue();
                RectangleF box = new RectangleF(left, 40f, w, h);
                blocks.Add((atlas.ParagraphQuads(font, fit.Paragraph), new Vector2(left, MathF.Round(40f + fit.Paragraph.Ascent)), box, atlas.LayoutText(font, w + " x " + h + " -> " + fit.Size.ToString("0.###", CultureInfo.InvariantCulture) + " px", 12f)));
                left += w + 30f;
            }

            GpuTexture texture = AtlasTexture();
            using HeadlessRenderTarget target = Draw((int)left, 220, new Color4(0.1f, 0.11f, 0.14f), batch =>
            {
                foreach ((TextQuads quads, Vector2 origin, RectangleF box, TextQuads label) in blocks)
                {
                    batch.DrawRectangle(box, new Color4(0.9f, 0.7f, 0.3f), 1f);
                    batch.DrawText(texture, label, new Vector2(box.Left, 28f), new Color4(0.7f, 0.7f, 0.75f));
                    batch.DrawText(texture, quads, origin, Color4.White);
                }
            });
            target.SaveAsPng(Path.Combine(folder, "fit-to-box-three-sizes.png"));
        }

        // 4. Missing characters: Roboto draws its .notdef box, Open Sans's .notdef has no ink; both report them.
        {
            const string text = "Missing: 日本 (two characters) and Greek Ω is present";
            TextQuads roboto = atlas.LayoutText(TestFonts.Roboto, text, 24f);
            TextQuads openSans = atlas.LayoutText(TestFonts.OpenSans, text, 24f);
            string Report(TextQuads quads) => "reported: " + string.Join(", ", quads.Missing.Select(m => "U+" + m.Character.Value.ToString("X4", CultureInfo.InvariantCulture) + " at " + m.TextIndex));
            TextQuads robotoReport = atlas.LayoutText(TestFonts.Roboto, "Roboto " + Report(roboto), 13f);
            TextQuads openReport = atlas.LayoutText(TestFonts.OpenSans, "Open Sans " + Report(openSans), 13f);
            roboto.Missing.Count.Should().Be(2);
            GpuTexture texture = AtlasTexture();
            using HeadlessRenderTarget target = Draw(640, 150, new Color4(0.96f, 0.95f, 0.92f), batch =>
            {
                batch.DrawText(texture, roboto, new Vector2(16f, 36f), new Color4(0.1f, 0.1f, 0.1f));
                batch.DrawText(texture, robotoReport, new Vector2(16f, 58f), new Color4(0.7f, 0.15f, 0.1f));
                batch.DrawText(texture, openSans, new Vector2(16f, 104f), new Color4(0.1f, 0.1f, 0.1f));
                batch.DrawText(texture, openReport, new Vector2(16f, 126f), new Color4(0.7f, 0.15f, 0.1f));
            });
            target.SaveAsPng(Path.Combine(folder, "missing-characters.png"));
        }

        // 5. Text-to-texture as a sign in a lit 3D scene, and as a HUD over a lit model scene with atlas labels that
        // follow 3D points (HDR, 4 samples, the default sky, Khronos PBR Neutral tone mapping).
        {
            const int width = 960;
            const int height = 540;
            using Model archer = context.LoadModel(Asset("kenney-mini-forest", "character-archer.glb"));
            using Model tree = context.LoadModel(Asset("kenney-mini-forest", "tree.glb"));
            using Model floor = Plain("floor", new Vector4(0.42f, 0.5f, 0.36f, 1f), TestGltf.Quad(80f), false);
            using Model panel = Plain("panel", new Vector4(0.08f, 0.12f, 0.2f, 1f), TestGltf.Quad(1f), false);
            using Model post = Plain("post", new Vector4(0.35f, 0.25f, 0.18f, 1f), TestGltf.Quad(1f), false);
            using TextTexture signText = context.CreateTextTexture(TestFonts.OpenSans, "WELCOME TO\nTHE FOREST", 96f, new TextTextureOptions
            {
                Color = new Color4(1f, 0.85f, 0.35f),
                Mipmaps = true,
                Srgb = true,
                Padding = 8,
                Paragraph = new ParagraphOptions { Align = TextAlign.Center },
            });
            float aspect = signText.Width / (float)signText.Height;
            using Model sign = TextQuad("sign text", aspect);
            sign.SetMaterialTexture(0, ModelTextureKind.BaseColor, signText.Texture);
            using ModelRenderer models = context.CreateModelRenderer();
            using SkyboxRenderer sky = context.CreateSkyboxRenderer();
            using ToneMapper toneMapper = context.CreateToneMapper();
            toneMapper.Operator = ToneMapOperator.KhronosPbrNeutral;
            SceneLighting lighting = new SceneLighting { LightDirection = Vector3.Normalize(new Vector3(-0.6f, -1f, -0.45f)), LightIntensity = 2.2f, EnvironmentIntensity = 0.6f };
            Camera camera = new Camera { Position = new Vector3(2.2f, 1.9f, 5.2f), Target = new Vector3(-0.2f, 1.1f, 0f), FieldOfView = MathF.PI / 3.6f };
            Matrix4x4 signPlace = Matrix4x4.CreateRotationY(0.35f) * Matrix4x4.CreateTranslation(-0.6f, 1.55f, 0.2f);
            float signWidth = 2.2f;
            ModelInstance[] instances =
            {
                floor.CreateInstance(Matrix4x4.CreateRotationX(-MathF.PI / 2f)),
                archer.CreateInstance(Standing(archer, new Vector3(1.3f, 0f, 0.9f), 1.6f, -0.4f)),
                tree.CreateInstance(Standing(tree, new Vector3(-2.6f, 0f, -1.6f), 3.4f, 0f)),
                tree.CreateInstance(Standing(tree, new Vector3(1.8f, 0f, -2.4f), 2.6f, 1f)),
                post.CreateInstance(Matrix4x4.CreateScale(0.12f, 1.55f, 1f) * Matrix4x4.CreateTranslation(0f, -0.775f, -0.03f) * signPlace),
                panel.CreateInstance(Matrix4x4.CreateScale(signWidth + 0.15f, (signWidth / aspect) + 0.15f, 1f) * Matrix4x4.CreateTranslation(0f, 0f, -0.01f) * signPlace),
            };
            ModelInstance signInstance = sign.CreateInstance(Matrix4x4.CreateScale(signWidth, signWidth / aspect, 1f) * signPlace);

            void Scene(HeadlessRenderTarget final)
            {
                using HeadlessRenderTarget hdr = context.CreateHeadlessTargetWithSamples(width, height, 4, TextureFormat.RGBA16Float);
                using (GraphicsFrame frame = context.BeginFrame())
                {
                    using (RenderPass pass = frame.BeginRenderPass(hdr.View, Color4.Black))
                    {
                        models.Begin(pass, camera, lighting);
                        foreach (ModelInstance instance in instances) models.Draw(instance);
                        models.Draw(signInstance);
                        models.EndOpaque();
                        sky.Draw(pass, camera, lighting);
                        models.EndBlended();
                    }

                    toneMapper.Apply(frame, hdr.Color, final.View);
                    frame.Submit();
                }

                context.TakeErrors().Should().BeEmpty();
            }

            using (HeadlessRenderTarget final = context.CreateHeadlessTarget(width, height, TextureFormat.RGBA8UnormSrgb, false))
            {
                Scene(final);
                final.SaveAsPng(Path.Combine(folder, "sign-in-3d-scene.png"));
            }

            using (HeadlessRenderTarget final = context.CreateHeadlessTarget(width, height, TextureFormat.RGBA8UnormSrgb, false))
            {
                Scene(final);
                using TextTexture hud = context.CreateTextTexture(TestFonts.Roboto, "HUD (text to texture)\nScore 12,480   Lives 3   Level 7\nArrows 24 / 30", 18f, new TextTextureOptions { Padding = 2 });
                TextQuads archerLabel = atlas.LayoutText(TestFonts.Roboto, "Archer (label from the atlas)", 15f);
                TextQuads treeLabel = atlas.LayoutText(TestFonts.Roboto, "Tall tree", 15f);
                GpuTexture texture = AtlasTexture();
                using (GraphicsFrame frame = context.BeginFrame())
                {
                    using (RenderPass pass = frame.BeginRenderPass(final.View, null))
                    {
                        sprites.Begin(pass);
                        RectangleF panelRect = new RectangleF(14f, 14f, hud.Width + 12f, hud.Height + 8f);
                        sprites.FillRectangle(panelRect, new Color4(0f, 0f, 0f, 0.45f));
                        sprites.Draw(hud.Texture, hud.DestinationAt(new Vector2(20f, 18f) + hud.Origin), Color4.White);
                        foreach ((TextQuads label, Vector3 world) in new[] { (archerLabel, new Vector3(1.3f, 1.85f, 0.9f)), (treeLabel, new Vector3(-2.6f, 3.6f, -1.6f)) })
                        {
                            ScreenPoint point = camera.WorldToScreenPoint(world, width, height);
                            if (!point.InView) continue;
                            Vector2 origin = new Vector2(MathF.Round(point.X - (label.Metrics.Width / 2f)), MathF.Round(point.Y));
                            sprites.FillRectangle(new RectangleF(origin.X - 4f, origin.Y - label.Metrics.Ascent - 2f, label.Metrics.Width + 8f, label.Metrics.Height + 4f), new Color4(0f, 0f, 0f, 0.5f));
                            sprites.DrawText(texture, label, origin, new Color4(1f, 1f, 0.85f));
                        }

                        sprites.End();
                    }

                    frame.Submit();
                }

                context.TakeErrors().Should().BeEmpty();
                final.SaveAsPng(Path.Combine(folder, "hud-and-labels-over-scene.png"));
            }
        }

        // 6. The atlas itself after all of the above (coverage as grey, white = full).
        {
            using ImagingImage image = new ImagingImage(atlas.Width, atlas.Height);
            ReadOnlySpan<byte> pixels = atlas.Pixels;
            for (int y = 0; y < atlas.Height; y++)
            {
                for (int x = 0; x < atlas.Width; x++)
                {
                    byte coverage = pixels[(((y * atlas.Width) + x) * 4) + 3];
                    image[x, y] = new Rgba32(coverage, coverage, coverage, 255);
                }
            }

            CodeBrix.Imaging.ImageExtensions.SaveAsPng(image, Path.Combine(folder, "atlas-" + atlas.Width + "x" + atlas.Height + "-" + atlas.GlyphCount + "-glyphs.png"));
        }

        if (atlasTexture != null)
        {
            sprites.Forget(atlasTexture);
            atlasTexture.Dispose();
        }
    }

    private Model Plain(string name, Vector4 color, TestGltf.Geometry geometry, bool unlit)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, name, color, 0f, 0.8f);
        if (unlit)
        {
            Gltf.Toolkit.WithUnlit(material);
            Gltf.Toolkit.WithChannelColor(material, "BaseColor", color);
        }

        TestGltf.AddMesh(root, name, material, geometry);
        return TestGltf.Load(gpu.Context, root, name);
    }

    /// <summary>A 1 x 1 unlit, blended quad facing +Z for a text texture (put in with <see cref="Model.SetMaterialTexture" />).</summary>
    private Model TextQuad(string name, float aspect)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = TestGltf.Material(root, name, Vector4.One, 0f, 1f);
        Gltf.Toolkit.WithUnlit(material);
        Gltf.Toolkit.WithChannelColor(material, "BaseColor", Vector4.One);
        material.Alpha = Gltf.AlphaMode.BLEND;
        TestGltf.AddMesh(root, name, material, TestGltf.Quad(1f));
        return TestGltf.Load(gpu.Context, root, name);
    }

    private static Matrix4x4 Standing(Model model, Vector3 at, float height, float yaw)
    {
        Vector3 extent = model.BoundsMax - model.BoundsMin;
        float scale = height / MathF.Max(extent.Y, 1e-3f);
        Vector3 foot = new Vector3(model.BoundsCenter.X, model.BoundsMin.Y, model.BoundsCenter.Z);
        return Matrix4x4.CreateTranslation(-foot) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(at);
    }
}
