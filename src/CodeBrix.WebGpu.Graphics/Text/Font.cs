using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using System.Threading;
using ImagingFont = CodeBrix.Imaging.Fonts.Font;
using ImagingFontCollection = CodeBrix.Imaging.Fonts.FontCollection;
using ImagingFontFamily = CodeBrix.Imaging.Fonts.FontFamily;
using ImagingGlyphMetrics = CodeBrix.Imaging.Fonts.GlyphMetrics;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>
/// One font, read from the bytes of a TrueType or OpenType file (or one face of a collection) - never from the
/// system, and with NO FALLBACK FONT: text in a font is drawn with that font's glyphs alone, and a character it lacks
/// becomes its <c>.notdef</c> glyph (glyph 0), reported as a <see cref="MissingCharacter" />. Fonts are read and
/// shaped by CodeBrix.Imaging's font stack. A variable font is used at its default instance.
/// </summary>
/// <remarks>
/// Hand the same <see cref="Font" /> to everything that draws with it: its <see cref="Id" /> is the key a
/// <see cref="GlyphAtlas" /> keeps its glyphs under, and a font read again from the same bytes is another font. Use a
/// font from one thread at a time.
/// </remarks>
public sealed partial class Font
{
    private static long nextId;

    private readonly ImagingFontFamily family;
    private readonly ImagingFont unitsFont;
    private readonly CharacterMap characterMap;
    private readonly ConcurrentDictionary<int, int> shapedLookups = new ConcurrentDictionary<int, int>();
    private readonly ConcurrentDictionary<float, ImagingFont> sizedFonts = new ConcurrentDictionary<float, ImagingFont>();
    private readonly ConcurrentDictionary<int, GlyphOutline> outlines = new ConcurrentDictionary<int, GlyphOutline>();
    private readonly float ascentUnits;
    private readonly float descentUnits;
    private readonly float lineGapUnits;
    private readonly float capHeightUnits;
    private readonly float xHeightUnits;

    private Font(ImagingFontFamily family, CharacterMap characterMap, int glyphCount, float unitsPerEm, ImagingFont unitsFont)
    {
        Id = Interlocked.Increment(ref nextId);
        this.family = family;
        this.characterMap = characterMap;
        this.unitsFont = unitsFont;
        GlyphCount = glyphCount;
        UnitsPerEm = unitsPerEm;
        string name = family.Name?.Trim();
        FamilyName = string.IsNullOrEmpty(name) ? "Unnamed font" : name;

        CodeBrix.Imaging.Fonts.FontMetrics metrics = unitsFont.FontMetrics;
        float ascent = metrics.Ascender;
        float descent = metrics.Descender;
        float gap = metrics.LineGap;
        if (ascent > 0f || descent < 0f)
        {
            ascentUnits = Math.Max(ascent, 0f);
            descentUnits = Math.Max(-descent, 0f);
            lineGapUnits = Math.Max(gap, 0f);
        }
        else
        {
            ascentUnits = unitsPerEm * 0.8f;
            descentUnits = unitsPerEm * 0.2f;
            lineGapUnits = 0f;
        }

        capHeightUnits = metrics.CapHeight > 0 ? metrics.CapHeight : unitsPerEm * 0.7f;
        xHeightUnits = metrics.XHeight > 0 ? metrics.XHeight : unitsPerEm * 0.5f;
    }

    /// <summary>A number no other font of this process has: the key a <see cref="GlyphAtlas" /> keeps the font's glyphs under.</summary>
    public long Id { get; }

    /// <summary>The family name from the font's name table ("Roboto"), or "Unnamed font".</summary>
    public string FamilyName { get; }

    /// <summary>The font's design units per em (the unit of <see cref="GetGlyphOutline" />).</summary>
    public float UnitsPerEm { get; }

    /// <summary>How many glyphs the font holds (glyph ids run from 0, the <c>.notdef</c> glyph, to one less).</summary>
    public int GlyphCount { get; }

