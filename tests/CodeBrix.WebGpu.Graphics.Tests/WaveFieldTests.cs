using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The wave field on the GPU: it agrees with its CPU twin, a drop spreads and meets the edges as the edge mode says
/// (reflect, absorb, wrap), a mask blocks waves, the clock rules (delta 0, one update per frame, reset), and stirring with
/// a picking ray through a water surface.
/// </summary>
public class WaveFieldTests : IClassFixture<GraphicsGpuFixture>
{
    private readonly GraphicsGpuFixture gpu;

    public WaveFieldTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    /// <summary>The heights of the field's picture read back (row by row).</summary>
    internal static float[] Heights(WaveField field)
    {
        byte[] bytes = field.Surface.ReadPixels();
        ReadOnlySpan<Half> halves = MemoryMarshal.Cast<byte, Half>(bytes);
        float[] heights = new float[halves.Length / 4];
        for (int index = 0; index < heights.Length; index++) heights[index] = (float)halves[index * 4];
        return heights;
    }

    private void Run(WaveField field, int frames, double delta = 1.0 / 60.0)
    {
        for (int index = 0; index < frames; index++)
        {
            using GraphicsFrame frame = gpu.Context.BeginFrame();
            field.Update(frame, delta);
            frame.Submit();
        }
    }

    [Fact]
    public void the_gpu_field_agrees_with_its_cpu_twin()
    {
        //Arrange - the WebPlatform probe: 64 x 64, a drop and rain, 100 frames of 1/60 s (200 steps)
        gpu.RequireDevice();
        WaveFieldOptions options = new WaveFieldOptions { Columns = 64, Rows = 64, Size = new Vector2(4f, 4f), Label = "probe" };
        using WaveField field = gpu.Context.CreateWaveField(options);
        CpuWaveField cpu = new CpuWaveField(options);
        WaveRain rain = new WaveRain { Rate = 6f };
        field.SetRain(rain);
        cpu.SetRain(rain);
        field.Drop(WaveDrop.At(new Vector2(1.3f, 2.1f)));
        cpu.Drop(WaveDrop.At(new Vector2(1.3f, 2.1f)));

        //Act
        for (int index = 0; index < 100; index++)
        {
            using GraphicsFrame frame = gpu.Context.BeginFrame();
            field.Update(frame, 1.0 / 60.0);
            frame.Submit();
            cpu.Update(1.0 / 60.0);
        }

        float difference = cpu.HeightDifference(field.Surface.ReadPixels());
        float largest = cpu.Surface.ToArray().Max(t => MathF.Abs(t.X));

        //Assert - the GPU stores halves: within a thousandth of the heights
        field.StepsTaken.Should().Be(200);
        cpu.StepsTaken.Should().Be(200);
        largest.Should().BeGreaterThan(1e-4f);
        difference.Should().BeLessThanOrEqualTo((2e-3f * largest) + 1e-6f);
        gpu.Context.TakeErrors().Should().BeEmpty();
    }

    [Theory]
    [InlineData(WaveEdgeKind.Reflect)]
    [InlineData(WaveEdgeKind.Absorb)]
    [InlineData(WaveEdgeKind.Wrap)]
    public void each_edge_mode_matches_the_cpu_twin(WaveEdgeKind kind)
    {
        //Arrange - a drop near the right edge, run long enough to meet it
        gpu.RequireDevice();
        WaveEdge edge = kind switch { WaveEdgeKind.Absorb => WaveEdge.Absorb(8), WaveEdgeKind.Wrap => WaveEdge.Wrap, _ => WaveEdge.Reflect };
        WaveFieldOptions options = new WaveFieldOptions { Columns = 48, Rows = 32, Size = new Vector2(4.8f, 3.2f), WaveSpeed = 2f, Damping = 1f, Edge = edge };
        using WaveField field = gpu.Context.CreateWaveField(options);
        CpuWaveField cpu = new CpuWaveField(options);
        field.Drop(new WaveDrop(new Vector2(4.2f, 1.6f), 0.2f, 0.05f));
        cpu.Drop(new WaveDrop(new Vector2(4.2f, 1.6f), 0.2f, 0.05f));

        //Act
        for (int index = 0; index < 40; index++)
        {
            using GraphicsFrame frame = gpu.Context.BeginFrame();
            field.Update(frame, 1.0 / 60.0);
            frame.Submit();
            cpu.Update(1.0 / 60.0);
        }

        float largest = cpu.Surface.ToArray().Max(t => MathF.Abs(t.X));

        //Assert
        cpu.HeightDifference(field.Surface.ReadPixels()).Should().BeLessThanOrEqualTo((2e-3f * largest) + 1e-6f);
    }

