using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CodeBrix.WebGpu.Graphics.Lighting;
using CodeBrix.WebGpu.Graphics.Shaders;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics.Models;

/// <summary>
/// The CPU-only parts of the model shader's data (the WebPlatform graphics crate's pbr_data.rs): the frame uniforms,
/// the material uniforms and the instance record as the WGSL of <see cref="PbrBodyShader" /> lays them out, the
/// shader features a material needs, morph-delta packing and the pipeline culling of a feature set. Host-tested.
/// </summary>
internal static class PbrData
{
    /// <summary>The bytes of <see cref="PbrFrameUniforms" />.</summary>
    public const int FrameUniformSize = 2048;

    /// <summary>The bytes of <see cref="PbrMaterialUniforms" />.</summary>
    public const int MaterialUniformSize = 256;

    /// <summary>The bytes of <see cref="PbrInstance" />.</summary>
    public const int InstanceSize = 112;

    /// <summary>The bytes of <see cref="PbrDrawUniforms" />.</summary>
    public const int DrawUniformSize = 48;

    /// <summary>The instance flag (<see cref="PbrInstance.Flags" /> x, bit 0): the instance receives shadows.</summary>
    public const uint InstanceReceivesShadows = 1;

    /// <summary>
    /// The frame uniforms of a Begin: the camera, the exposure, the hemispheric ambient and up to eight directional
    /// lights (the key light first, then the additional ones; a light with no intensity or no direction is skipped).
    /// <see cref="PbrFrameUniforms.Environment" /> x is 0 (the hemispheric ambient) and w the environment rotation; the
    /// renderer sets the rest when it picks an environment. Everything after the directional lights (local lights,
    /// shadows, cascades) is zero, the matrices there identity: "no local lights, no shadows", which the shader
    /// variants without LOCAL_LIGHTS and SHADOWS do not read.
    /// </summary>
    /// <param name="camera">The camera.</param>
    /// <param name="lighting">The lighting.</param>
    /// <param name="aspectRatio">The target's aspect ratio.</param>
    /// <returns>The uniforms.</returns>
    public static PbrFrameUniforms CreateFrame(Camera camera, SceneLighting lighting, float aspectRatio)
    {
        Color4 sky = lighting.AmbientColor;
        Color4 ground = lighting.AmbientGroundColor ?? sky;
        Vector3 up = lighting.AmbientUp.LengthSquared() > 0 ? Vector3.Normalize(lighting.AmbientUp) : Vector3.UnitY;
        PbrFrameUniforms frame = default;
        frame.ViewProjection = camera.GetViewProjectionMatrix(aspectRatio);
        frame.CameraPosition = new Vector4(camera.Position, lighting.Exposure);
        frame.AmbientSky = sky.ToVector4();
        frame.AmbientGround = ground.ToVector4();
        frame.Environment = new Vector4(0f, 0f, 0f, lighting.EnvironmentRotation);
        frame.SunMatrix = Matrix4x4.Identity;
        for (int index = 0; index < 4; index++) frame.SpotMatrices[index] = Matrix4x4.Identity;
        for (int index = 0; index < 3; index++) frame.SunCascadeMatrices[index] = Matrix4x4.Identity;
        int lights = 0;
        AddLight(ref frame, ref lights, lighting.LightDirection, lighting.LightColor, lighting.LightIntensity);
        List<DirectionalLight> more = lighting.AdditionalLights;
        for (int index = 0; index < more.Count && lights < SceneLighting.MaxDirectionalLights; index++)
        {
            DirectionalLight light = more[index];
            AddLight(ref frame, ref lights, light.Direction, light.Color, light.Intensity);
        }

        frame.AmbientUp = new Vector4(up, lights);
        return frame;
    }

