using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// Flowing and shaped water, alternating: a river whose WaterSurface.Flow carries the fine ripples and the caustic net
/// downstream (exact in time), and two pools over a sunken tiled floor shaped by masks - WaterCoverage.Ellipse and
/// WaterCoverage.Polygon - with soft edges and nothing drawn outside them.
/// </summary>
internal sealed class RiverScene : WaterSceneBase
{
    private readonly List<ModelInstance> riverScene = new List<ModelInstance>();
    private readonly List<ModelInstance> poolScene = new List<ModelInstance>();
    private Model riverTerrain;
    private Model tiles;
    private WaterSurface river;
    private WaterSurface oval;
    private WaterSurface outlined;
    private WaterMask ellipseMask;
    private WaterMask polygonMask;
    private SceneLighting riverLight;
    private SceneLighting poolLight;
    private int? chosenMode;
    private int mode;

    /// <inheritdoc />
    public override string Key => "river";

    /// <inheritdoc />
    public override string Title => "Water: flowing and shaped water";

    /// <inheritdoc />
    public override string[] Legend => mode == 0
        ? new[]
        {
            "NOW: a river with Flow (1.4, 0): the ripples and the caustic net move downstream (to the right).",
            "The flow is exact in time - a seek or a long run shows no jump. The two scenes alternate every 3 s.",
        }
        : new[]
        {
            "NOW: two pools shaped by masks: WaterCoverage.Ellipse and WaterCoverage.Polygon (feather 3 cells).",
            "Soft edges; outside a mask nothing is drawn, neither colour nor depth. The two scenes alternate every 3 s.",
        };

    /// <inheritdoc />
    public override string Controls => "M: the other scene";

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        mode = chosenMode ?? CycledMode(time, 2);
        Instances.Clear();
        Instances.AddRange(mode == 0 ? riverScene : poolScene);
        Lighting = mode == 0 ? riverLight : poolLight;
        if (mode == 0)
        {
            Camera.Position = new Vector3(-5f, 3.4f, 6.5f);
            Camera.Target = new Vector3(1f, -0.4f, 0f);
        }
        else
        {
            Camera.Position = new Vector3(0f, 7.5f, 7.5f);
            Camera.Target = new Vector3(0f, -0.5f, 0f);
        }

        Animate(Instances, delta);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        ellipseMask?.Dispose();
        polygonMask?.Dispose();
        riverTerrain?.Dispose();
        tiles?.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override IEnumerable<WaterSurface> Surfaces() => mode == 0 ? new[] { river } : new[] { oval, outlined };

    /// <inheritdoc />
    protected override void Setup()
    {
        CreateRenderers();
        riverTerrain = SceneKit.Terrain(Gpu, 40f, 240, Channel);
        riverScene.Add(riverTerrain.CreateInstance());
        Model tree = Demo.Assets.Prop("tree");
        riverScene.Add(tree.CreateInstance(SceneKit.Standing(tree, new Vector3(2f, Channel(2f, -3.6f), -3.6f), 3f, 0.7f)));
        Model fox = Demo.Assets.Animal("fox");
        ModelInstance watcher = fox.CreateInstance(SceneKit.Standing(fox, new Vector3(5.5f, Channel(5.5f, 3.4f), 3.4f), 0.9f, 2.8f));
        watcher.Animation.Play("idle");
        riverScene.Add(watcher);
        river = new WaterSurface { Size = new Vector2(40f, 6f), Grid = 160, Flow = new Vector2(1.4f, 0f), Detail = new WaterDetail { Strength = 0.09f, Wavelength = 0.6f, Speed = 0.3f } };
        riverLight = Day(new Vector3(-20f, -2f, -12f), new Vector3(20f, 5f, 12f));

        tiles = Checker(18f, 18);
        poolScene.Add(tiles.CreateInstance(Matrix4x4.CreateRotationX(-MathF.PI / 2f) * Matrix4x4.CreateTranslation(0f, -0.7f, 0f)));
        Model dog = Demo.Assets.Animal("dog");
        ModelInstance swimmer = dog.CreateInstance(SceneKit.Standing(dog, new Vector3(0f, -0.7f, -1.5f), 1f, 0.2f));
        swimmer.Animation.Play("idle");
        poolScene.Add(swimmer);
        ellipseMask = Gpu.CreateWaterMask(WaterCoverage.Ellipse(160, 128, 3f));
        Vector2[] outline = { new Vector2(0.08f, 0.1f), new Vector2(0.62f, 0.06f), new Vector2(0.92f, 0.38f), new Vector2(0.7f, 0.55f), new Vector2(0.9f, 0.9f), new Vector2(0.3f, 0.94f), new Vector2(0.12f, 0.6f) };
        polygonMask = Gpu.CreateWaterMask(WaterCoverage.Polygon(160, 160, outline, 3f));
        OpenWaterWaves ripples = new OpenWaterWaves(new[] { new GerstnerWave { Wavelength = 1.6f, Amplitude = 0.02f, Direction = 0.6f } });
        oval = new WaterSurface { Center = new Vector3(-3.4f, 0f, 0f), Size = new Vector2(6f, 4.8f), Grid = 96, Mask = ellipseMask, OpenWaves = ripples };
        outlined = new WaterSurface { Center = new Vector3(3.4f, 0f, 0f), Size = new Vector2(5.2f, 5.2f), Grid = 96, Mask = polygonMask, OpenWaves = ripples };
        poolLight = Day(new Vector3(-9f, -2f, -9f), new Vector3(9f, 3f, 9f));
    }

    /// <inheritdoc />
    protected override void OnKey(char key)
    {
        if (key == 'm') chosenMode = (mode + 1) % 2;
    }

    private static float Channel(float x, float z) => -0.75f + (1.05f * SceneKit.SmoothStep(1.1f, 2.6f, MathF.Abs(z + (0.4f * MathF.Sin(x * 0.35f))))) + (0.04f * MathF.Sin(x * 2.1f) * MathF.Cos(z * 3.3f));

    /// <summary>A tiled floor: a quad of <paramref name="tiles" /> x <paramref name="tiles" /> blue and cream squares (vertex colours on a grid).</summary>
    private Model Checker(float size, int tiles)
    {
        List<Vector3> positions = new List<Vector3>();
        List<Vector3> normals = new List<Vector3>();
        List<Vector2> uvs = new List<Vector2>();
        List<Vector4> colors = new List<Vector4>();
        List<int> indices = new List<int>();
        float step = size / tiles;
        for (int row = 0; row < tiles; row++)
        {
            for (int column = 0; column < tiles; column++)
            {
                bool dark = (row + column) % 2 == 0;
                Vector4 color = dark ? SceneKit.Color(70, 110, 150) : SceneKit.Color(235, 230, 215);
                float x0 = (column * step) - (size / 2f);
                float y0 = (row * step) - (size / 2f);
                int first = positions.Count;
                positions.AddRange(new[] { new Vector3(x0, y0, 0f), new Vector3(x0 + step, y0, 0f), new Vector3(x0 + step, y0 + step, 0f), new Vector3(x0, y0 + step, 0f) });
                for (int corner = 0; corner < 4; corner++)
                {
                    normals.Add(Vector3.UnitZ);
                    uvs.Add(Vector2.Zero);
                    colors.Add(color);
                }

                indices.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
            }
        }

        return SceneKit.Build(Gpu, "tiles", Vector4.One, 0f, 0.9f, new SceneKit.Geometry { Positions = positions.ToArray(), Normals = normals.ToArray(), TexCoords = uvs.ToArray(), Colors = colors.ToArray(), Indices = indices.ToArray() });
    }
}
