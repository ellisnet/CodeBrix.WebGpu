using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The frame timer: the smoothing, the sums per name, the options' check and the summary line (ported from the crate's
/// frame_timer.rs); on the GPU, CPU times on any device, "gpu n/a" without timestamp queries, and GPU times that arrive
/// later without any call waiting for the GPU. That last test bounds the time of the timer's calls to 5 ms, which other
/// tests on the same GPU and processor now and then used up, so the class runs alone (its other tests are quick).
/// </summary>
[Collection(nameof(RunAloneCollection))]
public class FrameTimerTests : IClassFixture<FeatureGpuFixture>
{
    private readonly FeatureGpuFixture gpu;

    public FrameTimerTests(FeatureGpuFixture fixture)
    {
        gpu = fixture;
    }

    [Fact]
    public void RollingMean_averages_the_last_values_of_its_window()
    {
        //Arrange
        RollingMean mean = new RollingMean(3);
        RollingMean last = new RollingMean(0);

        //Act / Assert
        mean.Mean.Should().Be(0.0);
        mean.Push(3.0).Should().Be(3.0);
        mean.Push(6.0).Should().Be(4.5);
        mean.Push(9.0).Should().Be(6.0);
        mean.Push(12.0).Should().Be(9.0);
        mean.Push(0.0).Should().Be(7.0);
        last.Push(5.0);
        last.Push(2.0).Should().Be(2.0);
    }

    [Fact]
    public void RollingMean_does_not_drift_over_many_frames()
    {
        //Arrange
        RollingMean mean = new RollingMean(30);

        //Act
        for (int index = 0; index < 100_000; index++) mean.Push(index % 2 == 0 ? 0.1 : 16.7);

        //Assert
        Math.Abs(mean.Mean - 8.4).Should().BeLessThan(1e-9);
    }

    [Fact]
    public void SumByName_adds_passes_of_one_name_in_the_order_first_marked()
    {
        //Arrange
        KeyValuePair<string, double>[] passes = { new("scene", 2.0), new("bloom", 0.5), new("scene", 1.0) };

        //Act
        List<KeyValuePair<string, double>> summed = FrameTimer.SumByName(passes);

        //Assert
        summed.Should().Equal(new KeyValuePair<string, double>("scene", 3.0), new KeyValuePair<string, double>("bloom", 0.5));
    }

