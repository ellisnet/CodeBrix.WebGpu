using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using CodeBrix.WebGpu.Graphics;
using Gltf = CodeBrix.Graphics3D.Gltf2.Schema2;

namespace WebGpuGraphicsDemo.Scenes;

/// <summary>
/// Small helpers the scenes share: placing a model by height on the ground, sRGB to linear, and models built in memory
/// as glTF (with CodeBrix.Graphics3D.Gltf2's Schema2 toolkit) for the shapes no kit has - a ground, spheres, quads,
/// terrains.
/// </summary>
internal static class SceneKit
{
    /// <summary>A world matrix that stands a model on <paramref name="at" /> (its lowest point there), scaled to a height and turned.</summary>
    /// <param name="model">The model.</param>
    /// <param name="at">Where its feet go.</param>
    /// <param name="height">Its height in scene units.</param>
    /// <param name="yaw">The turn about +Y in radians.</param>
    /// <returns>The world matrix.</returns>
    public static Matrix4x4 Standing(Model model, Vector3 at, float height, float yaw)
    {
        Vector3 extent = model.BoundsMax - model.BoundsMin;
        float scale = height / MathF.Max(extent.Y, 1e-3f);
        Vector3 foot = new Vector3(model.BoundsCenter.X, model.BoundsMin.Y, model.BoundsCenter.Z);
        return Matrix4x4.CreateTranslation(-foot) * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(at);
    }

    /// <summary>An sRGB byte as a linear value (glTF colour factors are linear).</summary>
    /// <param name="srgb">The byte.</param>
    /// <returns>The linear value.</returns>
    public static float Linear(byte srgb)
    {
        float c = srgb / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    /// <summary>A linear colour factor from sRGB bytes.</summary>
    /// <param name="r">Red.</param>
    /// <param name="g">Green.</param>
    /// <param name="b">Blue.</param>
    /// <param name="alpha">Alpha (0..1).</param>
    /// <returns>The factor.</returns>
    public static Vector4 Color(byte r, byte g, byte b, float alpha = 1f) => new Vector4(Linear(r), Linear(g), Linear(b), alpha);

    /// <summary>A square ground facing up, of the given edge length and sRGB colour.</summary>
    /// <param name="context">The context.</param>
    /// <param name="size">The edge length.</param>
    /// <param name="color">The linear colour factor.</param>
    /// <returns>The model.</returns>
    public static Model Ground(GraphicsContext context, float size, Vector4 color)
    {
        float h = size / 2f;
        Geometry quad = new Geometry
        {
            Positions = new[] { new Vector3(-h, 0, h), new Vector3(h, 0, h), new Vector3(h, 0, -h), new Vector3(-h, 0, -h) },
            Normals = new[] { Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY },
            TexCoords = new[] { new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 0) },
            Indices = new[] { 0, 1, 2, 0, 2, 3 },
        };
        return Build(context, "ground", color, 0f, 0.95f, quad);
    }

    /// <summary>A one-material model of one primitive.</summary>
    /// <param name="context">The context.</param>
    /// <param name="name">The name.</param>
    /// <param name="color">The linear base colour factor (alpha too).</param>
    /// <param name="metallic">Metallic factor.</param>
    /// <param name="roughness">Roughness factor.</param>
    /// <param name="geometry">The geometry.</param>
    /// <returns>The model (its material may still be changed before it is first drawn).</returns>
    public static Model Build(GraphicsContext context, string name, Vector4 color, float metallic, float roughness, Geometry geometry)
    {
        Gltf.ModelRoot root = Gltf.ModelRoot.CreateModel();
        Gltf.Material material = Gltf.Toolkit.WithPBRMetallicRoughness(root.CreateMaterial(name));
        Gltf.Toolkit.WithChannelColor(material, "BaseColor", color);
        Gltf.Toolkit.WithChannelFactor(material, "MetallicRoughness", "MetallicFactor", metallic);
        Gltf.Toolkit.WithChannelFactor(material, "MetallicRoughness", "RoughnessFactor", roughness);
        Gltf.MeshPrimitive primitive = root.CreateMesh(name).CreatePrimitive();
        Gltf.Toolkit.WithVertexAccessor(primitive, "POSITION", geometry.Positions);
        Gltf.Toolkit.WithVertexAccessor(primitive, "NORMAL", geometry.Normals);
        Gltf.Toolkit.WithVertexAccessor(primitive, "TEXCOORD_0", geometry.TexCoords);
        if (geometry.Colors != null) Gltf.Toolkit.WithVertexAccessor(primitive, "COLOR_0", geometry.Colors);
        Gltf.Toolkit.WithIndicesAccessor(primitive, Gltf.PrimitiveType.TRIANGLES, geometry.Indices);
        Gltf.Toolkit.WithMaterial(primitive, material);
        root.UseScene(0).CreateNode(name).Mesh = root.LogicalMeshes[0];
        using MemoryStream glb = new MemoryStream(root.WriteGLB().ToArray());
        return context.LoadModel(glb, null, new ModelLoadOptions { Label = name });
    }

