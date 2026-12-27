using System;
using System.Collections.Generic;
using System.Linq;
using SilverAssertions;
using Xunit;

namespace CodeBrix.WebGpu.Native.Tests;

/// <summary>
/// WGSL's subgroups as the standard defines them (wgpu-native-tools/patches/0033 to 0039): every function and built-in
/// value runs on the GPU in one-, two- and three-dimensional workgroups, and what comes back is compared with values
/// computed here. Which invocations share a subgroup is the driver's choice, so the shader reports it. The tests skip,
/// with the reason, on a machine without an adapter that has <see cref="FeatureName.Subgroups" />.
/// </summary>
public unsafe class SubgroupTests : IClassFixture<SubgroupFixture>
{
    private const uint Workgroups = 3;
    private const uint Stride = 32;
    private const int Results = 5;

    // Every invocation writes its subgroup id, its id in the subgroup, the subgroup size, the number of subgroups and its
    // value u; put() writes result number k.
    private const string Shader =
        "@group(0) @binding(0) var<storage, read_write> out: array<u32>;\n"
        + "var<private> at: u32;\n"
        + "fn put(k: u32, value: u32) { out[at + 5u + k] = value; }\n"
        + "@compute @workgroup_size(SIZE)\n"
        + "fn main(@builtin(local_invocation_index) index: u32, @builtin(workgroup_id) workgroup: vec3u,\n"
        + "    @builtin(subgroup_id) id: u32, @builtin(subgroup_invocation_id) me: u32,\n"
        + "    @builtin(subgroup_size) size: u32, @builtin(num_subgroups) count: u32) {\n"
        + "    at = (workgroup.x * TOTAL + index) * 32u;\n"
        + "    let u = (index * 37u + workgroup.x * 11u) % 101u + 1u;\n"
        + "    out[at] = id; out[at + 1u] = me; out[at + 2u] = size; out[at + 3u] = count; out[at + 4u] = u;\n"
        + "    BODY\n"
        + "}\n";

    // The members of Input are the built-in values in another order; the last one is not a subgroup value.
    private const string StructShader =
        "enable subgroups;\n"
        + "struct Input { @builtin(num_subgroups) count: u32, @builtin(subgroup_invocation_id) me: u32, @builtin(workgroup_id) workgroup: vec3u,\n"
        + "    @builtin(subgroup_id) id: u32, @builtin(subgroup_size) size: u32, @builtin(local_invocation_index) index: u32 }\n"
        + "@group(0) @binding(0) var<storage, read_write> out: array<u32>;\n"
        + "@compute @workgroup_size(SIZE)\n"
        + "fn main(in: Input) {\n"
        + "    let at = (in.workgroup.x * TOTAL + in.index) * 32u;\n"
        + "    out[at] = in.id; out[at + 1u] = in.me; out[at + 2u] = in.size; out[at + 3u] = in.count; out[at + 4u] = 1u;\n"
        + "}\n";

    // A triangle over the whole target; each channel is 1 where a statement about the pixel is true.
    private const string FragmentShader =
        "enable subgroups;\ndiagnostic(off, subgroup_uniformity);\n"
        + "@vertex fn vs(@builtin(vertex_index) index: u32) -> @builtin(position) vec4f {\n"
        + "    return vec4f(f32((index << 1u) & 2u) * 2.0 - 1.0, f32(index & 2u) * 2.0 - 1.0, 0.0, 1.0);\n"
        + "}\n"
        + "@fragment fn fs(@builtin(position) position: vec4f, @builtin(subgroup_invocation_id) me: u32, @builtin(subgroup_size) size: u32) -> @location(0) vec4f {\n"
        + "    let pixel = vec2u(position.xy);\n"
        + "    let numbers = me < size && countOneBits(size) == 1u;\n"
        + "    let quad = all(quadSwapX(pixel) == vec2u(pixel.x ^ 1u, pixel.y)) && all(quadSwapY(pixel) == vec2u(pixel.x, pixel.y ^ 1u))\n"
        + "        && all(quadSwapDiagonal(pixel) == (pixel ^ vec2u(1u))) && all(quadBroadcast(pixel, 0) == (pixel & vec2u(~1u)));\n"
        + "    let active_count = subgroupAdd(1u);\n"
        + "    let sums = active_count >= 1u && active_count <= size && subgroupMax(me) < size;\n"
        + "    let first = subgroupElect() == (subgroupMin(me) == me) && subgroupBroadcastFirst(me) == subgroupMin(me);\n"
        + "    return select(vec4f(0.0), vec4f(1.0), vec4<bool>(numbers, quad, sums, first));\n"
        + "}\n";