    /// <summary>
    /// Writes the chosen local lights (<paramref name="chosen" />: indices into <paramref name="lights" />, at most
    /// <see cref="SceneLighting.MaxLocalLights" />) into the frame: four Vector4 each - position and 1 / range (0 for an
    /// infinite range); colour times intensity and the spot flag; the unit axis and cos(outer angle); cos(inner angle),
    /// the shadow layer (-1: none) and the normal offset - and their count into <see cref="PbrFrameUniforms.Local" /> x.
    /// A point light's axis row is (0, -1, 0, -1) and its last row (1, -1, 0, 0).
    /// </summary>
    /// <param name="frame">The frame uniforms.</param>
    /// <param name="lights">The lighting's local lights.</param>
    /// <param name="chosen">The chosen lights, most important first.</param>
    /// <param name="spotLayers">Per chosen light: its spot shadow layer, or -1 (empty: none casts).</param>
    /// <param name="spotNormalOffsets">Per chosen light: its shadow's normal offset in world units per metre (empty: 0).</param>
    public static void SetLocalLights(ref PbrFrameUniforms frame, IReadOnlyList<LocalLight> lights, ReadOnlySpan<int> chosen, ReadOnlySpan<int> spotLayers, ReadOnlySpan<float> spotNormalOffsets)
    {
        int count = Math.Min(chosen.Length, SceneLighting.MaxLocalLights);
        for (int slot = 0; slot < count; slot++)
        {
            LocalLight light = lights[chosen[slot]];
            float range = light.Range;
            float inverseRange = float.IsFinite(range) ? 1f / range : 0f;
            Vector3 radiance = light.Radiance;
            int at = slot * 4;
            frame.LocalLights[at] = new Vector4(light.Position, inverseRange);
            if (light is SpotLight spot)
            {
                int layer = slot < spotLayers.Length ? spotLayers[slot] : -1;
                float offset = layer >= 0 && slot < spotNormalOffsets.Length ? spotNormalOffsets[slot] : 0f;
                frame.LocalLights[at + 1] = new Vector4(radiance, 1f);
                frame.LocalLights[at + 2] = new Vector4(Vector3.Normalize(spot.Direction), MathF.Cos(spot.ClampedOuterAngle));
                frame.LocalLights[at + 3] = new Vector4(MathF.Cos(spot.ClampedInnerAngle), layer, offset, 0f);
            }
            else
            {
                frame.LocalLights[at + 1] = new Vector4(radiance, 0f);
                frame.LocalLights[at + 2] = new Vector4(0f, -1f, 0f, -1f);
                frame.LocalLights[at + 3] = new Vector4(1f, -1f, 0f, 0f);
            }
        }

        frame.Local.X = count;
    }

    /// <summary>The depth bias of the sun's shadow test, in the map's depth (0..1).</summary>
    public const float SunDepthBias = 0.0002f;

    /// <summary>The depth bias of a spotlight's shadow test.</summary>
    public const float SpotDepthBias = 0.00005f;

    /// <summary>The normal offset of the shadow test, in texels of the map.</summary>
    public const float NormalOffsetTexels = 1.5f;

    /// <summary>
    /// Writes the shadows of the pair: the sun's view (when its shadow is drawn; the first cascade's) and the spotlights'
    /// views (layer order), with their settings.
    /// </summary>
    /// <param name="frame">The frame uniforms.</param>
    /// <param name="lighting">The lighting (its shadow settings).</param>
    /// <param name="sun">The sun's view, or null.</param>
    /// <param name="spots">The spotlights' views, layer order.</param>
    public static void SetShadows(ref PbrFrameUniforms frame, SceneLighting lighting, ShadowView sun, ReadOnlySpan<ShadowView> spots)
    {
        if (sun != null)
        {
            SunShadowSettings settings = lighting.SunShadows ?? new SunShadowSettings();
            frame.Local.Y = 1f;
            frame.Local.Z = sun.Texel * NormalOffsetTexels;
            frame.SunMatrix = sun.ViewProjection;
            frame.SunShadow = new Vector4(Math.Clamp(settings.Strength, 0f, 1f), Shadows.SampleGrid(settings.Softness), 1f / Shadows.Texels(settings.MapSize), SunDepthBias);
        }

        int count = Math.Min(spots.Length, SceneLighting.MaxShadowedSpotlights);
        for (int layer = 0; layer < count; layer++) frame.SpotMatrices[layer] = spots[layer].ViewProjection;
        if (spots.Length > 0)
        {
            SpotShadowSettings settings = lighting.SpotShadows ?? new SpotShadowSettings();
            frame.SpotShadow = new Vector4(Math.Clamp(settings.Strength, 0f, 1f), Shadows.SampleGrid(settings.Softness), 1f / Shadows.Texels(settings.MapSize), SpotDepthBias);
        }
    }

