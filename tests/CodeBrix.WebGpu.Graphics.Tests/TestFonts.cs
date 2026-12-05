using System;
using System.IO;
using CodeBrix.WebGpu.Graphics.Text;

namespace CodeBrix.WebGpu.Graphics.Tests;

/// <summary>
/// The text tests' fonts: Roboto Regular and Open Sans Regular from the CodeBrix.Platform.Fonts.Roboto and
/// .OpenSans repositories (OFL 1.1; each beside its OFL.txt under Assets/fonts-*), read from their bytes once.
/// </summary>
internal static class TestFonts
{
    private static readonly Lazy<Font> roboto = new Lazy<Font>(() => Font.FromBytes(RobotoBytes()));
    private static readonly Lazy<Font> openSans = new Lazy<Font>(() => Font.FromBytes(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "fonts-open-sans", "OpenSans-Regular.ttf"))));

    /// <summary>Roboto Regular (its <c>.notdef</c> glyph is a box).</summary>
    public static Font Roboto => roboto.Value;

    /// <summary>Open Sans Regular (its <c>.notdef</c> glyph has no ink).</summary>
    public static Font OpenSans => openSans.Value;

    /// <summary>The bytes of Roboto Regular.</summary>
    /// <returns>The font file.</returns>
    public static byte[] RobotoBytes() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "fonts-roboto", "Roboto-Regular.ttf"));
}