    private readonly SubgroupFixture fixture;

    public SubgroupTests(SubgroupFixture fixture)
    {
        this.fixture = fixture;
    }

    /// <summary>Every device of this platform with every shape of workgroup.</summary>
    public static IEnumerable<TheoryDataRow<string, uint, uint, uint>> DevicesAndShapes()
        => from device in SubgroupFixture.Names
           from shape in new (uint X, uint Y, uint Z)[] { (64, 1, 1), (8, 8, 1), (4, 4, 4), (16, 16, 1), (5, 3, 2), (1, 64, 1), (1, 1, 7) }
           select new TheoryDataRow<string, uint, uint, uint>(device, shape.X, shape.Y, shape.Z);

    /// <summary>Every device of this platform.</summary>
    public static IEnumerable<TheoryDataRow<string>> Devices() => SubgroupFixture.Names.Select(name => new TheoryDataRow<string>(name));

    [Theory]
    [MemberData(nameof(DevicesAndShapes))]
    public void the_built_in_values_number_the_subgroups_and_their_invocations(string device, uint x, uint y, uint z)
    {
        //Arrange
        GpuSession gpu = fixture.Require(device);

        //Assert
        CheckNumbers(gpu, Run(gpu, Source("enable subgroups;\nrequires subgroup_id;\n", string.Empty), x, y, z));
    }

    [Theory]
    [MemberData(nameof(Devices))]
    public void the_built_in_values_can_be_members_of_a_struct(string device)
    {
        //Arrange
        GpuSession gpu = fixture.Require(device);

        //Assert
        CheckNumbers(gpu, Run(gpu, StructShader, 8, 4, 2));
    }