    /// <summary>
    /// Writes the sun's cascades after <see cref="SetShadows" /> wrote the first one's view. One cascade writes nothing:
    /// the frame is the single map's, byte for byte. More: their count (<see cref="PbrFrameUniforms.Local" /> w), the
    /// camera's view direction and the blend band, their far ends, each one's depth bias (the single map's times its texel
    /// over the single map's texel - the same bias per texel; also into SunShadow w for the first) and normal offset, and
    /// the matrices of cascades 1 to 3.
    /// </summary>
    /// <param name="frame">The frame uniforms.</param>
    /// <param name="cascades">The cascades.</param>
    public static void SetSunCascades(ref PbrFrameUniforms frame, SunCascades cascades)
    {
        int count = Math.Min(cascades.Count, 4);
        if (count <= 1) return;
        frame.Local.W = count;
        frame.SunView = new Vector4(cascades.Forward, cascades.Blend);
        frame.SunSplits = new Vector4(cascades.Splits[0], cascades.Splits[1], cascades.Splits[2], cascades.Splits[3]);
        for (int index = 0; index < count; index++)
        {
            ShadowView view = cascades.Views[index];
            SetLane(ref frame.SunBiases, index, SunDepthBias * cascades.TexelScales[index]);
            SetLane(ref frame.SunOffsets, index, view.Texel * NormalOffsetTexels);
            if (index > 0) frame.SunCascadeMatrices[index - 1] = view.ViewProjection;
        }

        frame.SunShadow.W = frame.SunBiases.X;
    }

    /// <summary>
    /// The sun's shadow numbers of a pair's frame uniforms (what the model shader tests with): the single map's, or with
    /// cascades the LAST cascade's matrix, bias and offset, with every cascade's numbers. False when the pair does not cast
    /// the sun's shadow.
    /// </summary>
    /// <param name="frame">The frame uniforms.</param>
    /// <param name="numbers">Receives the numbers.</param>
    /// <returns>True when the sun casts.</returns>
    public static bool SunShadowNumbers(in PbrFrameUniforms frame, out SunShadowNumbers numbers)
    {
        numbers = default;
        if (frame.Local.Y < 0.5f) return false;
        int last = Math.Clamp((int)frame.Local.W, 1, 4) - 1;
        Matrix4x4 matrix = last == 0 ? frame.SunMatrix : frame.SunCascadeMatrices[last - 1];
        float bias = last == 0 ? frame.SunShadow.W : Lane(frame.SunBiases, last);
        float offset = last == 0 ? frame.Local.Z : Lane(frame.SunOffsets, last);
        SunShadowCascades cascades = null;
        if (last > 0)
        {
            Matrix4x4[] matrices = new Matrix4x4[4];
            matrices[0] = frame.SunMatrix;
            for (int index = 1; index <= last; index++) matrices[index] = frame.SunCascadeMatrices[index - 1];
            cascades = new SunShadowCascades(
                last + 1,
                new Vector3(frame.SunView.X, frame.SunView.Y, frame.SunView.Z),
                frame.SunView.W,
                ToArray(frame.SunSplits),
                matrices,
                ToArray(frame.SunBiases),
                ToArray(frame.SunOffsets));
        }

        numbers = new SunShadowNumbers(matrix, frame.SunShadow.Z, bias, offset, (int)MathF.Max(frame.SunShadow.Y, 1f), frame.SunShadow.X, last, cascades);
        return true;
    }

    /// <summary>True when the key light took the first light slot (it is lit), so the sun's shadow can darken it.</summary>
    /// <param name="lighting">The lighting.</param>
    /// <returns>True when the key light shades.</returns>
    public static bool KeyLightShades(SceneLighting lighting) => lighting.LightIntensity != 0f && lighting.LightDirection.LengthSquared() > 0f;

