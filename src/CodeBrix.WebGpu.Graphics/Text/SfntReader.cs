using System;
using System.Collections.Generic;

namespace CodeBrix.WebGpu.Graphics.Text;

/// <summary>
/// The few things the text facility reads from a font file itself (the rest comes from CodeBrix.Imaging's font
/// stack): one face of a collection as a standalone font file, and the character map (code point to glyph id, the
/// font's own cmap without any shaping). Every read is bounds-checked; damaged data reads as "not there".
/// </summary>
internal static class SfntReader
{
    private const uint TrueTypeCollection = 0x74746366; // 'ttcf'
    private const uint Woff = 0x774F4646;               // 'wOFF'
    private const uint Woff2 = 0x774F4632;              // 'wOF2'

    /// <summary>True when the bytes start like a font collection (.ttc).</summary>
    /// <param name="bytes">The file's bytes.</param>
    /// <returns>True for a collection.</returns>
    public static bool IsCollection(byte[] bytes) => TryU32(bytes, 0, out uint tag) && tag == TrueTypeCollection;

    /// <summary>True when the bytes are a compressed web font (WOFF or WOFF2), whose tables this reader cannot see.</summary>
    /// <param name="bytes">The file's bytes.</param>
    /// <returns>True for WOFF / WOFF2.</returns>
    public static bool IsWebFont(byte[] bytes) => TryU32(bytes, 0, out uint tag) && (tag == Woff || tag == Woff2);

    /// <summary>
    /// Face <paramref name="index" /> of a collection rebuilt as a standalone font file (its table directory and the
    /// tables it names); the bytes themselves for a single font file and index 0; null when the face is not there.
    /// </summary>
    /// <param name="bytes">The file's bytes.</param>
    /// <param name="index">The face (0 = the first).</param>
    /// <returns>The face's font file, or null.</returns>
    public static byte[] ExtractFace(byte[] bytes, int index)
    {
        if (!IsCollection(bytes)) return index == 0 ? bytes : null;
        if (index < 0 || !TryU32(bytes, 8, out uint count) || index >= count) return null;
        if (!TryU32(bytes, 12 + (index * 4), out uint offset) || offset > int.MaxValue) return null;
        int start = (int)offset;
        if (!TryU16(bytes, start + 4, out ushort tables)) return null;
        int directory = 12 + (tables * 16);
        List<(uint Tag, uint Checksum, int Offset, int Length)> records = new List<(uint, uint, int, int)>(tables);
        int dataLength = 0;
        for (int table = 0; table < tables; table++)
        {
            int record = start + 12 + (table * 16);
            if (!TryU32(bytes, record, out uint tag) || !TryU32(bytes, record + 4, out uint checksum) || !TryU32(bytes, record + 8, out uint tableOffset) || !TryU32(bytes, record + 12, out uint length)) return null;
            if ((ulong)tableOffset + length > (ulong)bytes.Length) return null;
            records.Add((tag, checksum, (int)tableOffset, (int)length));
            dataLength += ((int)length + 3) & ~3;
        }

        byte[] face = new byte[directory + dataLength];
        Array.Copy(bytes, start, face, 0, 12);
        int cursor = directory;
        for (int table = 0; table < records.Count; table++)
        {
            (uint tag, uint checksum, int tableOffset, int length) = records[table];
            int record = 12 + (table * 16);
            PutU32(face, record, tag);
            PutU32(face, record + 4, checksum);
            PutU32(face, record + 8, (uint)cursor);
            PutU32(face, record + 12, (uint)length);
            Array.Copy(bytes, tableOffset, face, cursor, length);
            cursor += (length + 3) & ~3;
        }

        return face;
    }

    /// <summary>The character map of a (standalone, uncompressed) font file, or null when it has none this reader understands.</summary>
    /// <param name="bytes">The font file.</param>
    /// <returns>The map, or null.</returns>
    public static CharacterMap ReadCharacterMap(byte[] bytes)
    {
        if (!TryFindTable(bytes, 0x636D6170, out int cmap, out int cmapLength)) return null; // 'cmap'
        if (!TryU16(bytes, cmap + 2, out ushort subtables)) return null;
        int best = -1;
        int bestRank = int.MaxValue;
        bool symbol = false;
        for (int index = 0; index < subtables; index++)
        {
            int record = cmap + 4 + (index * 8);
            if (!TryU16(bytes, record, out ushort platform) || !TryU16(bytes, record + 2, out ushort encoding) || !TryU32(bytes, record + 4, out uint offset)) return null;
            if (offset >= (uint)cmapLength) continue;
            int at = cmap + (int)offset;
            if (!TryU16(bytes, at, out ushort format) || format is not (0 or 4 or 6 or 12 or 13)) continue;
            int rank = (platform, encoding) switch
            {
                (3, 10) => 0,
                (0, 6) or (0, 4) => 1,
                (3, 1) => 2,
                (0, _) => 3,
                (3, 0) => 4,
                _ => int.MaxValue,
            };
            if (rank < bestRank)
            {
                bestRank = rank;
                best = at;
                symbol = platform == 3 && encoding == 0;
            }
        }

        return best < 0 ? null : new CharacterMap(bytes, best, symbol);
    }

    private static bool TryFindTable(byte[] bytes, uint wanted, out int offset, out int length)
    {
        offset = 0;
        length = 0;
        if (!TryU16(bytes, 4, out ushort tables)) return false;
        for (int table = 0; table < tables; table++)
        {
            int record = 12 + (table * 16);
            if (!TryU32(bytes, record, out uint tag) || !TryU32(bytes, record + 8, out uint tableOffset) || !TryU32(bytes, record + 12, out uint tableLength)) return false;
            if (tag != wanted) continue;
            if ((ulong)tableOffset + tableLength > (ulong)bytes.Length) return false;
            offset = (int)tableOffset;
            length = (int)tableLength;
            return true;
        }

        return false;
    }

