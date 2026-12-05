using CodeBrix.WebGpu.Graphics.Text;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>The glyph atlas's shelf packer (ported from the Rust core crate's text tests).</summary>
public class ShelfPackerTests
{
    [Fact]
    public void Place_fills_shelves_from_the_left_and_opens_a_new_one_below()
    {
        //Arrange
        ShelfPacker packer = new ShelfPacker(100, 100);

        //Act
        (int, int)? a = packer.Place(40, 20);
        (int, int)? b = packer.Place(40, 18);
        (int, int)? c = packer.Place(40, 20);
        (int, int)? d = packer.Place(10, 5);

        //Assert
        a.Should().Be((0, 0));
        b.Should().Be((40, 0), "a glyph a little lower shares the shelf");
        c.Should().Be((0, 20), "the first shelf is full: a new one below");
        d.Should().Be((0, 40), "a much smaller glyph opens a shelf of its own");
        packer.Place(101, 1).Should().BeNull();
        packer.Place(1, 101).Should().BeNull();
    }

    [Fact]
    public void Grow_keeps_what_was_placed_where_it_is()
    {
        //Arrange
        ShelfPacker packer = new ShelfPacker(32, 32);
        packer.Place(32, 30).Should().Be((0, 0));
        packer.Place(10, 10).Should().BeNull();

        //Act
        packer.Grow(32, 64);

        //Assert
        (packer.Width, packer.Height).Should().Be((32, 64));
        packer.Place(10, 10).Should().Be((0, 30));
        packer.Clear();
        packer.Place(5, 5).Should().Be((0, 0));
    }
}