    /// <summary>
    /// A material's uniforms: the factors, the dielectric reflectance from the index of refraction, the
    /// texture-coordinate set of each slot (a bit each), the emissive-times-vertex-colour flag and each slot's transform
    /// as two rows.
    /// </summary>
    /// <param name="source">The material.</param>
    /// <returns>The uniforms.</returns>
    public static PbrMaterialUniforms CreateMaterial(ModelMaterial source)
    {
        PbrMaterialUniforms data = default;
        data.BaseColor = source.BaseColorFactor;
        data.Emissive = new Vector4(source.EmissiveFactor * source.EmissiveStrength, source.ClearCoatRoughness);
        data.Params = new Vector4(source.MetallicFactor, source.RoughnessFactor, source.NormalScale, source.OcclusionStrength);
        float ior = Math.Max(source.IndexOfRefraction, 1f);
        float f0 = (ior - 1f) / (ior + 1f);
        data.Extra = new Vector4(source.AlphaCutoff, f0 * f0, source.SpecularFactor, source.ClearCoatFactor);
        data.Specular = new Vector4(source.SpecularColor, 0f);
        uint texCoords = 0;
        for (int slot = 0; slot < SlotCount; slot++)
        {
            ModelTextureSlot texture = source.GetTextureSlot((ModelTextureKind)slot);
            if (texture.TexCoord == 1) texCoords |= 1u << slot;
            UvRows(texture.Transform, out data.Uv[slot * 2], out data.Uv[(slot * 2) + 1]);
        }

        data.TexCoordSets = texCoords;
        data.EmissiveVertexColor = source.EmissiveVertexColor ? 1u : 0u;
        return data;
    }

    /// <summary>The shader features a material needs; a normal map counts only when its texture was loaded.</summary>
    /// <param name="source">The material.</param>
    /// <returns>The features.</returns>
    public static PbrFeatures MaterialFeatures(ModelMaterial source)
    {
        PbrFeatures features = PbrFeatures.None;
        if (source.NormalTexture.Texture != null) features |= PbrFeatures.NormalMap;
        if (source.Unlit) features |= PbrFeatures.Unlit;
        if (source.AlphaMode == MaterialAlphaMode.Mask) features |= PbrFeatures.AlphaMask;
        if (source.AlphaMode == MaterialAlphaMode.Blend) features |= PbrFeatures.AlphaBlend;
        if (source.DoubleSided) features |= PbrFeatures.DoubleSided;
        if (source.ClearCoatFactor > 0f) features |= PbrFeatures.ClearCoat;
        return features;
    }

    /// <summary>The number of texture slots of a material.</summary>
    public const int SlotCount = 5;

    /// <summary>The material bind groups a material keeps for texture combinations of the application's (a flipbook's frames).</summary>
    public const int KeptOverrideGroups = 32;

    /// <summary>The byte offset of a slot's two transform rows in the material uniforms (32 bytes each slot).</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The offset.</returns>
    public static int UvRowsOffset(ModelTextureKind slot) => UvRowsBase + ((int)slot * 32);

    /// <summary>The byte offset of the texture-coordinate rows in <see cref="PbrMaterialUniforms" /> (after five Vector4 of factors and four flags).</summary>
    public const int UvRowsBase = 96;

    /// <summary>The two uniform rows of a texture-coordinate transform: the shader's <c>uv = (dot(row0.xyz, (u, v, 1)), dot(row1.xyz, (u, v, 1)))</c>.</summary>
    /// <param name="transform">The transform (<c>Vector2.Transform(uv, transform)</c>).</param>
    /// <param name="row0">The first row.</param>
    /// <param name="row1">The second row.</param>
    public static void UvRows(Matrix3x2 transform, out Vector4 row0, out Vector4 row1)
    {
        row0 = new Vector4(transform.M11, transform.M21, transform.M31, 0f);
        row1 = new Vector4(transform.M12, transform.M22, transform.M32, 0f);
    }

