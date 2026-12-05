using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// Open water: a wind sea of Gerstner waves (OpenWaterWaves.FromWind) to the horizon, an exact function of time, so
/// a barrel floats on it from the CPU side: WaterSurface.HeightAt gives its height and NormalAt its tilt, every frame.
/// The sun ahead lays a glitter path; the barrel's shadow lies on the water.
/// </summary>
internal sealed class LakeScene : WaterSceneBase
{
    private readonly Vector3[] floatingAt = { new Vector3(1.4f, 0f, 7.5f), new Vector3(-3.5f, 0f, 1f), new Vector3(4f, 0f, -6f) };
    private readonly ModelInstance[] floating = new ModelInstance[3];
    private Matrix4x4 barrelRest;
    private WaterSurface ocean;

    /// <inheritdoc />
    public override string Key => "lake";

    /// <inheritdoc />
    public override string Title => "Water: open water, a floating barrel";

    /// <inheritdoc />
    public override string[] Legend => new[]
    {
        "A 9 m/s wind sea (12 Gerstner waves) on a 260 m square; the sun ahead lays a glitter path that blooms.",
        "The barrels float: WaterSurface.HeightAt / NormalAt (exact in time) place and tilt them every frame.",
        "Their shadows fall on the water (the sun's shadow map is read by the water too).",
    };

    /// <inheritdoc />
    public override double[] DefaultStills => new[] { 1.0, 2.5, 4.0 };

    /// <inheritdoc />
    public override void Update(double time, double delta)
    {
        float drift = (float)time * 0.4f;
        Camera.Position = new Vector3(MathF.Sin(drift * 0.3f) * 2f, 3.2f, 14f);
        Camera.Target = new Vector3(0f, 0.4f, -6f);
        for (int index = 0; index < floating.Length; index++)
        {
            Vector3 place = floatingAt[index];
            float height = ocean.HeightAt(place.X, place.Z, time);
            Vector3 normal = ocean.NormalAt(place.X, place.Z, time);
            Vector3 axis = Vector3.Cross(Vector3.UnitY, normal);
            Quaternion tilt = axis.LengthSquared() > 1e-8f ? Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(normal.Y, -1f, 1f))) : Quaternion.Identity;
            floating[index].World = barrelRest * Matrix4x4.CreateFromQuaternion(tilt) * Matrix4x4.CreateTranslation(place.X, height, place.Z);
        }
    }

    /// <inheritdoc />
    public override void AddStats(List<string> lines)
    {
        base.AddStats(lines);
        lines.Add(string.Format(CultureInfo.InvariantCulture, "nearest barrel at height {0:0.000} m", floating[0].World.Translation.Y));
    }

    /// <inheritdoc />
    protected override IEnumerable<WaterSurface> Surfaces() => new[] { ocean };

    /// <inheritdoc />
    protected override void Setup()
    {
        CreateRenderers();
        Model barrel = Demo.Assets.Prop("barrel");

        // The barrel lies on its side, half under water: its centre on the water level.
        Vector3 extent = barrel.BoundsMax - barrel.BoundsMin;
        float scale = 1.1f / MathF.Max(extent.Y, 1e-3f);
        barrelRest = Matrix4x4.CreateTranslation(-barrel.BoundsCenter) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationZ(MathF.PI / 2f) * Matrix4x4.CreateTranslation(0f, 0.15f, 0f);
        for (int index = 0; index < floating.Length; index++)
        {
            floating[index] = barrel.CreateInstance();
            Instances.Add(floating[index]);
        }

        ocean = new WaterSurface { Size = new Vector2(260f), Grid = 400, OpenWaves = OpenWaterWaves.FromWind(-1.2f, 9f, 12, 3), Look = new WaterLook { SunGlint = 0.45f } };
        Lighting = Day(new Vector3(-20f, -6f, -20f), new Vector3(20f, 8f, 20f));
        Lighting.LightDirection = Vector3.Normalize(new Vector3(0.3f, -0.5f, 0.8f));
    }
}
