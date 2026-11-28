using System.Buffers.Binary;
using System.Text;

namespace WBFonts.Core.Fonts;

/// <summary>
/// A correction to one face, as it is written into the font file. Null leaves a value as the font has it.
/// Family and style are the typographic names (what WBFonts groups by); the Windows names follow from them.
/// </summary>
public sealed record FontEdit
{
    public string? Family { get; init; }
    public string? Style { get; init; }
    public int? Weight { get; init; }
    public int? Width { get; init; }
    public bool? Italic { get; init; }
    public string? Foundry { get; init; }
    /// <summary>Recorded in OS/2 sFamilyClass and PANOSE when <see cref="EmbedClassification"/> is set.</summary>
    public string? Classification { get; init; }
    public bool EmbedClassification { get; init; } = true;
    /// <summary>Gives the face a PostScript name made from its new family and style. Off by default: documents find fonts by it.</summary>
    public bool ChangePostScriptName { get; init; }

    public bool ChangesNames => Family is not null || Style is not null || Italic is not null || ChangePostScriptName;
    public bool IsEmpty => !ChangesNames && Weight is null && Width is null && Foundry is null && Classification is null;
}

/// <summary>
/// Rewrites the names and style values inside an OpenType or TrueType font, or one face of a collection: the 'name' table
/// (IDs 1, 2, 4, 16, 17 and optionally 6), OS/2 weight, width, selection flags and classification, and head.macStyle. Outlines,
/// metrics and layout tables are copied byte for byte. Table checksums and head.checkSumAdjustment are recomputed, and a
/// digital signature (DSIG), which the change would invalidate, is dropped. The result is read back before it is returned.
/// </summary>
public static class FontRewriter
{
    private const uint TtcTag = 0x74746366;

    public static byte[] Rewrite(byte[] file, int faceIndex, FontEdit edit) =>
        Rewrite(file, new Dictionary<int, FontEdit> { [faceIndex] = edit });