    /// <summary>
    /// Appends a primitive's morph deltas (target-major, then vertex, then the channels present) and returns (first
    /// delta, channels, stride) - (0, 0, 0) when no target moves anything.
    /// </summary>
    /// <param name="primitive">The primitive.</param>
    /// <param name="deltas">The model's delta list.</param>
    /// <returns>Where they start, the channel bits and the deltas per vertex.</returns>
    public static (uint Base, uint Channels, uint Stride) PackMorph(ModelPrimitive primitive, List<Vector4> deltas)
    {
        uint channels = 0;
        foreach (ModelMorphTarget target in primitive.MorphTargets)
        {
            if (target.PositionDeltas.Length > 0) channels |= 1;
            if (target.NormalDeltas.Length > 0) channels |= 2;
            if (target.TangentDeltas.Length > 0) channels |= 4;
        }

        uint stride = (uint)BitOperations.PopCount(channels);
        if (stride == 0) return (0, 0, 0);
        uint start = (uint)deltas.Count;
        int vertices = primitive.VertexCount;
        foreach (ModelMorphTarget target in primitive.MorphTargets)
        {
            ReadOnlySpan<Vector3> positions = target.PositionDeltas.Span;
            ReadOnlySpan<Vector3> normals = target.NormalDeltas.Span;
            ReadOnlySpan<Vector3> tangents = target.TangentDeltas.Span;
            for (int vertex = 0; vertex < vertices; vertex++)
            {
                if ((channels & 1) != 0) deltas.Add(new Vector4(vertex < positions.Length ? positions[vertex] : Vector3.Zero, 0f));
                if ((channels & 2) != 0) deltas.Add(new Vector4(vertex < normals.Length ? normals[vertex] : Vector3.Zero, 0f));
                if ((channels & 4) != 0) deltas.Add(new Vector4(vertex < tangents.Length ? tangents[vertex] : Vector3.Zero, 0f));
            }
        }

        return (start, channels, stride);
    }

    /// <summary>True for 8- and 10-bit UNORM colour formats: the shader encodes to sRGB itself (sRGB formats encode in hardware; float formats stay linear).</summary>
    /// <param name="format">The target format.</param>
    /// <returns>True when the shader encodes.</returns>
    public static bool NeedsShaderEncoding(TextureFormat format) =>
        format is TextureFormat.RGBA8Unorm or TextureFormat.BGRA8Unorm or TextureFormat.RGB10A2Unorm;

    /// <summary>
    /// A model pipeline's face culling and front face for its features: clockwise front faces when the draw mirrors
    /// (glTF 2.0 rule); <see cref="PbrFeatures.BackFaces" /> culls the front faces and <see cref="PbrFeatures.FrontFaces" />
    /// the back faces (the two draws of a blended double-sided part), else a double-sided material culls nothing and
    /// every other culls back faces. "Front" is always the front of the mirrored-or-not winding, so a mirrored
    /// instance's two draws still draw its far side first.
    /// </summary>
    /// <param name="features">The draw's features (with the pipeline-only flags).</param>
    /// <returns>The culling and the front face.</returns>
    public static (CullPreset Cull, FrontFace Front) PipelineCulling(PbrFeatures features)
    {
        FrontFace front = (features & PbrFeatures.Mirrored) != 0 ? FrontFace.CW : FrontFace.CCW;
        CullPreset cull;
        if ((features & PbrFeatures.BackFaces) != 0) cull = CullPreset.Front;
        else if ((features & PbrFeatures.FrontFaces) != 0) cull = CullPreset.Back;
        else if ((features & PbrFeatures.DoubleSided) != 0) cull = CullPreset.None;
        else cull = CullPreset.Back;
        return (cull, front);
    }

    /// <summary>The determinant of a matrix's upper 3 x 3 (negative = the transform mirrors).</summary>
    /// <param name="m">The matrix.</param>
    /// <returns>The determinant.</returns>
    public static float Determinant3(in Matrix4x4 m) =>
        (m.M11 * ((m.M22 * m.M33) - (m.M23 * m.M32))) - (m.M12 * ((m.M21 * m.M33) - (m.M23 * m.M31))) + (m.M13 * ((m.M21 * m.M32) - (m.M22 * m.M31)));