    [Fact]
    public void the_options_have_defaults_and_max_passes_is_checked()
    {
        //Arrange
        FrameTimerOptions options = new FrameTimerOptions();
        Action none = () => FrameTimer.CheckMaxPasses(0);
        Action tooMany = () => FrameTimer.CheckMaxPasses(2049);

        //Act / Assert
        (options.MaxPasses, options.SmoothingFrames).Should().Be((16, 30));
        FrameTimer.CheckMaxPasses(1);
        FrameTimer.CheckMaxPasses(2048);
        none.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*1 to 2048*");
        tooMany.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ToString_reads_as_one_line_with_gpu_not_available()
    {
        //Arrange
        FrameTimings unavailable = new FrameTimings { Frame = 3, CpuMilliseconds = 1.234, CpuMillisecondsSmoothed = 1.1, Counts = new[] { new KeyValuePair<string, long>("draw calls", 12) } };
        FrameTimings waiting = new FrameTimings { GpuAvailable = true };
        FrameTimings measured = new FrameTimings
        {
            GpuAvailable = true,
            GpuFrame = 1,
            GpuTotalMilliseconds = 2.5,
            GpuTotalMillisecondsSmoothed = 2.25,
            Passes = new[] { new PassTiming("scene", 2.0, 1.75), new PassTiming("bloom", 0.5, 0.5) },
        };

        //Act / Assert
        unavailable.ToString().Should().Be("cpu 1.23 ms (1.10) | gpu n/a | draw calls 12");
        waiting.ToString().Should().Be("cpu 0.00 ms (0.00) | gpu ...");
        measured.ToString().Should().Be("cpu 0.00 ms (0.00) | gpu 2.50 ms (2.25): scene 1.75, bloom 0.50");
    }

    [Fact]
    public void MillisecondsFromTicks_converts_pairs_and_zeroes_unwritten_ones()
    {
        //Arrange
        ulong[] ticks = { 1000, 3000, 0, 500, 900, 800 };
        double[] milliseconds = new double[3];

        //Act
        FrameTimer.MillisecondsFromTicks(ticks, 1_000_000.0, milliseconds);

        //Assert
        milliseconds.Should().Equal(2000.0, 0.0, 0.0);
    }

    [Fact]
    public void a_device_without_timestamp_queries_gets_cpu_times_and_gpu_not_available()
    {
        //Arrange - a plain context (no optional features asked for)
        GraphicsContext.TryCreate(new GraphicsContextOptions { Label = "plain timer" }, out GraphicsContext context, out string reason);
        Assert.SkipWhen(context == null, "No WebGPU device: " + reason);
        using GraphicsContext owned = context;
        Assert.SkipWhen(context.HasFeature(FeatureName.TimestampQuery), "This device has timestamp queries without asking.");
        using FrameTimer timer = context.CreateFrameTimer();
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(16, 16);

        //Act
        for (int index = 0; index < 3; index++)
        {
            timer.BeginFrame();
            using GraphicsFrame frame = context.BeginFrame();
            RenderPassOptions options = new RenderPassOptions { Timestamps = timer.Pass("scene") };
            options.Timestamps.IsEmpty.Should().BeTrue();
            using (frame.BeginRenderPass(target.View, Color4.Black, null, in options))
            {
            }

            timer.SetCount("draw calls", 7);
            Thread.Sleep(2);
            timer.EndFrame(frame);
            frame.Submit();
        }

        //Assert
        timer.GpuAvailable.Should().BeFalse();
        timer.Timings.Frame.Should().Be(3);
        timer.Timings.CpuMilliseconds.Should().BeGreaterThan(1.0);
        timer.Timings.GpuTotalMilliseconds.Should().BeNull();
        timer.Timings.ToString().Should().Contain("| gpu n/a | draw calls 7");
        context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void the_gpu_times_arrive_a_few_frames_later_without_any_call_waiting()
    {
        //Arrange
        gpu.Require(FeatureName.TimestampQuery);
        GraphicsContext context = gpu.Context;
        using FrameTimer timer = context.CreateFrameTimer(new FrameTimerOptions { MaxPasses = 2, SmoothingFrames = 4 });
        using HeadlessRenderTarget target = context.CreateHeadlessTarget(256, 256, withDepth: false);
        using GpuShader shader = context.CreateShader(TestShaders.FullScreenRed);
        using GpuRenderPipeline pipeline = context.CreateRenderPipeline(shader).WithColorTarget(TextureFormat.RGBA8Unorm).Build();
        Stopwatch call = new Stopwatch();
        List<double> callMilliseconds = new List<double>();
        int frames = 0;

        //Act - frames until the results come back (each call of the timer timed)
        while (timer.Timings.GpuFrame == null && frames < 500)
        {
            call.Restart();
            timer.BeginFrame();
            callMilliseconds.Add(call.Elapsed.TotalMilliseconds);
            using GraphicsFrame frame = context.BeginFrame();
            foreach (string name in new[] { "scene", "scene", "extra" })
            {
                RenderPassOptions options = new RenderPassOptions { Timestamps = timer.Pass(name) };
                using RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black, null, in options);
                pass.SetPipeline(pipeline);
                pass.Draw(3);
            }

            call.Restart();
            timer.EndFrame(frame);
            callMilliseconds.Add(call.Elapsed.TotalMilliseconds);
            frame.Submit();
            frames++;
            Thread.Sleep(1);
        }

        //Assert - two passes timed per frame (the third found the slots used up), one name added up
        timer.GpuAvailable.Should().BeTrue();
        timer.Timings.GpuFrame.Should().NotBeNull();
        timer.Timings.GpuFrame.Value.Should().BeLessThan(timer.Timings.Frame);
        timer.Timings.Passes.Count.Should().Be(1);
        timer.Timings.Passes[0].Name.Should().Be("scene");
        timer.Timings.GpuTotalMilliseconds.Value.Should().BeGreaterThan(0.0);
        timer.Timings.GpuTotalMilliseconds.Value.Should().BeLessThan(1000.0);
        timer.Timings.ToString().Should().Contain(": scene ");
        // No call waits for the GPU. A timer that waited would wait in EVERY frame (each frame's results are read the
        // same way), so the wait shows in the TYPICAL call: the median of all the calls is what is bounded. A single
        // call that the operating system preempted under heavy parallel load (seen once at 76 ms) moves the median
        // nothing, where a bound on the slowest call failed for it.
        callMilliseconds.Sort();
        callMilliseconds.Count.Should().BeGreaterThan(2);
        callMilliseconds[callMilliseconds.Count / 2].Should().BeLessThan(5.0);
        context.TakeErrors().Should().BeEmpty();
    }
}