    public static byte[] Rewrite(byte[] file, IReadOnlyDictionary<int, FontEdit> edits)
    {
        var before = FontReader.ReadBytes(file, "font");
        if (before[0].Format == FontFormat.PostScriptType1)
            throw new NotSupportedException("PostScript Type 1 fonts can't be corrected. Convert it to OpenType first with Clean up PostScript fonts.");
        var sfnt = Parse(file);
        var expected = new Dictionary<int, FontNames>();
        foreach (var (index, edit) in edits)
        {
            if (index < 0 || index >= sfnt.Faces.Count) throw new ArgumentOutOfRangeException(nameof(edits), "The font file has no face " + index + ".");
            var info = before[index];
            var tables = sfnt.Faces[index].Tables;
            if (edit.ChangePostScriptName && tables.ContainsKey("CFF "))
                throw new NotSupportedException("The PostScript name of an OpenType PS font can't be changed here; its outlines carry the name too.");
            if (edit.ChangesNames)
            {
                var names = FontNaming.Derive(edit.Family ?? info.Family, edit.Style ?? info.Style, edit.Italic ?? info.IsItalic,
                    edit.ChangePostScriptName ? null : info.PostScriptName);
                tables["name"] = RewriteName(tables["name"], names, info.PostScriptName, edit.Foundry);
                expected[index] = names;
            }
            else if (edit.Foundry is not null) tables["name"] = RewriteName(tables["name"], null, info.PostScriptName, edit.Foundry);

            bool italic = edit.Italic ?? info.IsItalic;
            bool bold = expected.TryGetValue(index, out var n) ? n.Bold : (Selection(tables) & 0x20) != 0;
            int weight = edit.Weight ?? info.Weight, width = edit.Width ?? info.Width;
            if (tables.TryGetValue("OS/2", out var os2) && os2.Length >= 64)
            {
                os2 = tables["OS/2"] = (byte[])os2.Clone(); // a collection may share the table between faces
                BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(4), (ushort)Math.Clamp(weight, 1, 1000));
                BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(6), (ushort)Math.Clamp(width, 1, 9));
                int sel = BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(62));
                if (edit.ChangesNames || edit.Italic is not null)
                {
                    sel = italic ? sel | 0x01 : sel & ~0x201;
                    sel = bold ? sel | 0x20 : sel & ~0x20;
                    sel = !bold && !italic ? sel | 0x40 : sel & ~0x40;
                    sel &= ~0x100; // WWS: the family's naming has changed, so it no longer promises to be WWS-conformant
                }
                BinaryPrimitives.WriteUInt16BigEndian(os2.AsSpan(62), (ushort)sel);
                if (edit.EmbedClassification && edit.Classification is { } c) WriteClassification(os2, c);
            }
            if (tables.TryGetValue("head", out var head) && head.Length >= 54)
            {
                head = tables["head"] = (byte[])head.Clone();
                int mac = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(44));
                if (edit.ChangesNames || edit.Italic is not null)
                {
                    mac = bold ? mac | 1 : mac & ~1;
                    mac = italic ? mac | 2 : mac & ~2;
                }
                mac &= ~0x60;
                if (width < 5) mac |= 0x20;
                if (width > 5) mac |= 0x40;
                BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(44), (ushort)mac);
            }
        }
        foreach (var face in sfnt.Faces) face.Tables.Remove("DSIG");
        byte[] result = sfnt.IsCollection ? BuildCollection(sfnt) : Build(sfnt.Faces[0].Version, sfnt.Faces[0].Tables);

        // Read the result back: same faces, same glyphs, the names asked for.
        var after = FontReader.ReadBytes(result, "font");
        if (after.Count != before.Count) throw new FontParseException("The corrected font came out with a different number of faces.");
        for (int i = 0; i < after.Count; i++)
        {
            if (after[i].GlyphCount != before[i].GlyphCount) throw new FontParseException("The corrected font came out with different glyphs.");
            if (expected.TryGetValue(i, out var names)
                && (!after[i].Family.Equals(names.TypoFamily, StringComparison.Ordinal) || !after[i].Style.Equals(names.TypoStyle, StringComparison.Ordinal)
                    || !after[i].PostScriptName.Equals(names.PostScriptName, StringComparison.Ordinal)))
                throw new FontParseException("The corrected font's names didn't read back as written.");
        }
        return result;
    }

    private static int Selection(SortedDictionary<string, byte[]> tables) =>
        tables.TryGetValue("OS/2", out var os2) && os2.Length >= 64 ? BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(62)) : 0;

    // ---- name table ---------------------------------------------------------

    private sealed record NameRecord(int Platform, int Encoding, int Language, int NameId, byte[] Data);

    private static List<NameRecord> ReadNameRecords(byte[] t)
    {
        var list = new List<NameRecord>();
        if (t.Length < 6) return list;
        int count = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(2));
        int storage = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(4));
        for (int i = 0; i < count; i++)
        {
            int rec = 6 + i * 12;
            if (rec + 12 > t.Length) break;
            int length = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(rec + 8));
            int offset = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(rec + 10));
            if (storage + offset + length > t.Length) continue;
            int language = BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(rec + 4));
            if (language >= 0x8000) continue; // language-tag records (format 1); the table is written as format 0
            list.Add(new NameRecord(BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(rec)), BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(rec + 2)),
                language, BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(rec + 6)), t.AsSpan(storage + offset, length).ToArray()));
        }
        return list;
    }

    /// <summary>Names a font holds for an ID, in every language, for tests and the plan's warnings.</summary>
    internal static int LocalisedNameCount(byte[] nameTable, params int[] ids) =>
        ReadNameRecords(nameTable).Count(r => ids.Contains(r.NameId) && !(r.Platform == 3 && r.Language == 0x409) && !(r.Platform == 1 && r.Language == 0) && r.Platform != 0);

    private static byte[] RewriteName(byte[] table, FontNames? names, string oldPs, string? foundry)
    {
        var records = ReadNameRecords(table);
        // Where the names go: the platforms and encodings the font already uses for its family name, in English.
        var slots = records.Where(r => r.NameId is 1 or 16 && IsEnglish(r)).Select(r => (r.Platform, r.Encoding, r.Language)).Distinct().ToList();
        if (!slots.Any(s => s.Platform == 3)) slots.Add((3, 1, 0x409));

        var replace = new HashSet<int>();
        var values = new Dictionary<int, string>();
        if (names is not null)
        {
            replace.UnionWith(new[] { 1, 2, 4, 16, 17, 21, 22 });
            values[1] = names.Family;
            values[2] = names.Style;
            values[4] = names.FullName;
            if (!names.TypoFamily.Equals(names.Family, StringComparison.Ordinal)) values[16] = names.TypoFamily;
            if (!names.TypoStyle.Equals(names.Style, StringComparison.Ordinal)) values[17] = names.TypoStyle;
            if (!names.PostScriptName.Equals(oldPs, StringComparison.Ordinal))
            {
                replace.Add(6);
                values[6] = names.PostScriptName;
                // The unique ID usually contains the PostScript name.
                foreach (var r in records.Where(r => r.NameId == 3).ToList())
                {
                    string? text = Decode(r);
                    if (text is not null && text.Contains(oldPs, StringComparison.Ordinal) && Encode(r.Platform, text.Replace(oldPs, names.PostScriptName)) is { } data)
                        records[records.IndexOf(r)] = r with { Data = data };
                }
            }
        }
        if (foundry is not null) { replace.Add(8); if (foundry.Trim().Length > 0) values[8] = foundry.Trim(); }

        records.RemoveAll(r => replace.Contains(r.NameId));
        foreach (var (platform, encoding, language) in slots)
            foreach (var (id, text) in values)
                if (Encode(platform, text) is { } data) records.Add(new NameRecord(platform, encoding, language, id, data));

        records = records.OrderBy(r => r.Platform).ThenBy(r => r.Encoding).ThenBy(r => r.Language).ThenBy(r => r.NameId).ToList();
        int count = records.Count, storage = 6 + 12 * count;
        var head = new byte[storage];
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(2), (ushort)count);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(4), (ushort)storage);
        using var body = new MemoryStream();
        var shared = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            var r = records[i];
            string key = Convert.ToBase64String(r.Data);
            if (!shared.TryGetValue(key, out int offset)) { offset = (int)body.Length; body.Write(r.Data); shared[key] = offset; }
            int rec = 6 + i * 12;
            BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(rec), (ushort)r.Platform);
            BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(rec + 2), (ushort)r.Encoding);
            BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(rec + 4), (ushort)r.Language);
            BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(rec + 6), (ushort)r.NameId);
            BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(rec + 8), (ushort)r.Data.Length);
            BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(rec + 10), (ushort)offset);
        }
        if (storage + body.Length > 0xFFFF) throw new NotSupportedException("The font's name table would grow too large.");
        return head.Concat(body.ToArray()).ToArray();
    }

    private static bool IsEnglish(NameRecord r) => r.Platform == 0 || (r.Platform == 3 && r.Language == 0x409) || (r.Platform == 1 && r.Language == 0);

    private static string? Decode(NameRecord r) => r.Platform switch
    {
        0 or 3 => Encoding.BigEndianUnicode.GetString(r.Data),
        1 => new string(r.Data.Select(b => b < 0x80 ? (char)b : FontReader.MacRomanHigh[b - 0x80]).ToArray()),
        _ => null,
    };

    private static byte[]? Encode(int platform, string text)
    {
        if (platform is 0 or 3) return Encoding.BigEndianUnicode.GetBytes(text);
        if (platform != 1) return null;
        var bytes = new byte[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c < 0x80) { bytes[i] = (byte)c; continue; }
            int at = FontReader.MacRomanHigh.IndexOf(c);
            if (at < 0) return null;
            bytes[i] = (byte)(0x80 + at);
        }
        return bytes;
    }

    // ---- classification -----------------------------------------------------

    /// <summary>OS/2 sFamilyClass (class, subclass) and PANOSE family type for each WBFonts classification.</summary>
    private static void WriteClassification(byte[] os2, string classification)
    {
        int oldClass = os2[30], oldFamily = os2[32], oldSerif = os2[33];
        (int Class, int Sub, int Family, int Serif, int Proportion)? map = classification switch
        {
            "Sans serif" => (8, 0, 2, 11, -1),
            "Serif" => (oldClass is >= 1 and <= 5 or 7 ? oldClass : 1, -1, 2, oldSerif is >= 2 and <= 10 ? oldSerif : 2, -1),
            "Slab serif" => (5, 0, 2, 5, -1),
            "Script" => (10, 0, 3, -1, -1),
            "Handwriting" => (10, 8, 3, -1, -1),
            "Blackletter" => (9, 2, 4, -1, -1),
            "Display" => (9, 0, 4, -1, -1),
            "Symbol" => (12, 0, 5, -1, -1),
            "Monospaced" => (-1, -1, 2, -1, 9),
            _ => null,
        };
        if (map is not { } m) return;
        if (m.Class >= 0) { os2[30] = (byte)m.Class; if (m.Sub >= 0) os2[31] = (byte)m.Sub; else if (m.Class != oldClass) os2[31] = 0; }
        if (m.Family != oldFamily) Array.Clear(os2, 32, 10); // the other digits mean different things for another family type
        os2[32] = (byte)m.Family;
        if (m.Serif >= 0) os2[33] = (byte)m.Serif;
        if (m.Proportion >= 0) os2[35] = (byte)m.Proportion;
    }

    // ---- reading and writing sfnt containers --------------------------------

    internal sealed record SfntFace(uint Version, SortedDictionary<string, byte[]> Tables);
    internal sealed record SfntFile(bool IsCollection, List<SfntFace> Faces);

    internal static SfntFile Parse(byte[] d)
    {
        uint tag = BinaryPrimitives.ReadUInt32BigEndian(d);
        if (tag != TtcTag) return new SfntFile(false, new List<SfntFace> { ParseFace(d, 0, new Dictionary<(uint, uint), byte[]>()) });
        uint count = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(8));
        var shared = new Dictionary<(uint, uint), byte[]>();
        var faces = new List<SfntFace>();
        for (int i = 0; i < count; i++) faces.Add(ParseFace(d, (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(12 + i * 4)), shared));
        return new SfntFile(true, faces);
    }

    private static SfntFace ParseFace(byte[] d, int start, Dictionary<(uint, uint), byte[]> shared)
    {
        uint version = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(start));
        int n = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(start + 4));
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            int rec = start + 12 + i * 16;
            string name = Encoding.ASCII.GetString(d, rec, 4);
            uint off = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(rec + 8)), len = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(rec + 12));
            if (!shared.TryGetValue((off, len), out var data)) shared[(off, len)] = data = d.AsSpan((int)off, (int)len).ToArray();
            tables[name] = data;
        }
        return new SfntFace(version, tables);
    }

    private static byte[] Directory(uint version, SortedDictionary<string, byte[]> tables, Func<byte[], uint> offsetOf)
    {
        int n = tables.Count;
        int entry = 1 << (int)Math.Floor(Math.Log2(n));
        var dir = new byte[12 + 16 * n];
        BinaryPrimitives.WriteUInt32BigEndian(dir, version);
        BinaryPrimitives.WriteUInt16BigEndian(dir.AsSpan(4), (ushort)n);
        BinaryPrimitives.WriteUInt16BigEndian(dir.AsSpan(6), (ushort)(entry * 16));
        BinaryPrimitives.WriteUInt16BigEndian(dir.AsSpan(8), (ushort)Math.Log2(entry));
        BinaryPrimitives.WriteUInt16BigEndian(dir.AsSpan(10), (ushort)(n * 16 - entry * 16));
        int i = 0;
        foreach (var (tag, data) in tables)
        {
            int rec = 12 + 16 * i++;
            Encoding.ASCII.GetBytes(tag, dir.AsSpan(rec, 4));
            BinaryPrimitives.WriteUInt32BigEndian(dir.AsSpan(rec + 4), Checksum(tag == "head" ? HeadForChecksum(data) : data));
            BinaryPrimitives.WriteUInt32BigEndian(dir.AsSpan(rec + 8), offsetOf(data));
            BinaryPrimitives.WriteUInt32BigEndian(dir.AsSpan(rec + 12), (uint)data.Length);
        }
        return dir;
    }

    private static byte[] HeadForChecksum(byte[] head)
    {
        var copy = (byte[])head.Clone();
        if (copy.Length >= 12) Array.Clear(copy, 8, 4);
        return copy;
    }

    /// <summary>One font: the table directory, the tables padded to four bytes, and head.checkSumAdjustment.</summary>
    internal static byte[] Build(uint version, SortedDictionary<string, byte[]> tables)
    {
        if (tables.TryGetValue("head", out var head) && head.Length >= 12) { head = tables["head"] = (byte[])head.Clone(); Array.Clear(head, 8, 4); }
        var offsets = new Dictionary<byte[], uint>(ReferenceEqualityComparer.Instance);
        uint at = (uint)(12 + 16 * tables.Count);
        foreach (var data in tables.Values) { offsets[data] = at; at += (uint)Padded(data.Length); }
        var dir = Directory(version, tables, d => offsets[d]);
        var file = new byte[at];
        dir.CopyTo(file, 0);
        foreach (var data in tables.Values) data.CopyTo(file, offsets[data]);
        if (head is not null && head.Length >= 12)
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan((int)offsets[head] + 8), 0xB1B0AFBA - Checksum(file));
        return file;
    }

    /// <summary>A collection: the ttcf header, each face's directory, then each distinct table once, so shared tables stay shared.</summary>
    private static byte[] BuildCollection(SfntFile sfnt)
    {
        int count = sfnt.Faces.Count;
        int header = 12 + 4 * count;
        var dirOffsets = new List<int>();
        int at = header;
        foreach (var f in sfnt.Faces) { dirOffsets.Add(at); at += 12 + 16 * f.Tables.Count; }
        var offsets = new Dictionary<byte[], uint>(ReferenceEqualityComparer.Instance);
        var order = new List<byte[]>();
        at = Padded(at);
        foreach (var f in sfnt.Faces)
            foreach (var data in f.Tables.Values)
                if (!offsets.ContainsKey(data)) { offsets[data] = (uint)at; order.Add(data); at += Padded(data.Length); }
        var file = new byte[at];
        BinaryPrimitives.WriteUInt32BigEndian(file, TtcTag);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(8), (uint)count);
        for (int i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(12 + 4 * i), (uint)dirOffsets[i]);
            Directory(sfnt.Faces[i].Version, sfnt.Faces[i].Tables, d => offsets[d]).CopyTo(file, dirOffsets[i]);
        }
        foreach (var data in order) data.CopyTo(file, offsets[data]);
        return file;
    }

    private static int Padded(int length) => (length + 3) & ~3;

    internal static uint Checksum(byte[] d)
    {
        uint sum = 0;
        for (int i = 0; i < d.Length; i += 4)
        {
            uint v = 0;
            for (int k = 0; k < 4; k++) v = (v << 8) | (i + k < d.Length ? d[i + k] : 0u);
            sum += v;
        }
        return sum;
    }
}
