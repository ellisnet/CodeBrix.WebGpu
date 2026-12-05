using System;
using System.Linq;
using System.Numerics;
using CodeBrix.WebGpu.Graphics.Lighting;
using CodeBrix.WebGpu.Graphics.Models;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The model renderer's shadow maps on the host (ported from the WebPlatform graphics crate's model_shadows.rs tests):
/// the maps and depth pipelines stay single-sampled, and the sun's map handed on to other receivers is the single map or
/// the last cascade, with every cascade's numbers.
/// </summary>
public class ModelShadowsTests
{
    [Fact]
    public void shadow_maps_and_depth_pipelines_stay_single_sampled()
    {
        //Arrange - what the target decides (its encoding) never reaches the depth pipeline's key
        PbrFeatures[] targets = { PbrFeatures.None, PbrFeatures.EncodeSrgb, PbrFeatures.EncodeSrgb | PbrFeatures.Faded };

        //Act
        int keys = targets.Select(ShadowDepthShader.FeaturesOf).Distinct().Count();

        //Assert
        ModelShadows.ShadowSampleCount.Should().Be(1);
        ModelShadows.ShadowFormat.Should().Be(TextureFormat.Depth32Float);
        keys.Should().Be(1);
    }

    [Fact]
    public void the_map_handed_on_is_the_single_one_or_the_last_cascade()
    {
        //Arrange
        Camera camera = new Camera { Position = new Vector3(10f, 3f, 20f), Target = new Vector3(30f, 0f, -10f), FarPlane = 4000f };
        SceneLighting lighting = new SceneLighting { SunShadows = SunShadowSettings.Covering(new Vector3(-1000f, -10f, -1000f), new Vector3(1000f, 100f, 1000f)) };
        (PbrFrameUniforms Frame, SunCascades Cascades) FrameFor()
        {
            SunCascades cascades = Shadows.SunCascadesFor(lighting.SunShadows, lighting.LightDirection, camera, 1.5f);
            PbrFrameUniforms frame = PbrData.CreateFrame(camera, lighting, 1.5f);
            PbrData.SetShadows(ref frame, lighting, cascades.Views[0], ReadOnlySpan<ShadowView>.Empty);
            PbrData.SetSunCascades(ref frame, cascades);
            return (frame, cascades);
        }

        //Act
        (PbrFrameUniforms singleFrame, SunCascades singleCascades) = FrameFor();
        bool casts = PbrData.SunShadowNumbers(singleFrame, out SunShadowNumbers single);

        //Assert - the single map: layer 0, its matrix, bias and offset, no cascades
        casts.Should().BeTrue();
        (single.Layer, single.Matrix == singleCascades.Views[0].ViewProjection).Should().Be((0, true));
        (single.DepthBias, single.NormalOffset).Should().Be((singleFrame.SunShadow.W, singleFrame.Local.Z));
        single.Cascades.Should().BeNull();
        PbrData.SunShadowNumbers(PbrData.CreateFrame(camera, new SceneLighting(), 1.5f), out _).Should().BeFalse("a frame without the sun's shadow");

        foreach (int count in new[] { 2, 3, 4 })
        {
            //Act
            lighting.SunShadows.WithCascades(count, 600f);
            (PbrFrameUniforms frame, SunCascades cascades) = FrameFor();
            PbrData.SunShadowNumbers(frame, out SunShadowNumbers numbers).Should().BeTrue();
            int last = count - 1;
            float[] biases = { frame.SunBiases.X, frame.SunBiases.Y, frame.SunBiases.Z, frame.SunBiases.W };
            float[] offsets = { frame.SunOffsets.X, frame.SunOffsets.Y, frame.SunOffsets.Z, frame.SunOffsets.W };

            //Assert - the last cascade's layer and numbers (it covers the whole view from the camera to the reach)
            numbers.Layer.Should().Be(last);
            (numbers.Matrix == cascades.Views[last].ViewProjection).Should().BeTrue();
            (numbers.DepthBias, numbers.NormalOffset).Should().Be((biases[last], offsets[last]));
            numbers.NormalOffset.Should().BeGreaterThan(frame.Local.Z, "coarser than the first cascade");
            (MathF.Abs(numbers.Texel - (1f / 2048f)) < 1e-9f && numbers.Softness == 3).Should().BeTrue();
            SunShadowCascades all = numbers.Cascades;
            all.Should().NotBeNull();
            all.Count.Should().Be(count);
            (all.ViewAxis, all.Blend).Should().Be((new Vector3(frame.SunView.X, frame.SunView.Y, frame.SunView.Z), frame.SunView.W));
            all.Splits.Should().Equal(frame.SunSplits.X, frame.SunSplits.Y, frame.SunSplits.Z, frame.SunSplits.W);
            all.DepthBiases.Should().Equal(biases);
            all.NormalOffsets.Should().Equal(offsets);
            for (int index = 0; index < count; index++) (all.Matrices[index] == cascades.Views[index].ViewProjection).Should().BeTrue(count + " " + index);
            all.Matrices.Skip(count).All(matrix => matrix == default).Should().BeTrue();
            foreach (Vector3 point in new[] { camera.Position + (camera.Forward * 2f), camera.Position + (camera.Forward * 590f) })
            {
                cascades.Views[last].Volume.ContainsPoint(point).Should().BeTrue("the last cascade holds the camera's surroundings too");
            }
        }
    }
}