    [Theory]
    [MemberData(nameof(DevicesAndShapes))]
    public void reductions_and_scans_match_the_processor(string device, uint x, uint y, uint z)
    {
        //Arrange
        GpuSession gpu = fixture.Require(device);
        const string body =
            "let i = 50 - i32(u); let f = f32(u) * 0.5; let two = 1u + u % 2u;\n"
            + "put(0u, subgroupAdd(u)); put(1u, subgroupExclusiveAdd(u)); put(2u, subgroupInclusiveAdd(u));\n"
            + "put(3u, subgroupMul(u)); put(4u, subgroupExclusiveMul(u)); put(5u, subgroupInclusiveMul(u));\n"
            + "put(6u, subgroupMin(u)); put(7u, subgroupMax(u)); put(8u, subgroupAnd(u)); put(9u, subgroupOr(u)); put(10u, subgroupXor(u));\n"
            + "put(11u, bitcast<u32>(subgroupAdd(i))); put(12u, bitcast<u32>(subgroupMul(i))); put(13u, bitcast<u32>(subgroupMin(i)));\n"
            + "put(14u, bitcast<u32>(subgroupMax(i))); put(15u, bitcast<u32>(subgroupAnd(i))); put(16u, bitcast<u32>(subgroupOr(i)));\n"
            + "put(17u, bitcast<u32>(subgroupXor(i))); put(18u, bitcast<u32>(subgroupExclusiveAdd(i))); put(19u, bitcast<u32>(subgroupInclusiveMul(i)));\n"
            + "put(20u, bitcast<u32>(subgroupAdd(f))); put(21u, bitcast<u32>(subgroupMul(f32(two)))); put(22u, bitcast<u32>(subgroupMin(f)));\n"
            + "put(23u, bitcast<u32>(subgroupMax(f))); put(24u, bitcast<u32>(subgroupExclusiveAdd(f))); put(25u, bitcast<u32>(subgroupInclusiveAdd(f)));\n"
            + "put(26u, bitcast<u32>(subgroupExclusiveMul(f32(two))));";

        //Act
        List<Invocation[]> subgroups = Subgroups(Run(gpu, Source("enable subgroups;\n", body), x, y, z));

        //Assert
        List<string> problems = new List<string>();
        foreach (Invocation[] group in subgroups)
        {
            for (int n = 0; n < group.Length; n++)
            {
                uint[] all = group.Select(g => g.Value).ToArray();
                uint[] before = all.Take(n).ToArray();
                uint[] with = all.Take(n + 1).ToArray();
                int[] signed = Signed(all);
                uint[] expected =
                {
                    Sum(all), Sum(before), Sum(with), Product(all), Product(before), Product(with),
                    all.Min(), all.Max(), all.Aggregate((a, b) => a & b), all.Aggregate((a, b) => a | b), all.Aggregate((a, b) => a ^ b),
                    Sum(Unsigned(signed)), Product(Unsigned(signed)), (uint)signed.Min(), (uint)signed.Max(),
                    (uint)signed.Aggregate((a, b) => a & b), (uint)signed.Aggregate((a, b) => a | b), (uint)signed.Aggregate((a, b) => a ^ b),
                    Sum(Unsigned(Signed(before))), Product(Unsigned(Signed(with))),
                    Bits(all.Sum(v => v * 0.5f)), Bits(PowerOfTwos(all)), Bits(all.Min() * 0.5f), Bits(all.Max() * 0.5f),
                    Bits(before.Sum(v => v * 0.5f)), Bits(with.Sum(v => v * 0.5f)), Bits(PowerOfTwos(before)),
                };

                // The sum of no numbers is a zero, and Metal's has a minus sign (-0.0 == 0.0).
                if (OperatingSystem.IsMacOS() && n == 0 && group[n].Results[24] == Bits(-0f)) expected[24] = Bits(-0f);
                Compare(problems, group[n], expected);
            }
        }

        problems.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(DevicesAndShapes))]
    public void votes_ballots_elections_and_broadcasts_match_the_processor(string device, uint x, uint y, uint z)
    {
        //Arrange
        GpuSession gpu = fixture.Require(device);
        const string body =
            "let odd = u % 2u == 1u;\n"
            + "put(0u, select(0u, 1u, subgroupAll(odd))); put(1u, select(0u, 1u, subgroupAny(odd)));\n"
            + "put(2u, select(0u, 1u, subgroupAll(u > 0u))); put(3u, select(0u, 1u, subgroupAny(u > 1000u)));\n"
            + "let ballot = subgroupBallot(odd); put(4u, ballot.x); put(5u, ballot.y); put(6u, ballot.z); put(7u, ballot.w);\n"
            + "let everyone = subgroupBallot(true); put(8u, everyone.x); put(9u, everyone.y); put(10u, everyone.z); put(11u, everyone.w);\n"
            + "put(12u, select(0u, 1u, subgroupElect())); put(13u, subgroupBroadcastFirst(u));\n"
            + "put(14u, subgroupBroadcast(u, 0)); put(15u, subgroupBroadcast(u, 0u)); put(16u, bitcast<u32>(subgroupBroadcast(f32(u), 0i)));\n"
            + "let pair = subgroupBroadcast(vec2u(u, u + 1u), 0); put(17u, pair.y);";

        //Act
        List<Invocation[]> subgroups = Subgroups(Run(gpu, Source("enable subgroups;\n", body), x, y, z));

        //Assert
        List<string> problems = new List<string>();
        foreach (Invocation[] group in subgroups)
        {
            bool[] odd = group.Select(g => g.Value % 2 == 1).ToArray();
            uint first = group[0].Value;
            for (int n = 0; n < group.Length; n++)
            {
                uint[] expected = new[] { odd.All(o => o) ? 1u : 0u, odd.Any(o => o) ? 1u : 0u, 1u, 0u }
                    .Concat(Ballot(group.Where(g => g.Value % 2 == 1)))
                    .Concat(Ballot(group))
                    .Concat(new[] { n == 0 ? 1u : 0u, first, first, first, Bits(first), first + 1 })
                    .ToArray();
                Compare(problems, group[n], expected);
            }
        }

        problems.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(DevicesAndShapes))]
    public void shuffles_bring_the_value_of_the_right_invocation(string device, uint x, uint y, uint z)
    {
        //Arrange
        GpuSession gpu = fixture.Require(device);
        const string body =
            "let last = subgroupMax(me); let mirror = i32(last) - i32(me);\n"
            + "put(0u, subgroupShuffle(u, mirror)); put(1u, subgroupShuffle(u, last - me)); put(2u, subgroupShuffle(u, 0));\n"
            + "put(3u, subgroupShuffleUp(u, 1)); put(4u, subgroupShuffleDown(u, 1u)); put(5u, subgroupShuffleXor(u, 1));\n"
            + "put(6u, subgroupShuffleUp(u, 3u)); put(7u, subgroupShuffleDown(u, 3)); put(8u, subgroupShuffleXor(u, 3u));\n"
            + "put(9u, subgroupShuffle(vec3u(0u, 1u, u), mirror).z); put(10u, bitcast<u32>(subgroupShuffleXor(f32(u), 1)));\n"
            + "put(11u, quadSwapX(u)); put(12u, quadSwapY(u)); put(13u, quadSwapDiagonal(u));\n"
            + "put(14u, quadBroadcast(u, 0)); put(15u, quadBroadcast(u, 1u)); put(16u, quadBroadcast(u, 2i)); put(17u, quadBroadcast(u, 3));";

        //Act
        List<Invocation[]> subgroups = Subgroups(Run(gpu, Source("enable subgroups;\n", body), x, y, z));

        //Assert
        List<string> problems = new List<string>();
        foreach (Invocation[] group in subgroups)
        {
            // The value of an invocation, or null (an indeterminate result) when the subgroup has no such invocation.
            uint? Of(long invocation) => invocation >= 0 && invocation < group.Length ? group[invocation].Value : null;
            for (int n = 0; n < group.Length; n++)
            {
                int quad = n & ~3;
                bool whole = quad + 4 <= group.Length;
                uint? xor = Of(n ^ 1);
                uint?[] expected =
                {
                    Of(group.Length - 1 - n), Of(group.Length - 1 - n), Of(0),
                    Of(n - 1), Of(n + 1), xor, Of(n - 3), Of(n + 3), Of(n ^ 3),
                    Of(group.Length - 1 - n), xor.HasValue ? Bits(xor.Value) : null,
                    whole ? Of(n ^ 1) : null, whole ? Of(n ^ 2) : null, whole ? Of(n ^ 3) : null,
                    whole ? Of(quad) : null, whole ? Of(quad + 1) : null, whole ? Of(quad + 2) : null, whole ? Of(quad + 3) : null,
                };
                Compare(problems, group[n], expected);
            }
        }

        problems.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Devices))]
    public void vectors_are_reduced_component_by_component(string device)
    {
        //Arrange
        GpuSession gpu = fixture.Require(device);
        const string body =
            "let v = vec4u(u, u * 2u, u + 7u, 1u); let i = vec3i(-i32(u), i32(u), 5); let f = vec2f(f32(u), f32(u) * 0.25);\n"
            + "let a = subgroupAdd(v); put(0u, a.x); put(1u, a.y); put(2u, a.z); put(3u, a.w);\n"
            + "let b = bitcast<vec3u>(subgroupMin(i)); put(4u, b.x); put(5u, b.y); put(6u, b.z);\n"
            + "let c = bitcast<vec2u>(subgroupMax(f)); put(7u, c.x); put(8u, c.y);\n"
            + "let d = bitcast<vec3u>(subgroupAnd(i)); put(9u, d.x); put(10u, d.y); put(11u, d.z);\n"
            + "let e = subgroupExclusiveAdd(v); put(12u, e.x); put(13u, e.w);\n"
            + "let g = subgroupBroadcastFirst(v); put(14u, g.y); put(15u, g.z);";

        //Act
        List<Invocation[]> subgroups = Subgroups(Run(gpu, Source("enable subgroups;\n", body), 8, 4, 2));

        //Assert
        List<string> problems = new List<string>();
        foreach (Invocation[] group in subgroups)
        {
            uint[] all = group.Select(g => g.Value).ToArray();
            for (int n = 0; n < group.Length; n++)
            {
                uint[] expected =
                {
                    Sum(all), Sum(all) * 2, Sum(all) + (7 * (uint)all.Length), (uint)all.Length,
                    (uint)-(int)all.Max(), all.Min(), 5, Bits(all.Max()), Bits(all.Max() * 0.25f),
                    all.Select(v => (uint)-(int)v).Aggregate((a, b) => a & b), all.Aggregate((a, b) => a & b), 5,
                    Sum(all.Take(n)), (uint)n, all[0] * 2, all[0] + 7,
                };
                Compare(problems, group[n], expected);
            }
        }

        problems.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Devices))]
    public void half_floats_are_reduced_and_shuffled_too(string device)
    {
        //Arrange
        GpuSession gpu = fixture.Require(device);
        Assert.SkipWhen(WebGpu.DeviceHasFeature(gpu.Device, FeatureName.ShaderF16) == 0, "The adapter does not offer ShaderF16.");
        const string body =
            "let h = f16(u % 8u); let two = f16(1u + u % 2u * (1u - min(me / 8u, 1u)));\n"
            + "put(0u, u32(subgroupAdd(h))); put(1u, u32(subgroupMin(h))); put(2u, u32(subgroupMax(h)));\n"
            + "put(3u, u32(subgroupExclusiveAdd(h))); put(4u, u32(subgroupInclusiveAdd(h))); put(5u, u32(subgroupMul(two)));\n"
            + "put(6u, u32(subgroupBroadcastFirst(h))); put(7u, u32(subgroupBroadcast(h, 0))); put(8u, u32(subgroupShuffle(h, subgroupMax(me) - me)));\n"
            + "let v = subgroupAdd(vec3h(h, 1.0h, 0.0h)); put(9u, u32(v.x)); put(10u, u32(v.y)); put(11u, u32(v.z));";

        //Act
        List<Invocation[]> subgroups = Subgroups(Run(gpu, Source("enable f16;\nenable subgroups;\n", body), 8, 4, 2));

        //Assert
        List<string> problems = new List<string>();
        foreach (Invocation[] group in subgroups)
        {
            uint[] all = group.Select(g => g.Value % 8).ToArray();
            uint product = Product(group.Where(g => g.Me < 8).Select(g => 1 + (g.Value % 2)));
            for (int n = 0; n < group.Length; n++)
            {
                uint[] expected =
                {
                    Sum(all), all.Min(), all.Max(), Sum(all.Take(n)), Sum(all.Take(n + 1)), product,
                    all[0], all[0], all[group.Length - 1 - n], Sum(all), (uint)all.Length, 0,
                };
                Compare(problems, group[n], expected);
            }
        }

        problems.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Devices))]
    public void only_the_invocations_on_the_same_path_take_part(string device)
    {
        //Arrange
        GpuSession gpu = fixture.Require(device);
        const string body =
            "@diagnostic(off, subgroup_uniformity) if me % 3u == 1u {\n"
            + "    put(0u, select(0u, 1u, subgroupElect())); put(1u, subgroupAdd(1u)); put(2u, subgroupBroadcastFirst(u)); put(3u, subgroupExclusiveAdd(u));\n"
            + "    let ballot = subgroupBallot(true); put(4u, ballot.x); put(5u, ballot.y); put(6u, ballot.z); put(7u, ballot.w);\n"
            + "}";

        //Act
        List<Invocation[]> subgroups = Subgroups(Run(gpu, Source("enable subgroups;\n", body), 8, 8, 1));

        //Assert
        List<string> problems = new List<string>();
        foreach (Invocation[] group in subgroups)
        {
            Invocation[] active = group.Where(g => g.Me % 3 == 1).ToArray();
            for (int n = 0; n < active.Length; n++)
            {
                uint[] expected = new[] { n == 0 ? 1u : 0u, (uint)active.Length, active[0].Value, Sum(active.Take(n).Select(g => g.Value)) }
                    .Concat(Ballot(active))
                    .ToArray();
                Compare(problems, active[n], expected);
            }
        }

        subgroups.Should().Contain(group => group.Length > 4);
        problems.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Devices))]
    public void fragment_shaders_have_the_operations_and_two_of_the_values(string device)
    {
        //Arrange
        GpuSession gpu = fixture.Require(device);
        const uint size = 64;
        const uint bytesPerRow = size * 4;

        //Act
        byte[] pixels = ColorTargets.Draw(gpu, FragmentShader, TextureFormat.RGBA8Unorm, size, size, bytesPerRow);

        //Assert
        pixels.Should().OnlyContain(value => value == 255);
        gpu.UncapturedErrors.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Devices))]
    public void the_directive_is_not_needed(string device)
    {
        //Arrange
        GpuSession gpu = fixture.Require(device);

        //Act
        List<Invocation[]> subgroups = Subgroups(Run(gpu, Source(string.Empty, "put(0u, subgroupAdd(u));"), 64, 1, 1));

        //Assert
        subgroups.Should().OnlyContain(group => group.All(g => g.Results[0] == Sum(group.Select(h => h.Value))));
    }

    [Theory]
    [InlineData("subgroupBroadcast(u, 128)", "must be less than 128")]
    [InlineData("subgroupBroadcast(u, u)", "const-expression")]
    [InlineData("subgroupShuffle(u, 200u)", "must be less than 128")]
    [InlineData("subgroupShuffleUp(u, 1i)", "u32")]
    [InlineData("quadBroadcast(u, 4)", "must be less than 4")]
    public void an_index_the_standard_does_not_allow_is_a_validation_error(string call, string expected)
    {
        //Arrange
        GpuSession gpu = fixture.Require(SubgroupFixture.Platform);

        //Act
        (ErrorType type, string message) = Compile(gpu, Source("enable subgroups;\n", "put(0u, " + call + ");").Replace("SIZE", "64").Replace("TOTAL", "64u"));

        //Assert
        type.Should().Be(ErrorType.Validation);
        message.Should().Contain(expected);
    }

    [Fact]
    public void the_standard_feature_and_the_engines_own_are_the_same()
    {
        //Arrange
        GpuSession standard = fixture.Require(SubgroupFixture.Platform);
        using GpuSession native = GpuSession.CreateWithFeatures((FeatureName)NativeFeature.Subgroup);
        using GpuSession without = GpuSession.CreateForThisPlatform();
        string shader = "enable subgroups;\n" + WgslSources.DoubleEveryElement;

        //Act
        (ErrorType refused, string message) = Compile(without, shader);

        //Assert
        native.SkipReason.Should().BeNull();
        foreach (GpuSession session in new[] { standard, native })
        {
            WebGpu.DeviceHasFeature(session.Device, FeatureName.Subgroups).Should().Be(1u);
            WebGpu.DeviceHasFeature(session.Device, (FeatureName)NativeFeature.Subgroup).Should().Be(1u);
            Compile(session, shader).Type.Should().Be(ErrorType.NoError);
        }

        WebGpu.DeviceHasFeature(without.Device, FeatureName.Subgroups).Should().Be(0u);
        refused.Should().Be(ErrorType.Validation);
        message.Should().Contain("subgroups");
    }

    [Fact]
    public void adoption_asks_vulkan_for_subgroup_operations_on_half_floats()
    {
        //Arrange
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The Vulkan extras are exercised on Linux.");
        GpuSession gpu = fixture.Require(SubgroupFixture.Platform);
        Assert.SkipWhen(WebGpu.DeviceHasFeature(gpu.Device, FeatureName.ShaderF16) == 0, "The adapter does not offer ShaderF16.");

        //Assert
        ChainHasExtendedTypes(gpu, FeatureName.Subgroups, FeatureName.ShaderF16).Should().BeTrue();
        ChainHasExtendedTypes(gpu, FeatureName.Subgroups).Should().BeFalse();
        ChainHasExtendedTypes(gpu, FeatureName.ShaderF16).Should().BeFalse();
    }

    // Whether the feature chain for adopting a device with these features enables VkPhysicalDeviceShaderSubgroupExtendedTypesFeatures.
    private static bool ChainHasExtendedTypes(GpuSession gpu, params FeatureName[] features)
    {
        const uint extendedTypes = 1000175000u;
        CodebrixVulkanDeviceInfo info = default;
        WebGpu.CodebrixDeviceGetVulkanInfo(gpu.Device, &info).Should().Be(Status.Success);
        fixed (FeatureName* required = features)
        {
            CodebrixVulkanAdoptDescriptor descriptor = new CodebrixVulkanAdoptDescriptor
            {
                Instance = info.Instance,
                PhysicalDevice = info.PhysicalDevice,
                InstanceApiVersion = info.InstanceApiVersion,
                GetInstanceProcAddr = info.GetInstanceProcAddr,
                EnabledInstanceExtensionCount = info.EnabledInstanceExtensionCount,
                EnabledInstanceExtensions = info.EnabledInstanceExtensions,
                RequiredFeatureCount = (nuint)features.Length,
                RequiredFeatures = required,
            };
            using VulkanAdoptRequirements requirements = VulkanAdoptRequirements.Query(&descriptor);
            for (byte* structure = (byte*)requirements.PhysicalDeviceFeatures2; structure != null; structure = *(byte**)(structure + 8))
            {
                if (*(uint*)structure == extendedTypes) return *(uint*)(structure + 16) == 1u;
            }
        }

        return false;
    }

    private static string Source(string directives, string body) => directives + Shader.Replace("BODY", body);

    private static (ErrorType Type, string Message) Compile(GpuSession gpu, string source)
    {
        WebGpu.DevicePushErrorScope(gpu.Device, ErrorFilter.Validation);
        WebGpu.ShaderModuleRelease(gpu.CreateWgslModule(source));
        (PopErrorScopeStatus _, ErrorType type, string message) = gpu.PopErrorScope();
        return (type, message);
    }

    // What the standard promises about the four values.
    private static void CheckNumbers(GpuSession gpu, List<Invocation> invocations)
    {
        AdapterInfo info = default;
        WebGpu.AdapterGetInfo(gpu.Adapter, &info).Should().Be(Status.Success);
        WebGpu.AdapterInfoFreeMembers(info);
        foreach (IGrouping<uint, Invocation> workgroup in invocations.GroupBy(i => i.Workgroup))
        {
            uint count = workgroup.First().Count;
            workgroup.Should().OnlyContain(i => i.Count == count);
            workgroup.Select(i => i.Id).Distinct().Order().Should().Equal(Enumerable.Range(0, (int)count).Select(id => (uint)id));
        }

        foreach (Invocation[] group in Subgroups(invocations))
        {
            uint size = group[0].Size;
            group.Should().OnlyContain(i => i.Size == size);
            uint.IsPow2(size).Should().BeTrue();
            size.Should().BeInRange(info.SubgroupMinSize, info.SubgroupMaxSize);
            ((uint)group.Length).Should().BeLessThanOrEqualTo(size);
            group.Select(i => i.Me).Should().Equal(Enumerable.Range(0, group.Length).Select(me => (uint)me));
        }
    }

    // The subgroups of every workgroup, each in the order of the ids in it.
    private static List<Invocation[]> Subgroups(List<Invocation> invocations)
        => invocations.GroupBy(i => (i.Workgroup, i.Id)).Select(group => group.OrderBy(i => i.Me).ToArray()).ToList();

    private static void Compare(List<string> problems, Invocation invocation, uint[] expected)
        => Compare(problems, invocation, expected.Select(value => (uint?)value).ToArray());

    private static void Compare(List<string> problems, Invocation invocation, uint?[] expected)
    {
        for (int k = 0; k < expected.Length; k++)
        {
            if (expected[k].HasValue && invocation.Results[k] != expected[k].Value && problems.Count < 20)
            {
                problems.Add("workgroup " + invocation.Workgroup + ", subgroup " + invocation.Id + ", invocation " + invocation.Me + ": result " + k
                    + " is 0x" + invocation.Results[k].ToString("X8") + ", not 0x" + expected[k].Value.ToString("X8"));
            }
        }
    }

    private static uint Sum(IEnumerable<uint> values) => values.Aggregate(0u, (a, b) => unchecked(a + b));

    private static uint Product(IEnumerable<uint> values) => values.Aggregate(1u, (a, b) => unchecked(a * b));

    private static float PowerOfTwos(IEnumerable<uint> values) => values.Aggregate(1f, (a, b) => a * (1 + (b % 2)));

    private static int[] Signed(uint[] values) => values.Select(v => 50 - (int)v).ToArray();

    private static uint[] Unsigned(int[] values) => values.Select(v => unchecked((uint)v)).ToArray();

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static uint[] Ballot(IEnumerable<Invocation> invocations)
    {
        uint[] bits = new uint[4];
        foreach (Invocation invocation in invocations) bits[invocation.Me / 32] |= 1u << (int)(invocation.Me % 32);
        return bits;
    }

    private static List<Invocation> Run(GpuSession gpu, string source, uint x, uint y, uint z)
    {
        uint total = x * y * z;
        ulong size = (ulong)total * Workgroups * Stride * sizeof(uint);
        ShaderModule module = gpu.CreateWgslModule(source.Replace("SIZE", x + ", " + y + ", " + z).Replace("TOTAL", total + "u"));
        ComputePipeline pipeline = gpu.CreateComputePipeline(module, PipelineLayout.Null);
        Buffer storage = gpu.CreateBuffer(BufferUsage.Storage | BufferUsage.CopySrc, size);
        Buffer readback = gpu.CreateBuffer(BufferUsage.MapRead | BufferUsage.CopyDst, size);
        BindGroupLayout layout = WebGpu.ComputePipelineGetBindGroupLayout(pipeline, 0);
        BindGroupEntry entry = new BindGroupEntry { Binding = 0, Buffer = storage, Size = size };
        BindGroupDescriptor descriptor = new BindGroupDescriptor { Layout = layout, EntryCount = 1, Entries = &entry };
        BindGroup group = WebGpu.DeviceCreateBindGroup(gpu.Device, &descriptor);

        CommandEncoder encoder = WebGpu.DeviceCreateCommandEncoder(gpu.Device, null);
        ComputePassEncoder pass = WebGpu.CommandEncoderBeginComputePass(encoder, null);
        WebGpu.ComputePassEncoderSetPipeline(pass, pipeline);
        WebGpu.ComputePassEncoderSetBindGroup(pass, 0, group, 0, null);
        WebGpu.ComputePassEncoderDispatchWorkgroups(pass, Workgroups, 1, 1);
        WebGpu.ComputePassEncoderEnd(pass);
        WebGpu.CommandEncoderCopyBufferToBuffer(encoder, storage, 0, readback, 0, size);
        CommandBuffer commands = WebGpu.CommandEncoderFinish(encoder, null);
        WebGpu.QueueSubmit(gpu.Queue, 1, &commands);
        GpuSession.MapRead(gpu.Device, readback, (nuint)size).Should().Be(MapAsyncStatus.Success, string.Join("; ", gpu.UncapturedErrors));
        uint[] words = new ReadOnlySpan<uint>(WebGpu.BufferGetConstMappedRange(readback, 0, (nuint)size), (int)(size / sizeof(uint))).ToArray();
        WebGpu.BufferUnmap(readback);

        WebGpu.CommandBufferRelease(commands);
        WebGpu.ComputePassEncoderRelease(pass);
        WebGpu.CommandEncoderRelease(encoder);
        WebGpu.BindGroupRelease(group);
        WebGpu.BindGroupLayoutRelease(layout);
        WebGpu.BufferRelease(readback);
        WebGpu.BufferRelease(storage);
        WebGpu.ComputePipelineRelease(pipeline);
        WebGpu.ShaderModuleRelease(module);
        gpu.UncapturedErrors.Should().BeEmpty();

        List<Invocation> invocations = new List<Invocation>();
        for (uint index = 0; index < total * Workgroups; index++)
        {
            uint[] own = words.AsSpan((int)(index * Stride), (int)Stride).ToArray();
            invocations.Add(new Invocation(index / total, own[0], own[1], own[2], own[3], own[4], own[Results..]));
        }

        return invocations;
    }

    private sealed record Invocation(uint Workgroup, uint Id, uint Me, uint Size, uint Count, uint Value, uint[] Results);
}
