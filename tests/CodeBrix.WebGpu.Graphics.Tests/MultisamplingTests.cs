using System;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The multisampling rules on the CPU: the accepted sample counts and their messages, the usage of multisampled
/// textures, the plan of which buffers a target makes, keeps or drops, the target formats pipelines are keyed by, and
/// the check that a pipeline agrees with the target of its pass.
/// </summary>
public class MultisamplingTests
{
    private const int Width = 800;
    private const int Height = 600;
    private const TextureFormat Format = TextureFormat.BGRA8Unorm;

    [Fact]
    public void only_one_and_four_samples_are_accepted()
    {
        //Assert
        Multisampling.SampleCounts.Should().Equal(1, 4);
        Multisampling.IsSupported(1).Should().BeTrue();
        Multisampling.IsSupported(4).Should().BeTrue();
        foreach (int refused in new[] { 0, 2, 3, 8, 16 })
        {
            Action check = () => Multisampling.CheckSampleCount(refused, "a headless render target", "count");
            string message = check.Should().Throw<ArgumentOutOfRangeException>().Which.Message;
            message.Should().StartWith("A headless render target cannot use a sample count of " + refused);
            message.Should().Contain("1 (no multisampling) and 4");
        }
    }

    [Fact]
    public void MultisampledUsage_lets_a_depth_texture_be_bound_for_reading_and_keeps_colour_a_render_attachment()
    {
        //Act
        TextureUsage depth = Multisampling.MultisampledUsage(TextureFormat.Depth32Float);

        //Assert
        depth.HasFlag(TextureUsage.RenderAttachment | TextureUsage.TextureBinding).Should().BeTrue();
        depth.HasFlag(TextureUsage.StorageBinding).Should().BeFalse("WebGPU forbids storage on a multisampled texture");
        Multisampling.MultisampledUsage(TextureFormat.Depth24Plus).HasFlag(TextureUsage.TextureBinding).Should().BeTrue();
        foreach (TextureFormat color in new[] { TextureFormat.RGBA16Float, TextureFormat.RGBA8Unorm, TextureFormat.BGRA8UnormSrgb }) Multisampling.MultisampledUsage(color).Should().Be(TextureUsage.RenderAttachment);
    }

    [Fact]
    public void PlanBuffers_makes_only_the_set_the_first_frames_count_needs()
    {
        //Arrange
        BufferSets none = default;

        //Assert
        Multisampling.PlanBuffers(none, null, (Width, Height, Format), 1, true).Should().Be(new BufferPlan(false, true, false));
        Multisampling.PlanBuffers(none, null, (Width, Height, Format), 4, true).Should().Be(new BufferPlan(false, false, true));
        Multisampling.PlanBuffers(none, null, (Width, Height, Format), 1, false).Should().Be(default(BufferPlan), "no depth: nothing of its own to make");
    }

    [Fact]
    public void PlanBuffers_keeps_buffers_frame_after_frame_and_across_setting_changes()
    {
        //Arrange
        (int, int, TextureFormat) made = (Width, Height, Format);
        BufferSets single = new BufferSets(true, false);
        BufferSets both = new BufferSets(true, true);

        //Assert
        Multisampling.PlanBuffers(single, made, made, 1, true).Should().Be(default(BufferPlan), "the next frame makes nothing");
        Multisampling.PlanBuffers(single, made, made, 4, true).Should().Be(new BufferPlan(false, false, true));
        Multisampling.PlanBuffers(both, made, made, 4, true).Should().Be(default(BufferPlan));
        Multisampling.PlanBuffers(both, made, made, 1, true).Should().Be(default(BufferPlan));
        Multisampling.PlanBuffers(new BufferSets(false, true), made, made, 1, true).Should().Be(new BufferPlan(false, true, false));
    }

    [Fact]
    public void PlanBuffers_drops_everything_on_a_resize_or_a_new_format_and_remakes_only_the_current_set()
    {
        //Arrange
        (int, int, TextureFormat) made = (Width, Height, Format);
        BufferSets both = new BufferSets(true, true);

        //Assert
        Multisampling.PlanBuffers(both, made, (1024, Height, Format), 4, true).Should().Be(new BufferPlan(true, false, true));
        Multisampling.PlanBuffers(both, made, (Width, Height, TextureFormat.RGBA8Unorm), 1, true).Should().Be(new BufferPlan(true, true, false));
        Multisampling.PlanBuffers(default, made, (10, 10, Format), 4, true).Should().Be(new BufferPlan(false, false, true), "nothing to drop: no drop");
    }

