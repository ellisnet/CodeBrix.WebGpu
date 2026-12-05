using CodeBrix.WebGpu.Graphics.Models;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The bookkeeping behind <see cref="ModelRenderer.SetMaterialTextureOverride" /> (host tests ported from the WebPlatform
/// graphics crate's material_textures.rs): no group without an override, one group per texture combination, the least
/// recently used dropped first.
/// </summary>
public class MaterialTextureOverridesTests
{
    /// <summary>The group for the slots as they are now: a kept one, or a new one counted in <paramref name="made" />.</summary>
    private static string Group(MaterialTextureOverrides<string, string> overrides, ref int made)
    {
        if (overrides.IsEmpty) return null;
        if (overrides.TryFind(out string group)) return group;
        made++;
        group = string.Join(",", overrides.Slots.ToArray());
        overrides.Keep(group, out string _);
        return group;
    }

    [Fact]
    public void without_an_override_the_material_uses_its_own_group()
    {
        //Arrange
        MaterialTextureOverrides<string, string> overrides = new MaterialTextureOverrides<string, string>();
        int made = 0;

        //Act
        string none = Group(overrides, ref made);
        overrides.Set(0, "frame7");
        overrides.Set(0, null);
        string restored = Group(overrides, ref made);

        //Assert
        none.Should().BeNull();
        restored.Should().BeNull();
        (made, overrides.KeptCount).Should().Be((0, 0));
    }

    [Fact]
    public void a_group_is_made_once_per_combination_and_kept()
    {
        //Arrange - a flipbook of three frames in the base colour slot, played twice
        MaterialTextureOverrides<string, string> overrides = new MaterialTextureOverrides<string, string>();
        int made = 0;

        //Act / Assert
        for (int round = 0; round < 2; round++)
        {
            foreach (string frame in new[] { "f10", "f11", "f12" })
            {
                overrides.Set(0, frame);
                Group(overrides, ref made).Should().Be(frame + ",,,,");
            }
        }

        made.Should().Be(3);

        // A second slot makes new combinations; the emissive slot alone is one of its own.
        overrides.Set(4, "glow");
        overrides.Slot(4).Should().Be("glow");
        Group(overrides, ref made);
        made.Should().Be(4);
        overrides.Set(0, null);
        Group(overrides, ref made);
        (made, overrides.KeptCount).Should().Be((5, 5));

        // Restoring every slot goes back to the material's own group; the kept ones stay.
        overrides.Set(4, null);
        Group(overrides, ref made).Should().BeNull();
        (made, overrides.KeptCount).Should().Be((5, 5));
    }

    [Fact]
    public void the_least_recently_used_group_goes_first()
    {
        //Arrange
        MaterialTextureOverrides<string, string> overrides = new MaterialTextureOverrides<string, string>();
        int made = 0;
        for (int frame = 0; frame < PbrData.KeptOverrideGroups; frame++)
        {
            overrides.Set(0, "f" + frame);
            Group(overrides, ref made);
        }

        //Act - frame 0 used again, then one more frame: frame 1 (the oldest unused) goes, frame 0 stays
        overrides.Set(0, "f0");
        Group(overrides, ref made);
        overrides.Set(0, "f1000");
        Group(overrides, ref made);
        (int, int) afterNew = (overrides.KeptCount, made);
        overrides.Set(0, "f0");
        Group(overrides, ref made);
        int afterFrame0 = made;
        overrides.Set(0, "f1");
        Group(overrides, ref made);

        //Assert
        afterNew.Should().Be((PbrData.KeptOverrideGroups, PbrData.KeptOverrideGroups + 1));
        afterFrame0.Should().Be(PbrData.KeptOverrideGroups + 1, "frame 0 was kept");
        made.Should().Be(PbrData.KeptOverrideGroups + 2, "frame 1 was made again");
    }

    [Fact]
    public void Keep_reports_the_dropped_group()
    {
        //Arrange
        MaterialTextureOverrides<string, string> overrides = new MaterialTextureOverrides<string, string>();
        for (int frame = 0; frame < PbrData.KeptOverrideGroups; frame++)
        {
            overrides.Set(0, "f" + frame);
            overrides.Keep("g" + frame, out string _).Should().BeFalse();
        }

        //Act
        overrides.Set(0, "late");
        bool dropped = overrides.Keep("g-late", out string which);

        //Assert
        dropped.Should().BeTrue();
        which.Should().Be("g0");
    }
}