    [Fact]
    public void a_drop_spreads_and_the_edges_reflect_absorb_or_wrap()
    {
        //Arrange - 64 x 64 cells of 0.1, speed 2, no damping; a drop 0.3 from the left edge
        gpu.RequireDevice();
        WaveField Make(WaveEdge edge) => gpu.Context.CreateWaveField(new WaveFieldOptions { Columns = 64, Rows = 64, Size = new Vector2(6.4f), WaveSpeed = 2f, Damping = 1f, Edge = edge });
        using WaveField reflect = Make(WaveEdge.Reflect);
        using WaveField absorb = Make(WaveEdge.Absorb());
        using WaveField wrap = Make(WaveEdge.Wrap);
        foreach (WaveField field in new[] { reflect, absorb, wrap }) field.Drop(new WaveDrop(new Vector2(0.3f, 3.2f), 0.2f, 0.1f));

        //Act - 0.4 s: the ring has a radius of 0.8, so through the wrap it shows near the right edge (x 5.6..6.4)
        foreach (WaveField field in new[] { reflect, absorb, wrap }) Run(field, 24);
        float RightEdge(float[] h) => Enumerable.Range(0, 64).SelectMany(row => Enumerable.Range(58, 6).Select(column => MathF.Abs(h[(row * 64) + column]))).Max();
        float rightReflect = RightEdge(Heights(reflect));
        float rightWrap = RightEdge(Heights(wrap));
        float centre = Heights(reflect)[(32 * 64) + 10];

        // Then 6 s more: everything has met the edges; the absorbing field has lost almost all of it
        foreach (WaveField field in new[] { reflect, absorb }) Run(field, 360);
        double Energy(float[] h) => h.Sum(v => (double)v * v);
        double kept = Energy(Heights(absorb)) / Energy(Heights(reflect));

        //Assert
        centre.Should().NotBe(0f);
        rightReflect.Should().BeLessThan(1e-4f);
        rightWrap.Should().BeGreaterThan(1e-3f);
        kept.Should().BeLessThan(0.1);
        gpu.Context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void a_solid_mask_blocks_waves_and_stays_dry()
    {
        //Arrange - a wall across the middle (columns 31-32) with a drop on the left
        gpu.RequireDevice();
        WaveFieldOptions options = new WaveFieldOptions { Columns = 64, Rows = 64, Size = new Vector2(6.4f), WaveSpeed = 2f, Damping = 1f };
        using WaveField open = gpu.Context.CreateWaveField(options);
        using WaveField walled = gpu.Context.CreateWaveField(options);
        WaveMask wall = WaveMask.FromFunction(64, 64, (u, _) => u > 0.48f && u < 0.52f ? 1f : 0f);
        walled.SetMask(wall);
        Action wrongGrid = () => walled.SetMask(new WaveMask(32, 64));
        foreach (WaveField field in new[] { open, walled }) field.Drop(new WaveDrop(new Vector2(2f, 3.2f), 0.25f, 0.1f));

        //Act - 1.5 s: the ring has passed x = 3.2 into the right half
        Run(open, 90);
        Run(walled, 90);
        float[] a = Heights(open);
        float[] b = Heights(walled);
        float RightHalf(float[] h) => Enumerable.Range(0, 64).SelectMany(row => Enumerable.Range(40, 24).Select(column => MathF.Abs(h[(row * 64) + column]))).Max();
        float InWall(float[] h) => Enumerable.Range(0, 64 * 64).Where(i => wall.Cells[i] >= 1f).Max(i => MathF.Abs(h[i]));

        //Assert
        RightHalf(a).Should().BeGreaterThan(1e-3f);
        RightHalf(b).Should().BeLessThan(0.05f * RightHalf(a));
        InWall(b).Should().Be(0f);
        wrongGrid.Should().Throw<ArgumentException>();
        gpu.Context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void Update_follows_the_clock_once_per_frame_and_Reset_calms_the_water()
    {
        //Arrange
        gpu.RequireDevice();
        using WaveField field = gpu.Context.CreateWaveField(new WaveFieldOptions { Columns = 32, Rows = 32, Size = new Vector2(3.2f) });
        field.Drop(new WaveDrop(new Vector2(1.6f), 0.2f, 0.05f));
        Run(field, 3);
        float[] before = Heights(field);

        //Act
        using (GraphicsFrame frame = gpu.Context.BeginFrame())
        {
            field.Update(frame, 0.0); // a paused clock: nothing recorded
            frame.Submit();
        }

        float[] paused = Heights(field);
        int pausedSteps = field.LastStepCount;
        Action twice;
        using (GraphicsFrame frame = gpu.Context.BeginFrame())
        {
            field.Update(frame, 1.0 / 60.0);
            twice = () => field.Update(frame, 1.0 / 60.0);
            twice.Should().Throw<InvalidOperationException>();
            frame.Submit();
        }

        using (GraphicsFrame frame = gpu.Context.BeginFrame())
        {
            field.Reset(frame);
            frame.Submit();
        }

        float[] calm = Heights(field);

        //Assert
        paused.Should().Equal(before);
        pausedSteps.Should().Be(0);
        before.Max(MathF.Abs).Should().BeGreaterThan(1e-3f);
        calm.Should().OnlyContain(h => h == 0f);
        field.StepsTaken.Should().Be(0);
        field.SimulatedTime.Should().Be(0);
        gpu.Context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void stirring_with_a_picking_ray_presses_a_drop_where_the_ray_meets_the_water()
    {
        //Arrange - a 4 x 4 pond at the origin, its field 32 x 32 cells over the same 4 x 4 units, seen from above
        gpu.RequireDevice();
        using WaveField field = gpu.Context.CreateWaveField(new WaveFieldOptions { Columns = 32, Rows = 32, Size = new Vector2(4f) });
        WaterSurface pond = new WaterSurface { Size = new Vector2(4f), Field = WaterField.Of(field) };
        Camera camera = new Camera { Position = new Vector3(0f, 6f, 0.01f), Target = Vector3.Zero };
        Vector3 aim = new Vector3(1f, 0f, -1f);
        Vector3 screen = camera.WorldToScreen(aim, 200, 200);
        Ray ray = camera.ScreenToRay(screen.X, screen.Y, 200, 200);

        //Act
        Vector2? point = pond.FieldPoint(ray);
        field.StirPress(1, point);
        Run(field, 1);
        float[] h = Heights(field);
        int deepest = Enumerable.Range(0, h.Length).OrderBy(i => h[i]).First();
        field.StirRelease(1);

        //Assert - the field point of (1, 0, -1) is (3, 1); the deepest cell is there
        Vector2.Distance(point.Value, new Vector2(3f, 1f)).Should().BeLessThan(0.05f);
        (deepest % 32).Should().BeInRange(23, 24);
        (deepest / 32).Should().BeInRange(7, 8);
        field.StirringPointer.Should().BeNull();
        gpu.Context.TakeErrors().Should().BeEmpty();
    }
}
