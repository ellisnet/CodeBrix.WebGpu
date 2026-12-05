using System;
using System.Collections.Generic;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using WebGpuGraphicsDemo.Rendering;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// A pond: a wave field (simulated on the GPU) under a water surface in a basin with grassy banks, an island rock,
/// trees and animals. The pointer stirs it - the host gives plain positions, the scene turns them into a field point
/// with WaterSurface.FieldPoint(camera.ScreenToRay(...)) and calls StirPress / StirMove / StirRelease. Without input
/// a script stirs a circle from 0.5 s to 2.5 s; rain starts at 3.5 s.
/// </summary>
internal sealed class PondScene : WaterSceneBase
{
    private const int StirPointer = 1;

    /// <summary>A stronger stir than WaveStir's default, so the rings read from this camera's height.</summary>
    private static readonly WaveStir Stir = new WaveStir { Drop = new WaveDrop { Radius = 0.35f, Depth = 0.22f }, Wake = new WaveWake { Radius = 0.3f, Strength = 0.3f } };

    private Model terrain;
    private Model rock;
    private WaveField field;
    private WaterSurface pond;
    private bool raining;
    private bool? chosenRain;
    private bool stirring;
    private double lastTime;
    private int width = 960;
    private int height = 540;

    /// <inheritdoc />
    public override string Key => "pond";