    /// <summary>A quad in the z = 0 plane facing +Z (texture v = 0 at the top).</summary>
    /// <param name="width">Its width.</param>
    /// <param name="height">Its height.</param>
    /// <returns>The geometry.</returns>
    public static Geometry Quad(float width, float height)
    {
        float w = width / 2f;
        float h = height / 2f;
        return new Geometry
        {
            Positions = new[] { new Vector3(-w, -h, 0), new Vector3(w, -h, 0), new Vector3(w, h, 0), new Vector3(-w, h, 0) },
            Normals = new[] { Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ },
            TexCoords = new[] { new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 0) },
            Indices = new[] { 0, 1, 2, 0, 2, 3 },
        };
    }

    /// <summary>A UV sphere centred at the origin, outward counter-clockwise faces.</summary>
    /// <param name="radius">The radius.</param>
    /// <param name="slices">Segments around Y.</param>
    /// <param name="stacks">Segments from pole to pole.</param>
    /// <returns>The geometry.</returns>
    public static Geometry Sphere(float radius, int slices, int stacks)
    {
        List<Vector3> positions = new List<Vector3>();
        List<Vector3> normals = new List<Vector3>();
        List<Vector2> uvs = new List<Vector2>();
        for (int stack = 0; stack <= stacks; stack++)
        {
            float theta = MathF.PI * stack / stacks;
            for (int slice = 0; slice <= slices; slice++)
            {
                float phi = 2f * MathF.PI * slice / slices;
                Vector3 normal = new Vector3(MathF.Sin(theta) * MathF.Cos(phi), MathF.Cos(theta), MathF.Sin(theta) * MathF.Sin(phi));
                positions.Add(normal * radius);
                normals.Add(normal);
                uvs.Add(new Vector2((float)slice / slices, (float)stack / stacks));
            }
        }

        List<int> indices = new List<int>();
        int row = slices + 1;
        for (int stack = 0; stack < stacks; stack++)
        {
            for (int slice = 0; slice < slices; slice++)
            {
                int a = (stack * row) + slice;
                int b = a + row;
                AddOutward(indices, positions, a, b, b + 1);
                AddOutward(indices, positions, a, b + 1, a + 1);
            }
        }

        return new Geometry { Positions = positions.ToArray(), Normals = normals.ToArray(), TexCoords = uvs.ToArray(), Indices = indices.ToArray() };
    }

    /// <summary>A terrain of <paramref name="height" />(x, z) over a square, coloured sand below the water level (y 0) and grass above.</summary>
    /// <param name="context">The context.</param>
    /// <param name="size">The edge length.</param>
    /// <param name="cells">Cells along an edge.</param>
    /// <param name="height">The height function.</param>
    /// <returns>The model.</returns>
    public static Model Terrain(GraphicsContext context, float size, int cells, Func<float, float, float> height)
    {
        int n = cells + 1;
        Vector3[] positions = new Vector3[n * n];
        Vector3[] normals = new Vector3[n * n];
        Vector2[] uvs = new Vector2[n * n];
        Vector4[] colors = new Vector4[n * n];
        float step = size / cells;
        Vector3 sand = new Vector3(0.72f, 0.62f, 0.45f);
        Vector3 grass = new Vector3(0.28f, 0.45f, 0.18f);
        for (int j = 0; j < n; j++)
        {
            for (int i = 0; i < n; i++)
            {
                float x = (i * step) - (size / 2f);
                float z = (j * step) - (size / 2f);
                float y = height(x, z);
                int index = (j * n) + i;
                positions[index] = new Vector3(x, y, z);
                float dx = height(x + 0.01f, z) - height(x - 0.01f, z);
                float dz = height(x, z + 0.01f) - height(x, z - 0.01f);
                normals[index] = Vector3.Normalize(new Vector3(-dx / 0.02f, 1f, -dz / 0.02f));
                uvs[index] = new Vector2(i / (float)cells, j / (float)cells);
                float pebbles = MathF.Sin(x * 5.3f) * MathF.Sin(z * 5.9f) > 0f ? 1f : 0.82f;
                float shade = (0.85f + (0.15f * MathF.Sin((x * 3.1f) + (z * 2.3f)) * MathF.Sin(z * 4.7f))) * (y < 0f ? pebbles : 1f);
                colors[index] = new Vector4(Vector3.Lerp(sand, grass, SmoothStep(0.02f, 0.18f, y)) * shade, 1f);
            }
        }

        List<int> indices = new List<int>();
        for (int j = 0; j < cells; j++)
        {
            for (int i = 0; i < cells; i++)
            {
                int a = (j * n) + i;
                int b = a + n;
                indices.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
            }
        }

        return Build(context, "terrain", Vector4.One, 0f, 0.95f, new Geometry { Positions = positions, Normals = normals, TexCoords = uvs, Colors = colors, Indices = indices.ToArray() });
    }

    /// <summary>The GLSL smoothstep.</summary>
    /// <param name="edge0">The lower edge.</param>
    /// <param name="edge1">The upper edge.</param>
    /// <param name="x">The value.</param>
    /// <returns>0..1.</returns>
    public static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static void AddOutward(List<int> indices, List<Vector3> positions, int a, int b, int c)
    {
        Vector3 normal = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
        if (normal.LengthSquared() < 1e-14f) return;
        Vector3 center = (positions[a] + positions[b] + positions[c]) / 3f;
        if (Vector3.Dot(normal, center) >= 0)
        {
            indices.AddRange(new[] { a, b, c });
        }
        else
        {
            indices.AddRange(new[] { a, c, b });
        }
    }

    /// <summary>Vertex streams and indices of one primitive.</summary>
    internal sealed class Geometry
    {
        /// <summary>POSITION.</summary>
        public Vector3[] Positions { get; set; }

        /// <summary>NORMAL.</summary>
        public Vector3[] Normals { get; set; }

        /// <summary>TEXCOORD_0.</summary>
        public Vector2[] TexCoords { get; set; }

        /// <summary>COLOR_0, or null.</summary>
        public Vector4[] Colors { get; set; }

        /// <summary>Triangle-list indices.</summary>
        public int[] Indices { get; set; }
    }
}
