// Licensed to the Apache Software Foundation (ASF) under one or more
// contributor license agreements.  See the NOTICE file distributed with
// this work for additional information regarding copyright ownership.
// The ASF licenses this file to You under the Apache License, Version 2.0
// (the "License"); you may not use this file except in compliance with
// the License.  You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Buffers.Binary;

namespace Fop.Render.Pdf;

/// <summary>
/// The metrics of one TrueType or OpenType face, read from its tables: the advance widths
/// (<c>hmtx</c>), the character map (<c>cmap</c> formats 4 and 12) and the vertical metrics
/// (<c>OS/2</c>, else <c>hhea</c>). All values are in font units, exactly as the file holds them.
/// </summary>
internal sealed class FontFace
{
    private readonly ushort[] advances;
    private readonly Segment[] segments;
    private readonly Group[] groups;
    private readonly int symbolBase;

    private readonly record struct Segment(int Start, int End, int Delta, ushort[]? Glyphs);

    private readonly record struct Group(uint Start, uint End, uint FirstGlyph);

    private FontFace(byte[] data)
    {
        Data = data;
        ReadOnlySpan<byte> font = data;
        int directory = U32(font, 0) == 0x74746366 /* ttcf */ ? checked((int)U32(font, 12)) : 0;

        ReadOnlySpan<byte> head = Table(font, directory, "head"u8);
        ReadOnlySpan<byte> hhea = Table(font, directory, "hhea"u8);
        ReadOnlySpan<byte> os2 = Table(font, directory, "OS/2"u8);
        ReadOnlySpan<byte> hmtx = Table(font, directory, "hmtx"u8);
        ReadOnlySpan<byte> cmap = Table(font, directory, "cmap"u8);

        UnitsPerEm = U16(head, 18);
        advances = new ushort[U16(hhea, 34)];
        if (UnitsPerEm == 0 || advances.Length == 0)
        {
            throw new InvalidDataException("The font has no em size or no advance widths.");
        }

        for (int i = 0; i < advances.Length; i++)
        {
            advances[i] = U16(hmtx, i * 4);
        }

        (Ascent, Descent) = VerticalMetrics(hhea, os2);
        int capHeight = os2.Length >= 90 && U16(os2, 0) >= 2 ? S16(os2, 88) : 0;
        CapHeight = capHeight > 0 ? capHeight : Ascent;

        (int bmp, int full, int encodingRecord, IsSymbolic) = PickSubtables(cmap);
        segments = bmp >= 0 ? ReadSegments(cmap[bmp..]) : [];
        groups = full >= 0 ? ReadGroups(cmap[full..]) : [];
        if (segments.Length == 0 && groups.Length == 0)
        {
            throw new InvalidDataException("The font has no character map for Unicode or Windows symbols.");
        }

        symbolBase = IsSymbolic && os2.Length >= 66 ? U16(os2, 64) & 0xFF00 : 0;
        EmbeddableData = IsSymbolic ? WithUnicodeEncoding(data, directory, encodingRecord) : data;
    }

    /// <summary>The font program.</summary>
    public byte[] Data { get; }

    /// <summary>
    /// The program to embed: <see cref="Data"/> itself, or for a symbol font a copy whose character map is
    /// labelled Unicode instead of Symbol, since X-Ray.Pdf finds glyphs through a Unicode map only. The
    /// characters of that map are the font's private-use codes, which <see cref="ToFontText"/> yields.
    /// </summary>
    public byte[] EmbeddableData { get; }

    /// <summary>Whether the font only has a Windows symbol character map (Wingdings and the like).</summary>
    public bool IsSymbolic { get; }

    /// <summary>Font units per em.</summary>
    public int UnitsPerEm { get; }

    /// <summary>The ascent above the baseline, positive.</summary>
    public int Ascent { get; }

    /// <summary>The descent below the baseline, positive.</summary>
    public int Descent { get; }

    /// <summary>The height of capitals; the ascent when the font states none, as FOP does.</summary>
    public int CapHeight { get; }

    /// <summary>The advance width of glyph 0, which stands for a character the font does not have.</summary>
    public int MissingGlyphWidth => advances[0];

    /// <summary>
    /// Reads a face.
    /// </summary>
    /// <exception cref="InvalidDataException">The data is not a usable TrueType or OpenType font.</exception>
    public static FontFace Read(byte[] data, string name)
    {
        try
        {
            return new FontFace(data);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException or InvalidDataException)
        {
            throw new InvalidDataException($"The font '{name}' cannot be read: {e.Message}", e);
        }
    }

    /// <summary>The width of the text in font units. A character without a glyph counts as wide as the font's glyph 0.</summary>
    public int MeasureWidth(ReadOnlySpan<char> text)
    {
        int width = 0;
        for (int i = 0; i < text.Length; i++)
        {
            int glyph;
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                glyph = GlyphIndex(char.ConvertToUtf32(text[i], text[i + 1]));
                i++;
            }
            else
            {
                glyph = GlyphIndex(text[i]);
            }

            width += advances[Math.Min(glyph, advances.Length - 1)];
        }