    private static float Lane(in Vector4 value, int index) => index switch { 0 => value.X, 1 => value.Y, 2 => value.Z, _ => value.W };

    private static void SetLane(ref Vector4 value, int index, float lane)
    {
        switch (index)
        {
            case 0: value.X = lane; break;
            case 1: value.Y = lane; break;
            case 2: value.Z = lane; break;
            default: value.W = lane; break;
        }
    }

    private static float[] ToArray(Vector4 value) => new[] { value.X, value.Y, value.Z, value.W };

    private static void AddLight(ref PbrFrameUniforms frame, ref int lights, Vector3 direction, Color4 color, float intensity)
    {
        if (intensity == 0f || direction.LengthSquared() == 0f) return;
        Vector3 normalized = Vector3.Normalize(direction);
        frame.Lights[lights * 2] = new Vector4(normalized, 0f);
        frame.Lights[(lights * 2) + 1] = new Vector4(color.R * intensity, color.G * intensity, color.B * intensity, 0f);
        lights++;
    }
}

/// <summary>
/// The frame uniforms of the model shader (2048 bytes; pbr_body.wgsl's FrameUniforms - a vec4 is 16 bytes, a mat4x4 64).
/// The first 400 bytes are the camera, ambient, environment and directional lights; the rest carries the local lights,
/// the shadows and the sun's cascades, zero (and identity matrices) while a frame has none.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = PbrData.FrameUniformSize)]
internal struct PbrFrameUniforms
{
    /// <summary>The camera's view-projection matrix.</summary>
    [FieldOffset(0)]
    public Matrix4x4 ViewProjection;

    /// <summary>xyz: the camera position; w: the exposure.</summary>
    [FieldOffset(64)]
    public Vector4 CameraPosition;

    /// <summary>The hemispheric ambient's sky colour.</summary>
    [FieldOffset(80)]
    public Vector4 AmbientSky;

    /// <summary>The hemispheric ambient's ground colour.</summary>
    [FieldOffset(96)]
    public Vector4 AmbientGround;

    /// <summary>xyz: the ambient's up direction; w: the directional light count.</summary>
    [FieldOffset(112)]
    public Vector4 AmbientUp;

    /// <summary>x: 1 for image-based lighting; y: intensity; z: prefiltered mip count - 1; w: rotation about +Y.</summary>
    [FieldOffset(128)]
    public Vector4 Environment;

    /// <summary>Eight directional lights as (direction, colour) pairs.</summary>
    [FieldOffset(144)]
    public PbrLightArray Lights;

    /// <summary>x: local light count; y: 1 when the key light casts the sun's shadow; z: the sun's normal offset; w: the sun's cascades.</summary>
    [FieldOffset(400)]
    public Vector4 Local;

    /// <summary>The sun's shadow: strength, samples per side, 1 / map size, depth bias.</summary>
    [FieldOffset(416)]
    public Vector4 SunShadow;

    /// <summary>The spotlights' shadows: as <see cref="SunShadow" />.</summary>
    [FieldOffset(432)]
    public Vector4 SpotShadow;

    /// <summary>The sun's view-projection (the first cascade's).</summary>
    [FieldOffset(448)]
    public Matrix4x4 SunMatrix;

    /// <summary>Four spotlight shadow view-projections.</summary>
    [FieldOffset(512)]
    public PbrMatrix4Array SpotMatrices;

    /// <summary>Sixteen local lights, four Vector4 each.</summary>
    [FieldOffset(768)]
    public PbrLocalLightArray LocalLights;

    /// <summary>The sun's cascades: xyz the camera's view direction, w the blend band.</summary>
    [FieldOffset(1792)]
    public Vector4 SunView;

    /// <summary>The far end of each cascade.</summary>
    [FieldOffset(1808)]
    public Vector4 SunSplits;

    /// <summary>Each cascade's depth bias.</summary>
    [FieldOffset(1824)]
    public Vector4 SunBiases;

