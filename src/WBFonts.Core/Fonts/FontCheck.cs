using System.Buffers.Binary;

namespace WBFonts.Core.Fonts;

/// <summary>How much a problem found in a font file matters.</summary>
public enum CheckSeverity { Info, Warning, Error }

public sealed record FontCheckProblem(CheckSeverity Severity, string Text);

/// <summary>
/// Looks inside a TrueType or OpenType file (or collection) for damage that <see cref="FontReader"/> lets through, because
/// it only needs the names: tables that run past the end, required tables missing, checksums that don't match, glyph
/// tables that disagree with each other, and no Windows names or character map (Windows won't list or type with it).
/// </summary>
public static class FontCheck
{
    private static readonly string[] Required = { "cmap", "head", "hhea", "hmtx", "maxp", "name", "post" };

    public static IReadOnlyList<FontCheckProblem> Check(byte[] d)
    {
        var problems = new List<FontCheckProblem>();
        if (d.Length < 12) { problems.Add(new(CheckSeverity.Error, "The file is too small to be a font.")); return problems; }
        uint tag = BinaryPrimitives.ReadUInt32BigEndian(d);
        try
        {
            if (tag == 0x74746366) // 'ttcf'
            {
                int count = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(8));
                if (count <= 0 || count > 1024 || 12 + count * 4 > d.Length) { problems.Add(new(CheckSeverity.Error, "The collection header is damaged.")); return problems; }
                for (int i = 0; i < count; i++)
                {
                    int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(12 + i * 4));
                    foreach (var p in CheckFace(d, offset)) problems.Add(p with { Text = $"Font {i + 1} of {count}: {p.Text}" });
                }
            }
            else if (tag is 0x00010000 or 0x4F54544F or 0x74727565) problems.AddRange(CheckFace(d, 0)); // 1.0, 'OTTO', 'true'
            else if (tag is 0x774F4646 or 0x774F4632) problems.Add(new(CheckSeverity.Warning, "This is a web font (WOFF). Windows can't install it; use the TrueType or OpenType file."));
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            problems.Add(new(CheckSeverity.Error, "The font's tables are damaged or cut short."));
        }
        // One message per kind is enough to say what's wrong.
        return problems.DistinctBy(p => p.Text).ToList();
    }

    private static IEnumerable<FontCheckProblem> CheckFace(byte[] d, int start)
    {
        if (start < 0 || start + 12 > d.Length) { yield return new(CheckSeverity.Error, "The font header is outside the file."); yield break; }
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(start + 4));
        if (numTables == 0 || numTables > 512 || start + 12 + numTables * 16 > d.Length) { yield return new(CheckSeverity.Error, "The table directory is damaged."); yield break; }
        var tables = new Dictionary<string, (int Offset, int Length, uint Sum)>(StringComparer.Ordinal);
        int badSums = 0;
        for (int i = 0; i < numTables; i++)
        {
            int rec = start + 12 + i * 16;
            string name = System.Text.Encoding.ASCII.GetString(d, rec, 4);
            uint sum = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(rec + 4));
            long off = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(rec + 8)), len = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(rec + 12));
            if (off + len > d.Length) { yield return new(CheckSeverity.Error, $"The '{name.Trim()}' table runs past the end of the file: the file is cut short."); continue; }
            if (!tables.TryAdd(name, ((int)off, (int)len, sum))) { yield return new(CheckSeverity.Warning, $"The '{name.Trim()}' table appears twice."); continue; }
            if (name != "head" && Checksum(d, (int)off, (int)len) != sum) badSums++;
        }
        if (badSums > 0)
            yield return new(CheckSeverity.Info, badSums == 1 ? "One table's checksum doesn't match: the file was edited without updating it. Usually harmless."
                : $"{badSums} tables' checksums don't match: the file was edited without updating them. Usually harmless.");

        foreach (string t in Required.Where(t => !tables.ContainsKey(t)))
            yield return new(CheckSeverity.Error, $"The required '{t}' table is missing.");
        if (!tables.ContainsKey("OS/2")) yield return new(CheckSeverity.Warning, "There is no 'OS/2' table; Windows and some apps may refuse the font.");
        bool cff = tables.ContainsKey("CFF ") || tables.ContainsKey("CFF2");
        bool glyf = tables.ContainsKey("glyf") && tables.ContainsKey("loca");
        if (!cff && !glyf && !tables.ContainsKey("CBDT") && !tables.ContainsKey("sbix") && !tables.ContainsKey("SVG "))
            yield return new(CheckSeverity.Error, "The font has no glyph outlines.");

        int numGlyphs = -1, locFormat = -1;
        if (tables.TryGetValue("head", out var head) && head.Length >= 54)
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(head.Offset + 12)) != 0x5F0F3CF5) yield return new(CheckSeverity.Error, "The 'head' table is damaged.");
            int upm = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(head.Offset + 18));
            if (upm < 16 || upm > 16384) yield return new(CheckSeverity.Error, $"The font's size grid ({upm} units per em) is out of range.");
            locFormat = BinaryPrimitives.ReadInt16BigEndian(d.AsSpan(head.Offset + 50));
        }
        if (tables.TryGetValue("maxp", out var maxp) && maxp.Length >= 6)
        {
            numGlyphs = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(maxp.Offset + 4));
            if (numGlyphs == 0) yield return new(CheckSeverity.Error, "The font says it has no glyphs.");
        }
        if (numGlyphs > 0 && tables.TryGetValue("hhea", out var hhea) && hhea.Length >= 36 && tables.TryGetValue("hmtx", out var hmtx))
        {
            int metrics = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(hhea.Offset + 34));
            if (metrics == 0 || metrics > numGlyphs) yield return new(CheckSeverity.Error, "The glyph widths ('hhea') don't match the number of glyphs.");
            else if (hmtx.Length < metrics * 4 + (numGlyphs - metrics) * 2) yield return new(CheckSeverity.Error, "The glyph widths table ('hmtx') is too short.");
        }
        if (glyf && numGlyphs > 0 && locFormat is 0 or 1)
        {
            var loca = tables["loca"];
            int size = locFormat == 0 ? 2 : 4;
            if (loca.Length < (numGlyphs + 1) * size) yield return new(CheckSeverity.Error, "The glyph index ('loca') is shorter than the number of glyphs.");
            else
            {
                long previous = 0, glyfLength = tables["glyf"].Length;
                bool bad = false;
                for (int g = 0; g <= numGlyphs && !bad; g++)
                {
                    long at = locFormat == 0 ? BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(loca.Offset + g * 2)) * 2L : BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(loca.Offset + g * 4));
                    if (at < previous || at > glyfLength) bad = true;
                    previous = at;
                }
                if (bad) yield return new(CheckSeverity.Error, "The glyph index ('loca') points outside the glyphs: some characters will draw wrongly or crash apps.");
            }
        }
        if (tables.TryGetValue("cmap", out var cmap) && cmap.Length >= 4)
        {
            int count = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(cmap.Offset + 2));
            bool windows = false;
            for (int i = 0; i < count && 4 + i * 8 + 8 <= cmap.Length; i++)
                if (BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(cmap.Offset + 4 + i * 8)) == 3) windows = true;
            if (!windows) yield return new(CheckSeverity.Warning, "There is no Windows character map: Windows apps may show boxes instead of letters.");
        }
        if (tables.TryGetValue("name", out var names) && names.Length >= 6)
        {
            int count = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(names.Offset + 2));
            bool windows = false;
            for (int i = 0; i < count && 6 + i * 12 + 12 <= names.Length; i++)
                if (BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(names.Offset + 6 + i * 12)) == 3) windows = true;
            if (!windows) yield return new(CheckSeverity.Warning, "There are no Windows names (a Mac-only font): Windows may not list it.");
        }
    }

    private static uint Checksum(byte[] d, int offset, int length)
    {
        uint sum = 0;
        int end = offset + length, i = offset;
        for (; i + 4 <= end; i += 4) sum += BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(i));
        if (i < end)
        {
            Span<byte> last = stackalloc byte[4];
            d.AsSpan(i, end - i).CopyTo(last);
            sum += BinaryPrimitives.ReadUInt32BigEndian(last);
        }
        return sum;
    }
}
