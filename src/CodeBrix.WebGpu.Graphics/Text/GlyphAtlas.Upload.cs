using System;
using CodeBrix.WebGpu.Native;

namespace CodeBrix.WebGpu.Graphics.Text;

public sealed partial class GlyphAtlas
{
    /// <summary>
    /// The texture format that holds the atlas's texels: <see cref="TextureFormat.R8Unorm" /> for
    /// <see cref="AtlasPixelFormat.Alpha8" />, <see cref="TextureFormat.RGBA8Unorm" /> for the two RGBA forms (the
    /// coverage is linear data, and white is white in either encoding; an RGBA8UnormSrgb texture holds them too).
    /// </summary>
    public TextureFormat TextureFormat => Format == AtlasPixelFormat.Alpha8 ? TextureFormat.R8Unorm : TextureFormat.RGBA8Unorm;

    /// <summary>
    /// Makes a texture of the atlas's size and format (<see cref="TextureFormat" />; one mip level; texture binding,
    /// copy destination and copy source), writes every texel into it and takes the dirty region (it is all written).
    /// Make it again whenever the atlas has grown (and <see cref="SpriteBatch.Forget" /> the old one).
    /// </summary>
    /// <param name="context">The graphics context.</param>
    /// <param name="label">A label, or null.</param>
    /// <returns>The texture (the caller owns it).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context" /> is null.</exception>
    public GpuTexture CreateTexture(GraphicsContext context, string label = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        GpuTexture texture = context.CreateTexture2D(Width, Height, TextureFormat, TextureUsage.TextureBinding | TextureUsage.CopyDst | TextureUsage.CopySrc, 1, label ?? "glyph atlas");
        try
        {
            texture.WriteRegion(new TextureRegion(0, 0, Width, Height), pixels);
        }
        catch
        {
            texture.Dispose();
            throw;
        }

        dirty = null;
        return texture;
    }

    /// <summary>
    /// Writes the region changed since the last upload into <paramref name="texture" /> (mip level 0) and takes it:
    /// true when something was written, false when nothing had changed. The texture must be the atlas's size, with
    /// copy destination usage, in a format of the atlas's texel size (R8Unorm for Alpha8; RGBA8Unorm or RGBA8UnormSrgb
    /// for the RGBA forms) - for example a texture made by <see cref="CreateTexture" />, or
    /// <see cref="GraphicsContext.CreateTextureFromRgba" /> from <see cref="Pixels" /> without mipmaps.
    /// </summary>
    /// <param name="texture">The texture.</param>
    /// <returns>True when a region was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="texture" /> is null.</exception>
    /// <exception cref="InvalidOperationException">Nothing written or taken: the texture's size is not the atlas's (the atlas has GROWN: make the texture again at the atlas's size and draw with the new one), its format does not hold the atlas's texels, or it lacks copy destination usage.</exception>
    public bool UploadTo(GpuTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        if (texture.Width != Width || texture.Height != Height)
        {
            throw new InvalidOperationException("The texture is " + texture.Width + " x " + texture.Height + " texels and the glyph atlas " + Width + " x " + Height + ": the atlas has grown; make the texture again at the atlas's size (CreateTexture) and draw with the new one.");
        }

        bool fits = texture.Format switch
        {
            TextureFormat.R8Unorm => Format == AtlasPixelFormat.Alpha8,
            TextureFormat.RGBA8Unorm or TextureFormat.RGBA8UnormSrgb => Format != AtlasPixelFormat.Alpha8,
            _ => false,
        };
        if (!fits) throw new InvalidOperationException("The texture's format is " + texture.Format + "; the glyph atlas's texels (" + Format + ") go into " + TextureFormat + ": make the texture in that format.");
        if ((texture.Usage & TextureUsage.CopyDst) == 0) throw new InvalidOperationException("The texture was made without TextureUsage.CopyDst, so nothing can be written into it: make it with CreateTexture.");
        AtlasRect? region = TakeDirty();
        if (!region.HasValue || region.Value.IsEmpty) return false;
        AtlasRect rect = region.Value;
        texture.WriteRegion(new TextureRegion(rect.X, rect.Y, rect.Width, rect.Height), RegionPixels(rect));
        return true;
    }
}