        return width;
    }

    /// <summary>The glyph of a character (a lone surrogate is passed as itself), or 0 when the font has none.</summary>
    public int GlyphIndex(int codePoint)
    {
        if (codePoint <= 0xFFFF && segments.Length > 0)
        {
            int character = codePoint | symbolBase;
            foreach (Segment segment in segments)
            {
                if (character > segment.End)
                {
                    continue;
                }

                if (character < segment.Start)
                {
                    return 0;
                }

                if (segment.Glyphs is null)
                {
                    return (character + segment.Delta) & 0xFFFF;
                }

                int glyph = segment.Glyphs[character - segment.Start];
                return glyph == 0 ? 0 : (glyph + segment.Delta) & 0xFFFF;
            }

            return 0;
        }

        foreach (Group group in groups)
        {
            if (codePoint <= group.End)
            {
                return codePoint < group.Start ? 0 : (int)((group.FirstGlyph + codePoint - group.Start) & 0xFFFF);
            }
        }

        return 0;
    }

    /// <summary>The text in the codes of the character map of <see cref="EmbeddableData"/>.</summary>
    public string ToFontText(string text)
        => symbolBase == 0 ? text : string.Create(text.Length, (text, symbolBase), static (span, state) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                span[i] = (char)(state.text[i] | state.symbolBase);
            }
        });

    // The typographic metrics when fsSelection says to use them (with the line gap counted as ascent),
    // else the Windows ones, else those of hhea.
    private static (int Ascent, int Descent) VerticalMetrics(ReadOnlySpan<byte> hhea, ReadOnlySpan<byte> os2)
    {
        if (os2.Length < 78)
        {
            return (S16(hhea, 4), Math.Abs(S16(hhea, 6)));
        }

        int ascender = S16(os2, 68), descender = S16(os2, 70), lineGap = S16(os2, 72);
        bool useTypographic = (U16(os2, 62) & 128) != 0;
        return useTypographic && (ascender != 0 || descender != 0 || lineGap != 0)
            ? (ascender + lineGap, Math.Abs(descender))
            : (U16(os2, 74), Math.Abs(S16(os2, 76)));
    }

    // The offsets of the format 4 subtable for the basic plane and the format 12 one for all of Unicode
    // (-1 when absent). A symbol map is used only when there is no Unicode one.
    private static (int Bmp, int Full, int EncodingRecord, bool Symbolic) PickSubtables(ReadOnlySpan<byte> cmap)
    {
        int bmp = -1, full = -1, symbol = -1, symbolRecord = -1, bmpRank = 0;
        int count = U16(cmap, 2);
        for (int i = 0; i < count; i++)
        {
            int record = 4 + (i * 8);
            int platform = U16(cmap, record), encoding = U16(cmap, record + 2);
            int offset = checked((int)U32(cmap, record + 4));
            int format = U16(cmap, offset);
            bool unicode = platform == 0 || (platform == 3 && encoding is 1 or 10);
            int rank = platform == 3 ? 2 : 1;
            if (unicode && format == 4 && rank > bmpRank)
            {
                (bmp, bmpRank) = (offset, rank);
            }
            else if (unicode && format == 12)
            {
                full = offset;
            }
            else if (platform == 3 && encoding == 0 && format == 4)
            {
                (symbol, symbolRecord) = (offset, record);
            }
        }

        return bmp < 0 && full < 0 && symbol >= 0 ? (symbol, -1, symbolRecord, true) : (bmp, full, -1, false);
    }

    private static Segment[] ReadSegments(ReadOnlySpan<byte> table)
    {
        int count = U16(table, 6) / 2;
        var result = new Segment[count];
        int ends = 14, starts = ends + (count * 2) + 2, deltas = starts + (count * 2), ranges = deltas + (count * 2);
        for (int i = 0; i < count; i++)
        {
            int start = U16(table, starts + (i * 2)), end = U16(table, ends + (i * 2));
            int range = U16(table, ranges + (i * 2));
            ushort[]? glyphs = null;
            if (range != 0 && range != 0xFFFF && end >= start)
            {
                glyphs = new ushort[end - start + 1];
                for (int c = 0; c < glyphs.Length; c++)
                {
                    int at = ranges + (i * 2) + range + (c * 2);
                    glyphs[c] = at + 2 <= table.Length ? U16(table, at) : (ushort)0;
                }
            }

            result[i] = new Segment(start, end, S16(table, deltas + (i * 2)), glyphs);
        }

        return result;
    }

    private static Group[] ReadGroups(ReadOnlySpan<byte> table)
    {
        var result = new Group[Math.Min(U32(table, 12), (uint)(table.Length - 16) / 12)];
        for (int i = 0; i < result.Length; i++)
        {
            int at = 16 + (i * 12);
            result[i] = new Group(U32(table, at), U32(table, at + 4), U32(table, at + 8));
        }

        return result;
    }

    // Changes the encoding id of the symbol map's record from 0 (Symbol) to 1 (Unicode).
    private static byte[] WithUnicodeEncoding(byte[] data, int directory, int encodingRecord)
    {
        var copy = (byte[])data.Clone();
        BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(TableRange(data, directory, "cmap"u8).Offset + encodingRecord + 2), 1);
        return copy;
    }

    private static ReadOnlySpan<byte> Table(ReadOnlySpan<byte> font, int directory, ReadOnlySpan<byte> tag)
    {
        (int offset, int length) = TableRange(font, directory, tag);
        return length == 0 ? [] : font.Slice(offset, Math.Min(length, font.Length - offset));
    }

    private static (int Offset, int Length) TableRange(ReadOnlySpan<byte> font, int directory, ReadOnlySpan<byte> tag)
    {
        int count = U16(font, directory + 4);
        for (int i = 0; i < count; i++)
        {
            int record = directory + 12 + (i * 16);
            if (font.Slice(record, 4).SequenceEqual(tag))
            {
                return (checked((int)U32(font, record + 8)), checked((int)U32(font, record + 12)));
            }
        }

        return (0, 0);
    }

    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);

    private static short S16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt16BigEndian(data[offset..]);

    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
}
