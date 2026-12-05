using System;
using System.IO;
using System.Numerics;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>An instance's look defaults, node visibility bookkeeping and named node matrices.</summary>
public class ModelInstanceTests : IClassFixture<GraphicsGpuFixture>
{
    private readonly GraphicsGpuFixture gpu;

    public ModelInstanceTests(GraphicsGpuFixture fixture)
    {
        gpu = fixture;
    }

    private Model LoadArcher() => gpu.Context.LoadModel(Path.Combine(AppContext.BaseDirectory, "Assets", "kenney-mini-forest", "character-archer.glb"));

    [Fact]
    public void the_look_defaults_change_nothing()
    {
        //Arrange
        gpu.RequireDevice();
        using Model archer = LoadArcher();

        //Act
        ModelInstance instance = archer.CreateInstance();

        //Assert
        instance.Tint.Should().Be(Vector3.One);
        instance.Alpha.Should().Be(1f);
        instance.EmissiveStrength.Should().Be(1f);
        (instance.NeverCull, instance.CastsShadows, instance.ReceivesShadows, instance.HasHiddenNodes).Should().Be((false, true, true, false));
    }

    [Fact]
    public void SetNodeVisible_records_hidden_nodes_and_the_mask_includes_descendants()
    {
        //Arrange
        gpu.RequireDevice();
        using Model archer = LoadArcher();
        ModelInstance instance = archer.CreateInstance();
        int arm = archer.FindNode("arm-left");
        int child = -1;
        for (int node = 0; node < archer.Nodes.Count; node++)
        {
            if (archer.Nodes[node].Parent == arm) child = node;
        }

        bool[] mask = new bool[archer.Nodes.Count];

        //Act
        bool none = instance.WriteHiddenMask(mask);
        instance.SetNodeVisible(arm, false);
        instance.SetNodeVisible(-1, false);
        instance.SetNodeVisible(archer.Nodes.Count, false);
        bool some = instance.WriteHiddenMask(mask);

        //Assert
        none.Should().BeFalse();
        some.Should().BeTrue();
        instance.IsNodeVisible(arm).Should().BeFalse();
        mask[arm].Should().BeTrue();
        if (child >= 0)
        {
            instance.IsNodeVisible(child).Should().BeTrue("only the node itself was hidden");
            mask[child].Should().BeTrue("a descendant of a hidden node is not drawn");
        }

        instance.SetNodeVisible(arm, true);
        instance.HasHiddenNodes.Should().BeFalse();
        instance.SetNodeVisibleNamed("arm-left", false).Should().BeTrue();
        instance.ShowAllNodes();
        instance.IsNodeVisible(arm).Should().BeTrue();
        instance.HasHiddenNodes.Should().BeFalse();
    }

    [Fact]
    public void GetNodeWorldMatrixNamed_is_the_named_node_s_current_world_matrix()
    {
        //Arrange
        gpu.RequireDevice();
        using Model archer = LoadArcher();
        ModelInstance instance = archer.CreateInstance(Matrix4x4.CreateTranslation(3, 0, 0));
        int arm = archer.FindNode("arm-left");
        NodeTransform local = instance.GetLocalTransform(arm);
        local.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.8f);
        instance.SetLocalTransform(arm, local);

        //Act
        Matrix4x4? named = instance.GetNodeWorldMatrixNamed("arm-left");
        Matrix4x4? missing = instance.GetNodeWorldMatrixNamed("no such node");

        //Assert
        named.Should().Be(instance.GetNodeWorldMatrix(arm));
        missing.Should().BeNull();
    }
}
