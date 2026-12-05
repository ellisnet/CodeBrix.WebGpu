using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using CodeBrix.WebGpu.Graphics.Water;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The water's scene capture against targets made and disposed frame after frame: a released native view handle is
/// freed memory that a later target's view may reuse, so the capture must never recognise a target - or reuse the
/// depth-reading bind group made for one - by its handle alone (a stale group copied the previous target's depth, and
/// the pond's water vanished from that frame).
/// </summary>
public class SceneCaptureTests : IClassFixture<GraphicsGpuFixture>
{
    private const int Size = 16;
    private readonly GraphicsGpuFixture gpu;

    public SceneCaptureTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    public static IEnumerable<object[]> SampleCounts => new[] { new object[] { 1 }, new object[] { 4 } };

    [Fact]
    public void DepthGroup_never_hands_a_disposed_textures_group_to_a_texture_with_the_same_view_handle()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using WaterRenderer water = context.CreateWaterRenderer();
        using GpuTexture depth = context.CreateDepthTexture(Size, Size, TextureFormat.Depth32Float, "new target depth");

        // The wrapper plays the disposed target's depth: a different texture object whose view is the SAME native handle,
        // as a new target's view is when the allocator reuses a released view's memory.
        GpuTexture disposed = context.WrapTexture(depth.Handle, depth.View, depth.Format, Size, Size, "old target depth");
        GpuBindGroup old = water.Capture.DepthGroup(DepthRead.Single, disposed);
        disposed.Dispose();

        //Act
        GpuBindGroup made = water.Capture.DepthGroup(DepthRead.Single, depth);
        GpuBindGroup again = water.Capture.DepthGroup(DepthRead.Single, depth);

        //Assert
        made.Should().NotBeSameAs(old);
        old.IsDisposed.Should().BeTrue();
        again.Should().BeSameAs(made);
        water.Capture.KeptDepthGroups.Should().Be(1);
        context.TakeErrors().Should().BeEmpty();
    }

    [Fact]
    public void IsTarget_is_false_once_the_captured_target_is_disposed()
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using WaterRenderer water = context.CreateWaterRenderer();
        HeadlessRenderTarget target = context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA16Float);

        // The view as a pass would see it: after the dispose its colour handle is only a number, which a later target's
        // view may be given again.
        RenderTargetView view = target.View;
        bool captured;
        using (GraphicsFrame frame = context.BeginFrame())
        {
            using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black)) { }
            water.CaptureScene(frame, target);
            captured = water.Capture.IsTarget(view);
            frame.Submit();
        }

        //Act
        target.Dispose();

        //Assert
        captured.Should().BeTrue();
        water.Capture.IsTarget(view).Should().BeFalse();
        context.TakeErrors().Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void Capture_copies_the_depth_of_each_new_target_after_the_last_was_disposed(int samples)
    {
        //Arrange
        gpu.RequireDevice();
        GraphicsContext context = gpu.Context;
        using WaterRenderer water = context.CreateWaterRenderer();
        List<string> wrong = new List<string>();
        const int Targets = 48;

        //Act
        for (int index = 0; index < Targets; index++)
        {
            float clear = (index + 1) / (float)(Targets + 2);
            using HeadlessRenderTarget target = samples == 1
                ? context.CreateHeadlessTarget(Size, Size, TextureFormat.RGBA16Float)
                : context.CreateHeadlessTargetWithSamples(Size, Size, samples, TextureFormat.RGBA16Float);
            using (GraphicsFrame frame = context.BeginFrame())
            {
                using (RenderPass pass = frame.BeginRenderPass(target.View, Color4.Black, clear)) { }
                water.CaptureScene(frame, target);
                frame.Submit();
            }

            float copied = MemoryMarshal.Cast<byte, float>(water.Capture.Depth.ReadPixels())[(Size / 2 * Size) + (Size / 2)];
            if (copied != clear) wrong.Add("target " + index + ": copied " + copied + ", cleared to " + clear);
        }

        //Assert
        wrong.Should().BeEmpty();
        water.Capture.KeptDepthGroups.Should().Be(1);
        context.TakeErrors().Should().BeEmpty();
    }
}
