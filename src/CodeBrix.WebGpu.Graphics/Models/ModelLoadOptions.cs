using System;
using System.Collections.Generic;

namespace CodeBrix.WebGpu.Graphics;

/// <summary>How strictly a glTF file is validated while it is read.</summary>
public enum ModelValidation
{
    /// <summary>Full validation; any problem fails the load.</summary>
    Strict,

    /// <summary>Validate, repairing what can be repaired (the default).</summary>
    TryFix,

    /// <summary>No validation (fastest; for files you trust).</summary>
    Skip,
}

/// <summary>Options for <see cref="GraphicsContext.LoadModel(string, ModelLoadOptions)" />.</summary>
public sealed class ModelLoadOptions
{
    /// <summary>True (default) to decode and upload the material textures.</summary>
    public bool LoadTextures { get; set; } = true;

    /// <summary>True (default) for GPU-generated mipmaps on every texture.</summary>
    public bool Mipmaps { get; set; } = true;

    /// <summary>
    /// True (default) to create colour textures (base colour, emissive) as sRGB, as glTF specifies; false creates them
    /// linear (sampling returns the stored values - for renderers that work in gamma space). Data textures (normal,
    /// metallic-roughness, occlusion) are always linear.
    /// </summary>
    public bool ColorTexturesSrgb { get; set; } = true;

    /// <summary>True (default) to generate tangents for primitives whose material has a normal map and whose file has no TANGENT.</summary>
    public bool GenerateTangents { get; set; } = true;

    /// <summary>True (default) to decode the images of a model on several threads before uploading them.</summary>
    public bool DecodeTexturesInParallel { get; set; } = true;

    /// <summary>
    /// The largest side a texture may have, in pixels; 0 (the default) keeps every image at its own size. A larger image
    /// is halved (both sides) until both sides fit, resampled by CodeBrix.Imaging's default resize filter, before it is
    /// uploaded. Decoded textures sit on the GPU as uncompressed RGBA8, so this is the main lever on a model's memory:
    /// 2048 x 2048 is 16 MiB, 1024 x 1024 is 4 MiB. Negative values are treated as 0.
    /// </summary>
    public int MaxTextureSize { get; set; }

    /// <summary>
    /// False (the default) copies the vertices of every primitive. True stores ONE copy of the vertices that several
    /// primitives share: when two primitives of a model name the same accessors for every vertex attribute and morph
    /// target (the usual way to give one mesh two materials), the second draws the first's vertices instead of a copy
    /// of them. Primitives whose normals or tangents are generated never share, because those depend on each
    /// primitive's own triangles. The picture is the same either way.
    /// </summary>
    public bool ShareVertexData { get; set; }

    /// <summary>The validation level. Default <see cref="ModelValidation.TryFix" />.</summary>
    public ModelValidation Validation { get; set; } = ModelValidation.TryFix;

    /// <summary>
    /// A cache shared by several loads: an external image file (for example a kit's shared colormap.png) is decoded and
    /// uploaded once and reused by every model that names it. The cache owns those textures; disposing a model leaves
    /// them alone. Null (the default) = every model owns its textures.
    /// </summary>
    public ModelTextureCache TextureCache { get; set; }

    /// <summary>A label for the model's GPU objects, or null (the file name).</summary>
    public string Label { get; set; }
}

/// <summary>
/// Textures decoded from external image files, shared between <see cref="Model" />s loaded with the same cache
/// (<see cref="ModelLoadOptions.TextureCache" />). Owns its textures: dispose it after the models that use them.
/// Not thread-safe.
/// </summary>
public sealed class ModelTextureCache : IDisposable
{
    private readonly Dictionary<(string Path, TextureColorSpace ColorSpace, bool Mipmaps, int MaxSize), GpuTexture> textures = new Dictionary<(string, TextureColorSpace, bool, int), GpuTexture>(new KeyComparer());

    /// <summary>The number of cached textures.</summary>
    public int Count => textures.Count;

    /// <summary>Disposes every cached texture and empties the cache.</summary>
    public void Dispose()
    {
        foreach (GpuTexture texture in textures.Values) texture.Dispose();
        textures.Clear();
    }

    /// <summary>Looks a texture up.</summary>
    /// <param name="path">The full path of the image file.</param>
    /// <param name="colorSpace">The colour space.</param>
    /// <param name="mipmaps">Whether it has mipmaps.</param>
    /// <param name="maxSize">The <see cref="ModelLoadOptions.MaxTextureSize" /> it was loaded with.</param>
    /// <param name="texture">The texture.</param>
    /// <returns>True when cached (and not disposed).</returns>
    internal bool TryGet(string path, TextureColorSpace colorSpace, bool mipmaps, int maxSize, out GpuTexture texture) =>
        textures.TryGetValue((path, colorSpace, mipmaps, Math.Max(maxSize, 0)), out texture) && !texture.IsDisposed;

    /// <summary>Adds a texture.</summary>
    /// <param name="path">The full path.</param>
    /// <param name="colorSpace">The colour space.</param>
    /// <param name="mipmaps">Whether it has mipmaps.</param>
    /// <param name="maxSize">The <see cref="ModelLoadOptions.MaxTextureSize" /> it was loaded with.</param>
    /// <param name="texture">The texture.</param>
    internal void Add(string path, TextureColorSpace colorSpace, bool mipmaps, int maxSize, GpuTexture texture) => textures[(path, colorSpace, mipmaps, Math.Max(maxSize, 0))] = texture;

    private sealed class KeyComparer : IEqualityComparer<(string Path, TextureColorSpace ColorSpace, bool Mipmaps, int MaxSize)>
    {
        public bool Equals((string Path, TextureColorSpace ColorSpace, bool Mipmaps, int MaxSize) x, (string Path, TextureColorSpace ColorSpace, bool Mipmaps, int MaxSize) y) =>
            string.Equals(x.Path, y.Path, StringComparison.Ordinal) && x.ColorSpace == y.ColorSpace && x.Mipmaps == y.Mipmaps && x.MaxSize == y.MaxSize;

        public int GetHashCode((string Path, TextureColorSpace ColorSpace, bool Mipmaps, int MaxSize) value) =>
            HashCode.Combine(StringComparer.Ordinal.GetHashCode(value.Path), value.ColorSpace, value.Mipmaps, value.MaxSize);
    }
}