    /// <summary>
    /// Reads a font from the bytes of a TrueType (.ttf) or OpenType (.otf) file - for a font collection (.ttc), its
    /// first face. The bytes are copied. A variable font is used at its default instance.
    /// </summary>
    /// <param name="bytes">The font file's bytes.</param>
    /// <returns>The font.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bytes" /> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="bytes" /> is empty.</exception>
    /// <exception cref="InvalidDataException">The bytes are not a font file, or the font holds no glyphs (the message says what to pass instead).</exception>
    public static Font FromBytes(byte[] bytes) => FromCollection(bytes, 0);

    /// <summary>
    /// Reads face <paramref name="index" /> (0 = the first) of a font collection, or face 0 of a single font file. The
    /// same rules and messages as <see cref="FromBytes" />; a face the file does not hold is refused.
    /// </summary>
    /// <param name="bytes">The font file's bytes.</param>
    /// <param name="index">The face.</param>
    /// <returns>The font.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bytes" /> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="bytes" /> is empty.</exception>
    /// <exception cref="InvalidDataException">The bytes are not a font file, the face is not there, or it holds no glyphs.</exception>
    public static Font FromCollection(byte[] bytes, int index)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length == 0) throw new ArgumentException("The data could not be read as a font: it is empty. Pass the bytes of a TrueType or OpenType font file.", nameof(bytes));
        byte[] copy = (byte[])bytes.Clone();
        byte[] face = SfntReader.ExtractFace(copy, index);
        if (face == null)
        {
            throw new InvalidDataException(index == 0
                ? "The data could not be read as a font: pass the bytes of a TrueType or OpenType font file, as it was stored."
                : "The data could not be read as face " + index + " of a font: pass the bytes of a TrueType or OpenType font file, and the number of a face the collection holds (0 for the first).");
        }

        ImagingFontFamily family;
        ImagingFont probe;
        try
        {
            using MemoryStream stream = new MemoryStream(face, false);
            family = new ImagingFontCollection().Add(stream, CultureInfo.InvariantCulture);
            probe = family.CreateFont(12f);
            _ = probe.FontMetrics.UnitsPerEm;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new InvalidDataException("The data could not be read as a font: pass the bytes of a TrueType or OpenType font file, as it was stored.", exception);
        }

        float unitsPerEm = Math.Max((int)probe.FontMetrics.UnitsPerEm, 1);
        ImagingFont unitsFont = family.CreateFont(unitsPerEm);
        int glyphCount = CountGlyphs(unitsFont);
        if (glyphCount == 0) throw new InvalidDataException("The data could not be read as a font: it holds no glyphs. Pass the bytes of a TrueType or OpenType font file.");
        CharacterMap map = SfntReader.IsWebFont(face) ? null : SfntReader.ReadCharacterMap(face);
        return new Font(family, map, glyphCount, unitsPerEm, unitsFont);
    }

    /// <summary>Reads a font from a stream holding a font file (read to its end; the stream is not closed). See <see cref="FromBytes" />.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The font.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream" /> is null.</exception>
    /// <exception cref="ArgumentException">The stream is empty.</exception>
    /// <exception cref="InvalidDataException">The bytes are not a font file.</exception>
    public static Font FromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using MemoryStream copy = new MemoryStream();
        stream.CopyTo(copy);
        return FromBytes(copy.ToArray());
    }

    /// <summary>
    /// Reads a font from the bytes of a font file the application ships (its own file, never a system font lookup).
    /// See <see cref="FromBytes" />.
    /// </summary>
    /// <param name="path">The font file's path.</param>
    /// <returns>The font.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path" /> is null.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a font file.</exception>
    public static Font FromFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!File.Exists(path)) throw new FileNotFoundException("The font file does not exist.", path);
        return FromBytes(File.ReadAllBytes(path));
    }

    /// <summary>The vertical metrics at an em size in pixels (a size that is not a positive number gives zeros).</summary>
    /// <param name="size">The em size in pixels.</param>
    /// <returns>The metrics.</returns>
    public FontMetrics GetMetrics(float size)
    {
        float valid = float.IsFinite(size) && size > 0f ? size : 0f;
        float scale = valid / UnitsPerEm;
        float ascent = ascentUnits * scale;
        float descent = descentUnits * scale;
        float gap = lineGapUnits * scale;
        return new FontMetrics(valid, ascent, descent, gap, ascent + descent + gap, capHeightUnits * scale, xHeightUnits * scale);
    }

    /// <summary>The glyph the font's character map gives a character, or null when the font lacks it (shaping then uses glyph 0, <c>.notdef</c>).</summary>
    /// <param name="character">The character.</param>
    /// <returns>The glyph id, or null.</returns>
    public int? GlyphForChar(Rune character)
    {
        int glyph = Lookup(character.Value);
        return glyph > 0 && glyph < GlyphCount ? glyph : null;
    }

    /// <summary>The glyph the font's character map gives a character, or null (a surrogate half is never in a font).</summary>
    /// <param name="character">The character.</param>
    /// <returns>The glyph id, or null.</returns>
    public int? GlyphForChar(char character) => Rune.TryCreate(character, out Rune rune) ? GlyphForChar(rune) : null;

    /// <summary>True when the font's character map holds the character.</summary>
    /// <param name="character">The character.</param>
    /// <returns>True when the font has it.</returns>
    public bool HasChar(Rune character) => GlyphForChar(character).HasValue;

    /// <summary>True when the font's character map holds the character.</summary>
    /// <param name="character">The character.</param>
    /// <returns>True when the font has it.</returns>
    public bool HasChar(char character) => GlyphForChar(character).HasValue;

    /// <summary>
    /// The characters of <paramref name="text" /> the font lacks, in text order, without shaping it (line breaks and
    /// other control characters are not reported, nor are default-ignorable ones) - to check a string before showing it.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>The missing characters (empty when the font has them all).</returns>
    public IReadOnlyList<MissingCharacter> MissingCharacters(string text)
    {
        List<MissingCharacter> missing = new List<MissingCharacter>();
        if (string.IsNullOrEmpty(text)) return missing;
        for (int index = 0; index < text.Length;)
        {
            Rune rune = RuneAt(text, index, out int length);
            if (!Rune.IsControl(rune) && !TextCharacters.IsDefaultIgnorable(rune.Value) && !HasChar(rune)) missing.Add(new MissingCharacter(index, rune));
            index += length;
        }

        return missing;
    }

    /// <summary>A glyph's own advance width at an em size, in pixels (without shaping: no kerning); 0 for a glyph the font does not hold.</summary>
    /// <param name="glyphId">The glyph.</param>
    /// <param name="size">The em size in pixels.</param>
    /// <returns>The advance in pixels.</returns>
    public float GlyphAdvance(int glyphId, float size) => AdvanceUnits(glyphId) * size / UnitsPerEm;

    /// <summary>
    /// The outline of a glyph in FONT UNITS (y up; the origin is the glyph's origin on the baseline), unhinted. A glyph
    /// the font does not hold, a glyph without ink (a space) and a glyph that cannot be read give an empty outline.
    /// Glyph 0 is the font's <c>.notdef</c> glyph (a box in many fonts; nothing in some). Outlines are kept once read.
    /// </summary>
    /// <param name="glyphId">The glyph.</param>
    /// <returns>The outline.</returns>
    public GlyphOutline GetGlyphOutline(int glyphId)
    {
        if (glyphId < 0 || glyphId >= GlyphCount) return GlyphOutline.Empty;
        return outlines.GetOrAdd(glyphId, ReadOutline);
    }

    /// <summary>The font's number and family name.</summary>
    /// <returns>For example <c>Font 3 'Roboto'</c>.</returns>
    public override string ToString() => "Font " + Id + " '" + FamilyName + "'";

    /// <summary>CodeBrix.Imaging's font of this face at an em size in pixels (72 DPI: one point is one pixel), kept per size.</summary>
    /// <param name="size">The em size.</param>
    /// <returns>The font.</returns>
    internal ImagingFont At(float size) => size == UnitsPerEm ? unitsFont : sizedFonts.GetOrAdd(size, s => family.CreateFont(s));

    /// <summary>A glyph's advance in font units (0 for a glyph the font does not hold).</summary>
    /// <param name="glyphId">The glyph.</param>
    /// <returns>The advance.</returns>
    internal float AdvanceUnits(int glyphId)
    {
        if (glyphId < 0 || glyphId >= GlyphCount || !unitsFont.TryGetGlyphMetrics((ushort)glyphId, out ImagingGlyphMetrics metrics)) return 0f;
        return metrics.AdvanceWidth;
    }

    /// <summary>The advance a missing character takes, font units: the <c>.notdef</c> glyph's own when it is above 0, else the space's, else half an em.</summary>
    /// <returns>The advance.</returns>
    internal float MissingAdvanceUnits()
    {
        float notdef = AdvanceUnits(0);
        if (notdef > 0f) return notdef;
        int? space = GlyphForChar(' ');
        if (space.HasValue)
        {
            float advance = AdvanceUnits(space.Value);
            if (advance > 0f) return advance;
        }

        return UnitsPerEm * 0.5f;
    }

    /// <summary>The code point at a UTF-16 index (a lone surrogate reads as U+FFFD) and how many chars it takes.</summary>
    /// <param name="text">The text.</param>
    /// <param name="index">The index.</param>
    /// <param name="length">1 or 2.</param>
    /// <returns>The character.</returns>
    internal static Rune RuneAt(string text, int index, out int length)
    {
        if (Rune.DecodeFromUtf16(text.AsSpan(index), out Rune rune, out length) != System.Buffers.OperationStatus.Done)
        {
            length = Math.Max(length, 1);
            return Rune.ReplacementChar;
        }

        return rune;
    }

    private int Lookup(int codePoint)
    {
        if (characterMap != null) return characterMap.Lookup(codePoint);
        return shapedLookups.GetOrAdd(codePoint, ShapedLookup);
    }

    /// <summary>The glyph of one character as CodeBrix.Imaging's layout picks it (for a font whose tables this library cannot read directly, a WOFF font).</summary>
    private int ShapedLookup(int codePoint)
    {
        if (!Rune.IsValid(codePoint)) return 0;
        CodeBrix.Imaging.Fonts.TextOptions options = new CodeBrix.Imaging.Fonts.TextOptions(unitsFont)
        {
            Dpi = 72f,
            KerningMode = CodeBrix.Imaging.Fonts.KerningMode.None,
            ColorFontSupport = CodeBrix.Imaging.Fonts.ColorFontSupport.None,
        };
        IReadOnlyList<CodeBrix.Imaging.Fonts.ShapedGlyph> glyphs = CodeBrix.Imaging.Fonts.TextShaper.ShapeText(new Rune(codePoint).ToString(), options);
        return glyphs.Count == 1 && !glyphs[0].IsNotDef ? glyphs[0].GlyphId : 0;
    }

    private GlyphOutline ReadOutline(int glyphId)
    {
        OutlineRecorder recorder = new OutlineRecorder();
        if (!unitsFont.RenderGlyphOutline((ushort)glyphId, recorder, Vector2.Zero, 72f)) return GlyphOutline.Empty;
        return GlyphOutline.FromCommands(recorder.Commands);
    }

    private static int CountGlyphs(ImagingFont font)
    {
        if (!font.TryGetGlyphMetrics(0, out _)) return 0;
        int low = 0;
        int high = ushort.MaxValue;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (font.TryGetGlyphMetrics((ushort)middle, out _)) low = middle;
            else high = middle - 1;
        }

        return low + 1;
    }
}