    [Fact]
    public void TargetFormats_differ_by_sample_count_and_say_so()
    {
        //Arrange
        TargetFormats one = new TargetFormats(TextureFormat.BGRA8UnormSrgb, TextureFormat.Depth32Float, 1);
        TargetFormats four = one with { SampleCount = 4 };

        //Assert
        four.Should().NotBe(one);
        one.IsMultisampled.Should().BeFalse();
        four.IsMultisampled.Should().BeTrue();
        one.ToString().Should().Be("BGRA8UnormSrgb + Depth32Float, 1 sample");
        four.ToString().Should().Be("BGRA8UnormSrgb + Depth32Float, 4 samples");
    }

    [Fact]
    public void PipelineMismatch_names_what_differs_between_a_pipeline_and_the_pass_target()
    {
        //Arrange
        TextureFormat color = TextureFormat.BGRA8UnormSrgb;
        TextureFormat depth = TextureFormat.Depth32Float;
        TargetFormats four = new TargetFormats(color, depth, 4);
        TargetFormats one = four with { SampleCount = 1 };

        //Act
        string samples = RenderPass.PipelineMismatch(new[] { color }, depth, 1, "overlay", four, "800x600 BGRA8UnormSrgb x4");

        //Assert
        RenderPass.PipelineMismatch(new[] { color }, depth, 4, null, four, "t").Should().BeNull();
        samples.Should().StartWith("The render pipeline 'overlay' draws with 1 sample per pixel, but the pass's target (800x600 BGRA8UnormSrgb x4) has 4.");
        samples.Should().Contain(".WithSampleCount(pass.Target.SampleCount)");
        RenderPass.PipelineMismatch(new[] { color }, depth, 4, null, one, "t").Should().Contain("draws with 4 samples per pixel");
        RenderPass.PipelineMismatch(new[] { color }, depth, 0, null, one, "t").Should().BeNull("a wrapped pipeline recorded with count 0 counts as 1");
        RenderPass.PipelineMismatch(new[] { TextureFormat.RGBA16Float }, depth, 1, null, one, "t").Should().Contain("draws into");
        RenderPass.PipelineMismatch(Array.Empty<TextureFormat>(), depth, 1, null, one, "t").Should().Contain("draws into no colour target");
        RenderPass.PipelineMismatch(new[] { color }, TextureFormat.Undefined, 1, null, one, "t").Should().Contain("depth format");
    }

    [Fact]
    public void RenderTargetView_from_the_constructor_is_single_sampled_and_WithResolve_makes_it_multisampled()
    {
        //Arrange
        RenderTargetView plain = new RenderTargetView(new TextureView(new IntPtr(1)), TextureFormat.RGBA8Unorm, 64, 32);
        TextureView resolve = new TextureView(new IntPtr(2));

        //Act
        RenderTargetView multisampled = plain.WithResolve(4, resolve);

        //Assert
        plain.SampleCount.Should().Be(1);
        plain.IsMultisampled.Should().BeFalse();
        plain.ResolveView.IsNull.Should().BeTrue();
        plain.IsDeclared.Should().BeFalse();
        multisampled.SampleCount.Should().Be(4);
        multisampled.ResolveView.Should().Be(resolve);
        multisampled.Formats.Should().Be(new TargetFormats(TextureFormat.RGBA8Unorm, TextureFormat.Undefined, 4));
        multisampled.WithoutDepth().ResolveView.Should().Be(resolve);
        multisampled.WithDepth(null).SampleCount.Should().Be(4);
        multisampled.ToString().Should().Be("64x32 RGBA8Unorm x4 (resolved)");
        Action one = () => plain.WithResolve(1, resolve);
        one.Should().Throw<ArgumentException>().Which.Message.Should().Contain("nothing to resolve");
        Action two = () => plain.WithResolve(2, resolve);
        two.Should().Throw<ArgumentOutOfRangeException>();
        Action none = () => plain.WithResolve(4, TextureView.Null);
        none.Should().Throw<ArgumentException>();
    }
}