    /// <summary>Each cascade's normal offset.</summary>
    [FieldOffset(1840)]
    public Vector4 SunOffsets;

    /// <summary>The view-projections of cascades 1 to 3.</summary>
    [FieldOffset(1856)]
    public PbrMatrix3Array SunCascadeMatrices;
}

/// <summary>Eight lights as (direction, colour) pairs.</summary>
[InlineArray(16)]
internal struct PbrLightArray
{
    private Vector4 element;
}

/// <summary>Sixteen local lights, four Vector4 each.</summary>
[InlineArray(64)]
internal struct PbrLocalLightArray
{
    private Vector4 element;
}

/// <summary>Four matrices.</summary>
[InlineArray(4)]
internal struct PbrMatrix4Array
{
    private Matrix4x4 element;
}

/// <summary>Three matrices.</summary>
[InlineArray(3)]
internal struct PbrMatrix3Array
{
    private Matrix4x4 element;
}

/// <summary>The material uniforms of the model shader (256 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PbrMaterialUniforms
{
    public Vector4 BaseColor;
    public Vector4 Emissive;
    public Vector4 Params;
    public Vector4 Extra;
    public Vector4 Specular;
    public uint Flags;
    public uint TexCoordSets;
    public uint EmissiveVertexColor;
    public uint Reserved1;
    public PbrUvRows Uv;
}

/// <summary>Two texture-coordinate transform rows for each of the five texture slots.</summary>
[InlineArray(10)]
internal struct PbrUvRows
{
    private Vector4 element;
}

/// <summary>
/// One instance record in the instance storage buffer (112 bytes): the world matrix, where its node matrices, joint
/// palettes and morph weights start, its emissive strength, its tint (rgb) and alpha (a), and its flags (x bit 0: it
/// receives shadows; y: the level-of-detail fade's dither code, 0 for none; z, w reserved).
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = PbrData.InstanceSize)]
internal struct PbrInstance
{
    [FieldOffset(0)]
    public Matrix4x4 World;

    [FieldOffset(64)]
    public uint NodeBase;

    [FieldOffset(68)]
    public uint JointBase;

    [FieldOffset(72)]
    public uint WeightBase;

    [FieldOffset(76)]
    public float Emissive;

    [FieldOffset(80)]
    public Vector4 Tint;

    [FieldOffset(96)]
    public uint Flags;

    [FieldOffset(100)]
    public uint Dither;

    [FieldOffset(104)]
    public uint Reserved0;

    [FieldOffset(108)]
    public uint Reserved1;
}

/// <summary>The per-draw-item uniforms (48 bytes, one dynamic-offset slot each).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PbrDrawUniforms
{
    public uint Node;
    public uint BaseVertex;
    public uint SkinBase;
    public uint JointOffset;
    public uint MorphTargets;
    public uint MorphWeightOffset;
    public uint MorphDeltaBase;
    public uint MorphVertexCount;
    public uint MorphChannels;
    public uint MorphStride;
    public uint Reserved0;
    public uint Reserved1;
}

/// <summary>
/// The numbers of a <see cref="SunShadowMap" /> without its views, read from the pair's frame uniforms (what the model
/// shader tests with, so the two agree).
/// </summary>
/// <param name="Matrix">World to the map's clip space (with cascades, the last cascade's).</param>
/// <param name="Texel">One texel in the map's 0..1 coordinates.</param>
/// <param name="DepthBias">The depth bias.</param>
/// <param name="NormalOffset">The normal offset, world units.</param>
/// <param name="Softness">Comparisons per side of the filter grid.</param>
/// <param name="Strength">How dark the shadow is.</param>
/// <param name="Layer">The layer of the sun's map the numbers are of: the last cascade's (0 for the single map).</param>
/// <param name="Cascades">Every cascade's numbers, or null for the single map.</param>
internal readonly record struct SunShadowNumbers(Matrix4x4 Matrix, float Texel, float DepthBias, float NormalOffset, int Softness, float Strength, int Layer, SunShadowCascades Cascades);