    internal static bool TryU16(byte[] bytes, int at, out ushort value)
    {
        value = 0;
        if (at < 0 || at + 2 > bytes.Length) return false;
        value = (ushort)((bytes[at] << 8) | bytes[at + 1]);
        return true;
    }

    internal static bool TryU32(byte[] bytes, int at, out uint value)
    {
        value = 0;
        if (at < 0 || at + 4 > bytes.Length) return false;
        value = ((uint)bytes[at] << 24) | ((uint)bytes[at + 1] << 16) | ((uint)bytes[at + 2] << 8) | bytes[at + 3];
        return true;
    }

    private static void PutU32(byte[] bytes, int at, uint value)
    {
        bytes[at] = (byte)(value >> 24);
        bytes[at + 1] = (byte)(value >> 16);
        bytes[at + 2] = (byte)(value >> 8);
        bytes[at + 3] = (byte)value;
    }
}

/// <summary>One character-map subtable of a font file (formats 0, 4, 6, 12 and 13): code point to glyph id, no shaping.</summary>
internal sealed class CharacterMap
{
    private readonly byte[] bytes;
    private readonly int at;
    private readonly bool symbol;

    /// <summary>A map over a subtable.</summary>
    /// <param name="bytes">The font file.</param>
    /// <param name="at">The subtable's offset.</param>
    /// <param name="symbol">True for a Windows symbol subtable (code points may sit at U+F000 + the byte).</param>
    public CharacterMap(byte[] bytes, int at, bool symbol)
    {
        this.bytes = bytes;
        this.at = at;
        this.symbol = symbol;
    }

    /// <summary>The glyph id of a code point, 0 when the map does not hold it.</summary>
    /// <param name="codePoint">The code point.</param>
    /// <returns>The glyph id, or 0.</returns>
    public int Lookup(int codePoint)
    {
        int glyph = LookupCore(codePoint);
        if (glyph == 0 && symbol && codePoint is >= 0 and <= 0xFF) glyph = LookupCore(0xF000 + codePoint);
        return glyph;
    }

    private int LookupCore(int codePoint)
    {
        if (codePoint < 0 || !SfntReader.TryU16(bytes, at, out ushort format)) return 0;
        switch (format)
        {
            case 0:
                return codePoint < 256 && at + 6 + codePoint < bytes.Length ? bytes[at + 6 + codePoint] : 0;
            case 4:
                return Format4(codePoint);
            case 6:
            {
                if (!SfntReader.TryU16(bytes, at + 6, out ushort first) || !SfntReader.TryU16(bytes, at + 8, out ushort count)) return 0;
                int index = codePoint - first;
                return index >= 0 && index < count && SfntReader.TryU16(bytes, at + 10 + (index * 2), out ushort glyph) ? glyph : 0;
            }

            case 12:
            case 13:
            {
                if (!SfntReader.TryU32(bytes, at + 12, out uint groups)) return 0;
                long low = 0;
                long high = (long)groups - 1;
                while (low <= high)
                {
                    long middle = (low + high) / 2;
                    int group = at + 16 + (int)(middle * 12);
                    if (!SfntReader.TryU32(bytes, group, out uint start) || !SfntReader.TryU32(bytes, group + 4, out uint end) || !SfntReader.TryU32(bytes, group + 8, out uint startGlyph)) return 0;
                    if ((uint)codePoint < start) high = middle - 1;
                    else if ((uint)codePoint > end) low = middle + 1;
                    else
                    {
                        long glyph = format == 12 ? startGlyph + ((uint)codePoint - start) : startGlyph;
                        return glyph is > 0 and <= ushort.MaxValue ? (int)glyph : 0;
                    }
                }

                return 0;
            }

            default:
                return 0;
        }
    }

    private int Format4(int codePoint)
    {
        if (codePoint > 0xFFFF || !SfntReader.TryU16(bytes, at + 6, out ushort segCountX2)) return 0;
        int segments = segCountX2 / 2;
        int ends = at + 14;
        int starts = ends + segCountX2 + 2;
        int deltas = starts + segCountX2;
        int rangeOffsets = deltas + segCountX2;
        int low = 0;
        int high = segments - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (!SfntReader.TryU16(bytes, ends + (middle * 2), out ushort end)) return 0;
            if (end < codePoint)
            {
                low = middle + 1;
                continue;
            }

            if (middle > 0 && SfntReader.TryU16(bytes, ends + ((middle - 1) * 2), out ushort previousEnd) && previousEnd >= codePoint)
            {
                high = middle - 1;
                continue;
            }

            if (!SfntReader.TryU16(bytes, starts + (middle * 2), out ushort start) || start > codePoint) return 0;
            if (!SfntReader.TryU16(bytes, deltas + (middle * 2), out ushort delta) || !SfntReader.TryU16(bytes, rangeOffsets + (middle * 2), out ushort rangeOffset)) return 0;
            if (rangeOffset == 0) return (codePoint + delta) & 0xFFFF;
            int glyphAt = rangeOffsets + (middle * 2) + rangeOffset + ((codePoint - start) * 2);
            if (!SfntReader.TryU16(bytes, glyphAt, out ushort glyph) || glyph == 0) return 0;
            return (glyph + delta) & 0xFFFF;
        }

        return 0;
    }
}