    /// <inheritdoc />
    public override string Title => "Water: a pond stirred by the pointer";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "A 288 x 192 wave field: its shores damp the rings, the island reflects them. Refraction, caustics, depth tint, glints, sheen, shadows.",
        "Drag across the water with the left button to stir it. Without input a script stirs a circle (0.5-2.5 s); rain from 3.5 s.",
        raining ? "NOW: raining (WaveRain, 6 drops a second)." : "NOW: no rain.",
    };

    /// <inheritdoc />
    public override string Controls => "Left drag on the water: stir   R: rain on / off";

    /// <inheritdoc />
    public override double[] DefaultStills => new[] { 1.0, 2.5, 5.0 };

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        if (!HasUserInput) Script(time);
        bool rain = chosenRain ?? time >= 3.5;
        if (rain != raining)
        {
            raining = rain;
            field.SetRain(rain ? new WaveRain { Rate = 6f, Seed = 7, Radius = (0.08f, 0.14f), Depth = (0.03f, 0.06f) } : null);
        }

        lastTime = time;
        Animate(Instances, delta);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        field?.Dispose();
        terrain?.Dispose();
        rock?.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override IEnumerable<WaterSurface> Surfaces() => new[] { pond };

    /// <inheritdoc />
    protected override void BeforePasses(SceneFrame frame)
    {
        width = frame.Width;
        height = frame.Height;
        field.Update(frame.Frame, frame.Delta);
    }

    /// <inheritdoc />
    protected override void Setup()
    {
        CreateRenderers();
        terrain = SceneKit.Terrain(Gpu, 22f, 160, Basin);
        rock = SceneKit.Build(Gpu, "rock", new Vector4(0.42f, 0.4f, 0.38f, 1f), 0f, 0.95f, SceneKit.Sphere(1f, 24, 12));
        Vector3 island = new Vector3(1.6f, -0.25f, -0.9f);
        Instances.Add(terrain.CreateInstance());
        Instances.Add(rock.CreateInstance(Matrix4x4.CreateScale(0.75f, 0.5f, 0.6f) * Matrix4x4.CreateTranslation(island)));
        foreach ((string name, float x, float z, float h) in new[] { ("tree", -6.2f, -3.2f, 3.2f), ("tree-tall", 5.8f, -3.8f, 3.6f), ("tree-autumn", 0.5f, -5.2f, 3.4f) })
        {
            Model model = Demo.Assets.Prop(name);
            Instances.Add(model.CreateInstance(SceneKit.Standing(model, new Vector3(x, Basin(x, z), z), h, x)));
        }

        foreach ((string name, float x, float z, float yaw) in new[] { ("fox", -4.6f, 2.6f, 2.4f), ("dog", 4.4f, 2.4f, -2.2f) })
        {
            Model model = Demo.Assets.Animal(name);
            ModelInstance animal = model.CreateInstance(SceneKit.Standing(model, new Vector3(x, Basin(x, z), z), 0.9f, yaw));
            animal.Animation.Play("idle");
            Instances.Add(animal);
        }

        Lighting = Day(new Vector3(-11f, -2f, -11f), new Vector3(11f, 5f, 11f));
        Camera.Position = new Vector3(0f, 5.2f, 9.5f);
        Camera.Target = new Vector3(0f, -0.4f, -0.5f);
        field = Gpu.CreateWaveField(new WaveFieldOptions { Columns = 288, Rows = 192, Size = new Vector2(12f, 8f), WaveSpeed = 1.4f, Damping = 0.7f, Label = "pond" });
        // The look of the WebPlatform sample's "Water pond" scene (its control defaults): the rings read clearly.
        pond = new WaterSurface
        {
            Size = new Vector2(12f, 8f),
            Grid = 192,
            Field = new WaterField(field.Surface, field.Size) { HeightScale = 2f },
            Detail = new WaterDetail { Strength = 0.045f, Wavelength = 2.19f, Speed = 0.4f },
            Look = new WaterLook { Refraction = 0.95f, Reflectivity = 2.5f, Roughness = 0.24f, SunGlint = 0.35f, Sheen = new WaterSheen { Strength = 0.4f, Scale = 0.125f, HeightGain = 7.5f } },
        };
        WaveMask shores = WaveMask.FromFunction(288, 192, (u, v) => SceneKit.SmoothStep(-0.18f, 0f, Basin((u - 0.5f) * 12f, (v - 0.5f) * 8f)));
        shores.AddDisc(new Vector2((island.X + 6f) / 12f, (island.Z + 4f) / 8f), 0.04f, 1f);
        field.SetMask(shores);
    }

    /// <inheritdoc />
    protected override void OnKey(char key)
    {
        if (key == 'r') chosenRain = !raining;
    }

    /// <inheritdoc />
    protected override void OnPointerDown(int button, Vector2 position, bool shift)
    {
        if (button == 1) field.StirPress(StirPointer, FieldPoint(position), Stir);
    }

    /// <inheritdoc />
    protected override void OnPointerMove(Vector2 position, Vector2 delta, int buttons, bool shift)
    {
        if ((buttons & 1) != 0) field.StirMove(StirPointer, FieldPoint(position), Stir);
    }

    /// <inheritdoc />
    protected override void OnPointerUp(int button, Vector2 position)
    {
        if (button == 1) field.StirRelease(StirPointer);
    }

    private static float Basin(float x, float z)
    {
        float r = MathF.Sqrt(((x / 6f) * (x / 6f)) + ((z / 4f) * (z / 4f)));
        return (-0.9f + (1.15f * SceneKit.SmoothStep(0.45f, 1.05f, r))) + (0.05f * MathF.Sin(x * 1.3f) * MathF.Cos(z * 1.7f));
    }

    private Vector2? FieldPoint(Vector2 pixel) => pond.FieldPoint(Camera.ScreenToRay(pixel.X, pixel.Y, width, height));

    /// <summary>A stir along a circle on the water between 0.5 s and 2.5 s, as a pointer would make it.</summary>
    private void Script(double time)
    {
        Vector2 Along(double t) => pond.ToField(new Vector3(MathF.Cos((float)t * 2.2f) * 2.6f, 0f, MathF.Sin((float)t * 2.2f) * 1.6f));
        if (!stirring && lastTime < 0.5 && time >= 0.5)
        {
            field.StirPress(StirPointer, Along(time), Stir);
            stirring = true;
        }
        else if (stirring && time >= 2.5)
        {
            field.StirRelease(StirPointer);
            stirring = false;
        }
        else if (stirring)
        {
            field.StirMove(StirPointer, Along(time), Stir);
        }
    }
}
