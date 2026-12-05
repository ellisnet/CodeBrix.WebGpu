using System.Collections.Generic;
using System.Linq;
using CodeBrix.WebGpu.Graphics.Models;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>The dither (dot) pattern of a level-of-detail fade (ported from the crate's lod_dither.rs), and its WGSL copies.</summary>
public class LodDitherTests
{
    [Fact]
    public void Rank_gives_every_value_of_an_8_by_8_tile_once_and_repeats_every_8_pixels()
    {
        //Arrange
        List<uint> ranks = new List<uint>();
        for (uint y = 0; y < 8; y++)
        {
            for (uint x = 0; x < 8; x++) ranks.Add(LodDither.Rank(x, y));
        }

        //Act
        ranks.Sort();

        //Assert
        new[] { LodDither.Rank(0, 0), LodDither.Rank(1, 0), LodDither.Rank(0, 1), LodDither.Rank(1, 1) }.Should().Equal(0u, 32u, 48u, 16u);
        ranks.Should().Equal(Enumerable.Range(0, 64).Select(i => (uint)i));
        LodDither.Rank(3, 5).Should().Be(LodDither.Rank(3 + (8 * 41), 5 + (8 * 7)));
    }

    [Fact]
    public void the_two_patterns_of_a_fade_are_complementary_for_every_step()
    {
        for (uint step = 0; step <= LodDither.Steps; step++)
        {
            //Arrange
            uint incoming = LodDither.Code(true, step);
            uint outgoing = LodDither.Code(false, step);
            uint keptIn = 0;

            //Act - a 24 x 16 area (three tiles by two, starting off the tile grid)
            for (uint y = 5; y < 21; y++)
            {
                for (uint x = 3; x < 27; x++)
                {
                    bool a = LodDither.Keeps(x, y, incoming);
                    bool b = LodDither.Keeps(x, y, outgoing);
                    a.Should().NotBe(b, "step " + step + ": pixel (" + x + ", " + y + ")");
                    if (a) keptIn++;
                }
            }

            //Assert
            keptIn.Should().Be(step * 6);
            (LodDither.Coverage(incoming) + LodDither.Coverage(outgoing)).Should().Be(1f);
            LodDither.Coverage(incoming).Should().Be(step / 64f);
        }
    }

    [Fact]
    public void Code_needs_no_dither_for_a_whole_coverage_and_clamps_steps()
    {
        //Assert
        LodDither.Code(true, 64).Should().Be(0u);
        LodDither.Code(false, 0).Should().Be(0u);
        LodDither.Code(true, 99).Should().Be(0u);
        LodDither.Coverage(0).Should().Be(1f);
        Enumerable.Range(0, 64).All(x => LodDither.Keeps((uint)x, (uint)x / 3, 0)).Should().BeTrue();
        LodDither.Code(true, 1).Should().Be(0x101u);
        LodDither.Code(false, 63).Should().Be(0x23Fu);
    }

    [Fact]
    public void the_shaders_use_the_same_arithmetic()
    {
        //Arrange - the WGSL copies of the rank and the keep test must stay the same text as each other and the same arithmetic as Rank
        const string Rank = "return ((v & 1u) << 5u) | ((y & 1u) << 4u) | ((v & 2u) << 2u) | ((y & 2u) << 1u) | ((v & 4u) >> 1u) | ((y & 4u) >> 2u);";

        //Act / Assert
        foreach ((string name, string body) in new[] { ("pbr_body", Graphics.Shaders.PbrBodyShader.Body), ("shadow_depth", Graphics.Shaders.ShadowDepthShader.Body) })
        {
            string text = body.Replace("\r\n", "\n");
            text.Should().Contain(Rank, name + ": the rank differs");
            (text.Contains("let x = u32(pixel.x) & 7u;") && text.Contains("let y = u32(pixel.y) & 7u;")).Should().BeTrue(name + ": the pixel differs");
            text.Should().Contain("if ((code & 0x100u) != 0u) {\n        return rank < step;", name + ": the incoming test differs");
            text.Should().Contain("if ((code & 0x200u) != 0u) {\n        return rank >= step;", name + ": the outgoing test differs");
        }
    }
}
