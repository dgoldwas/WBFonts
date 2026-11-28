using System.Text.RegularExpressions;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace WBFonts.Core.Fonts;

/// <summary>What a conversion produced: the OpenType file's bytes and the names it carries.</summary>
public sealed record ConvertedFont(byte[] Data, string PostScriptName, string Family, string Style, int GlyphCount, int KerningPairs);

/// <summary>
/// Converts a PostScript Type 1 font (.pfb/.pfa, with its .afm and/or .pfm beside it) to an OpenType font with CFF
/// outlines (.otf). Outlines, advance widths, the encoding, kerning, and the names and style linking Windows used for the
/// Type 1 font carry over. Stem hints do not; modern rasterizers render unhinted CFF well.
/// </summary>
public static class Type1Converter
{
    public static ConvertedFont Convert(string pfbPath)
    {
        var font = Type1Font.Read(pfbPath);
        string? afm = Companion(pfbPath, ".afm");
        string? pfm = Companion(pfbPath, ".pfm");
        return Convert(font, afm is null ? null : Afm.Read(afm), pfm is null ? null : Pfm.Read(pfm));
    }

    /// <summary>A file beside the font with the same name and the given extension, in any letter case.</summary>
    public static string? Companion(string path, string extension)
    {
        string dir = Path.GetDirectoryName(path) ?? ".";
        string stem = Path.GetFileNameWithoutExtension(path);
        if (!Directory.Exists(dir)) return null;
        return Directory.EnumerateFiles(dir, stem + ".*")
            .FirstOrDefault(f => string.Equals(Path.GetExtension(f), extension, StringComparison.OrdinalIgnoreCase)
                                 && string.Equals(Path.GetFileNameWithoutExtension(f), stem, StringComparison.OrdinalIgnoreCase));
    }

    public static ConvertedFont Convert(Type1Font font, Afm? afm, Pfm? pfm)
    {
        int upm = Math.Abs(font.FontMatrix[0]) > 1e-9 ? (int)Math.Round(1 / font.FontMatrix[0]) : 1000;
        if (upm is < 16 or > 16384) upm = 1000;

        // Glyphs and their outlines, .notdef first.
        var names = font.GlyphOrder;
        var outlines = names.Select(font.GetOutline).ToList();
        var gid = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < names.Count; i++) gid[names[i]] = i;

        // Character map: by glyph name for text fonts; by code (U+F0xx) for symbol fonts whose names mean nothing.
        var cmap = new SortedDictionary<int, int>();
        foreach (var (name, i) in gid) if (GlyphNames.ToUnicode(name) is int u and <= 0xFFFF && !cmap.ContainsKey(u)) cmap[u] = i;
        int encoded = font.Encoding.Count(n => n is not null && gid.ContainsKey(n));
        bool symbol = pfm?.CharSet == 2 || cmap.Count(kv => kv.Key >= 0x41) < Math.Max(4, encoded / 3);
        if (symbol)
        {
            cmap.Clear();
            for (int code = 0; code < 256; code++)
                if (font.Encoding[code] is { } n && gid.TryGetValue(n, out int g)) cmap[0xF000 + code] = g;
            if (gid.TryGetValue("space", out int sp)) cmap.TryAdd(0x20, sp);
        }

        // Names. The typographic family and style come from the AFM or the font itself; the style is what the full name
        // adds to the family. A full name that adds nothing (or only "Italic") is the family's regular weight, whatever
        // the font's Weight entry says ("Medium", "Roman" and "Book" are common).
        string ps = font.FontName.Length > 0 ? font.FontName : (afm?.FontName ?? "Untitled");
        string typoFamily = FirstNonEmpty(afm?.FamilyName, font.FamilyName, ps);
        string fullName = FirstNonEmpty(afm?.FullName, font.FullName, ps);
        string weightName = FirstNonEmpty(afm?.Weight, font.Weight, "Regular");
        bool italic = (pfm?.Italic ?? false) || font.ItalicAngle != 0 || (afm?.ItalicAngle ?? 0) != 0;
        int weightClass = WeightClass(weightName, pfm?.Weight);
        string typoStyle = fullName.StartsWith(typoFamily, StringComparison.OrdinalIgnoreCase)
            ? fullName[typoFamily.Length..].Trim(' ', '-') : "";
        if (typoStyle.Length == 0) typoStyle = italic ? "Italic" : "Regular";
        if (typoStyle is "Regular" or "Italic" or "Roman" or "Oblique") weightClass = 400;
        // Windows names follow the usual rule: Regular, Italic, Bold and Bold Italic share the family name and are told
        // apart by the style (Bold with the bold flags set); any other weight is a family of its own ("Badhouse Light",
        // Regular). Copying the PFM's grouping instead gave fonts like "Badhouse Bold" / Regular at weight 700, which
        // matched an old Type 1 copy as closely as itself. The PostScript name, which documents refer to, never changes.
        string weightPart = Regex.Replace(typoStyle, @"\b(Italic|Oblique)\b", "", RegexOptions.IgnoreCase).Trim();
        if (weightPart.Equals("Roman", StringComparison.OrdinalIgnoreCase)) weightPart = "";
        bool bold = weightPart.Equals("Bold", StringComparison.OrdinalIgnoreCase);
        bool ribbi = weightPart.Length == 0 || bold || weightPart.Equals("Regular", StringComparison.OrdinalIgnoreCase);
        string winFamily = ribbi ? typoFamily : $"{typoFamily} {weightPart}";
        string winStyle = (bold, italic) switch { (true, true) => "Bold Italic", (true, false) => "Bold", (false, true) => "Italic", _ => "Regular" };
        if (bold && weightClass < 700) weightClass = 700;
        string version = NormaliseVersion(FirstNonEmpty(afm?.Version, font.Version, "1.000"));

        // Metrics.
        var bounds = outlines.Select(Bounds).ToList();
        var inked = bounds.Where(b => b.HasValue).Select(b => b!.Value).ToList();
        double xMin = inked.Count > 0 ? inked.Min(b => b.XMin) : 0, yMin = inked.Count > 0 ? inked.Min(b => b.YMin) : 0;
        double xMax = inked.Count > 0 ? inked.Max(b => b.XMax) : 0, yMax = inked.Count > 0 ? inked.Max(b => b.YMax) : 0;
        int ascender = (int)Math.Round(afm?.Ascender ?? (font.FontBBox[3] != 0 ? font.FontBBox[3] : yMax));
        int descender = (int)Math.Round(afm?.Descender ?? (font.FontBBox[1] != 0 ? font.FontBBox[1] : yMin));
        int winAscent = Math.Max((int)Math.Ceiling(yMax), pfm?.Ascent ?? 0);
        int winDescent = Math.Max((int)Math.Ceiling(-yMin), pfm is { PixHeight: > 0 } p ? p.PixHeight - p.Ascent : 0);
        winAscent = Math.Max(winAscent, ascender);
        winDescent = Math.Max(winDescent, -descender);
        int lineGap = Math.Max(0, (int)Math.Round(upm * 1.2) - (ascender - descender));

        // Kerning: the AFM's pairs by glyph name, or the PFM's by Windows code.
        var kerning = new Dictionary<(int, int), int>();
        if (afm is not null)
            foreach (var (a, b, v) in afm.Kerning)
                if (gid.TryGetValue(a, out int ga) && gid.TryGetValue(b, out int gb) && v != 0) kerning[(ga, gb)] = v;
        if (kerning.Count == 0 && pfm is not null)
            foreach (var (a, b, v) in pfm.Kerning)
            {
                int ua = symbol ? 0xF000 + a : GlyphNames.FromWinAnsi(a), ub = symbol ? 0xF000 + b : GlyphNames.FromWinAnsi(b);
                if (cmap.TryGetValue(ua, out int ga) && cmap.TryGetValue(ub, out int gb) && v != 0) kerning[(ga, gb)] = v;
            }

        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["CFF "] = Cff.Build(font, ps, fullName, typoFamily, weightName, outlines, names, (xMin, yMin, xMax, yMax)),
            ["cmap"] = Cmap(cmap, symbol),
            ["hmtx"] = Hmtx(outlines, bounds),
            ["maxp"] = Maxp(names.Count),
            ["post"] = Post(font, afm),
            ["name"] = Name(font, ps, winFamily, winStyle, typoFamily, typoStyle, fullName, version),
        };
        tables["hhea"] = Hhea(outlines, bounds, winAscent, winDescent, font.ItalicAngle);
        tables["OS/2"] = Os2(outlines, cmap, symbol, weightClass, bold, italic, ascender, descender, lineGap, winAscent, winDescent,
            afm, font, kerning.Count > 0);
        tables["head"] = Head(upm, version, (xMin, yMin, xMax, yMax), bold, italic);
        if (kerning.Count > 0)
        {
            tables["GPOS"] = Gpos(kerning);
            tables["kern"] = Kern(kerning);
        }
        return new ConvertedFont(Sfnt(tables), ps, winFamily, winStyle, names.Count, kerning.Count);
    }

    private static string FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";

    private static int WeightClass(string weight, int? pfmWeight)
    {
        string w = weight.ToLowerInvariant().Replace(" ", "").Replace("-", "");
        int? fromName = w switch
        {
            _ when w.Contains("thin") || w.Contains("hairline") => 100,
            _ when w.Contains("extralight") || w.Contains("ultralight") => 200,
            _ when w.Contains("light") => 300,
            _ when w.Contains("semibold") || w.Contains("demibold") || w == "demi" => 600,
            _ when w.Contains("extrabold") || w.Contains("ultrabold") || w.Contains("heavy") => 800,
            _ when w.Contains("black") || w.Contains("ultra") => 900,
            _ when w.Contains("bold") => 700,
            _ when w.Contains("medium") => 500,
            _ when w.Contains("book") || w.Contains("regular") || w.Contains("roman") || w.Contains("normal") || w.Contains("plain") => 400,
            _ => null,
        };
        return fromName ?? (pfmWeight is int p and >= 100 and <= 900 ? p : 400);
    }

    /// <summary>Type 1 versions look like "001.002"; OpenType's name table says "Version 1.002".</summary>
    private static string NormaliseVersion(string v)
    {
        var m = System.Text.RegularExpressions.Regex.Match(v, @"(\d+)\.(\d+)");
        return m.Success ? $"{int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)}.{m.Groups[2].Value.PadRight(3, '0')[..3]}" : "1.000";
    }

    // ---- glyph bounds (exact, including curve extremes) ----------------------------

    public readonly record struct Box(double XMin, double YMin, double XMax, double YMax);

    public static Box? Bounds(Outline o)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        void Add(Pt p) { x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y); x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y); }
        foreach (var (start, segs) in o.Contours)
        {
            Add(start);
            var cur = start;
            foreach (var s in segs)
            {
                Add(s.To);
                if (s.Curve) foreach (double t in Extremes(cur.X, s.C1.X, s.C2.X, s.To.X).Concat(Extremes(cur.Y, s.C1.Y, s.C2.Y, s.To.Y))) Add(Point(cur, s, t));
                cur = s.To;
            }
        }
        return x0 == double.MaxValue ? null : new Box(x0, y0, x1, y1);
    }

    private static Pt Point(Pt p0, Segment s, double t)
    {
        double u = 1 - t;
        return new Pt(u * u * u * p0.X + 3 * u * u * t * s.C1.X + 3 * u * t * t * s.C2.X + t * t * t * s.To.X,
                      u * u * u * p0.Y + 3 * u * u * t * s.C1.Y + 3 * u * t * t * s.C2.Y + t * t * t * s.To.Y);
    }

    private static IEnumerable<double> Extremes(double p0, double p1, double p2, double p3)
    {
        double a = -p0 + 3 * p1 - 3 * p2 + p3, b = 2 * (p0 - 2 * p1 + p2), c = p1 - p0;
        if (Math.Abs(a) < 1e-12)
        {
            if (Math.Abs(b) > 1e-12 && -c / b is > 0 and < 1 and var t) yield return t;
            yield break;
        }
        double disc = b * b - 4 * a * c;
        if (disc < 0) yield break;
        double r = Math.Sqrt(disc);
        foreach (double t in new[] { (-b + r) / (2 * a), (-b - r) / (2 * a) }) if (t is > 0 and < 1) yield return t;
    }

    // ---- sfnt tables ---------------------------------------------------------------------

    private sealed class Buf
    {
        private readonly MemoryStream _s = new();
        public int Length => (int)_s.Length;
        public Buf U8(int v) { _s.WriteByte((byte)v); return this; }
        public Buf U16(int v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)v); _s.Write(b); return this; }
        public Buf I16(int v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(b, (short)Math.Clamp(v, short.MinValue, short.MaxValue)); _s.Write(b); return this; }
        public Buf U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); _s.Write(b); return this; }
        public Buf I64(long v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(b, v); _s.Write(b); return this; }
        public Buf Fixed(double v) => U32((uint)(int)Math.Round(v * 65536));
        public Buf Bytes(byte[] b) { _s.Write(b); return this; }
        public Buf Tag(string t) => Bytes(Encoding.ASCII.GetBytes(t.PadRight(4)[..4]));
        public byte[] ToArray() => _s.ToArray();
    }

    private static byte[] Head(int upm, string version, (double, double, double, double) box, bool bold, bool italic)
    {
        long now = (long)(DateTime.UtcNow - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        var (x0, y0, x1, y1) = box;
        return new Buf().Fixed(1).Fixed(double.Parse(version, CultureInfo.InvariantCulture)).U32(0).U32(0x5F0F3CF5)
            .U16(0x0003).U16(upm).I64(now).I64(now)
            .I16((int)Math.Floor(x0)).I16((int)Math.Floor(y0)).I16((int)Math.Ceiling(x1)).I16((int)Math.Ceiling(y1))
            .U16((bold ? 1 : 0) | (italic ? 2 : 0)).U16(3).I16(2).I16(0).I16(0).ToArray();
    }

    private static byte[] Hhea(List<Outline> o, List<Box?> b, int ascent, int descent, double italicAngle)
    {
        int advMax = (int)Math.Round(o.Max(g => g.Width));
        var inked = Enumerable.Range(0, o.Count).Where(i => b[i].HasValue).ToList();
        int minLsb = inked.Count > 0 ? inked.Min(i => (int)Math.Floor(b[i]!.Value.XMin)) : 0;
        int minRsb = inked.Count > 0 ? inked.Min(i => (int)Math.Round(o[i].Width - b[i]!.Value.XMax)) : 0;
        int maxExtent = inked.Count > 0 ? inked.Max(i => (int)Math.Ceiling(b[i]!.Value.XMax)) : 0;
        int rise = 1, run = 0;
        if (Math.Abs(italicAngle) > 0.01) { rise = 1000; run = (int)Math.Round(1000 * Math.Tan(-italicAngle * Math.PI / 180)); }
        return new Buf().Fixed(1).I16(ascent).I16(-descent).I16(0).U16(advMax).I16(minLsb).I16(minRsb).I16(maxExtent)
            .I16(rise).I16(run).I16(0).I16(0).I16(0).I16(0).I16(0).I16(0).U16(o.Count).ToArray();
    }

    private static byte[] Hmtx(List<Outline> o, List<Box?> b)
    {
        var buf = new Buf();
        for (int i = 0; i < o.Count; i++) buf.U16((int)Math.Round(o[i].Width)).I16(b[i] is { } box ? (int)Math.Floor(box.XMin) : 0);
        return buf.ToArray();
    }

    private static byte[] Maxp(int count) => new Buf().U32(0x00005000).U16(count).ToArray();

    private static byte[] Post(Type1Font f, Afm? afm) => new Buf().Fixed(3).Fixed(f.ItalicAngle)
        .I16((int)Math.Round(afm?.UnderlinePosition ?? f.UnderlinePosition)).I16((int)Math.Round(afm?.UnderlineThickness ?? f.UnderlineThickness))
        .U32(f.IsFixedPitch ? 1u : 0u).U32(0).U32(0).U32(0).U32(0).ToArray();

    private static byte[] Name(Type1Font f, string ps, string family, string style, string typoFamily, string typoStyle, string full, string version)
    {
        var records = new List<(int Id, string Text)>
        {
            (0, f.Notice), (1, family), (2, style), (3, $"{version};{ps};WBFonts conversion"), (4, full),
            (5, $"Version {version}"), (6, ps),
        };
        if (!string.Equals(typoFamily, family, StringComparison.Ordinal) || !string.Equals(typoStyle, style, StringComparison.Ordinal))
        {
            records.Add((16, typoFamily));
            records.Add((17, typoStyle));
        }
        records = records.Where(r => r.Text.Length > 0).OrderBy(r => r.Id).ToList();
        var strings = new Buf();
        var head = new Buf().U16(0).U16(records.Count).U16(6 + 12 * records.Count);
        foreach (var (id, text) in records)
        {
            byte[] bytes = Encoding.BigEndianUnicode.GetBytes(text);
            head.U16(3).U16(1).U16(0x409).U16(id).U16(bytes.Length).U16(strings.Length);
            strings.Bytes(bytes);
        }
        return head.Bytes(strings.ToArray()).ToArray();
    }

    private static byte[] Cmap(SortedDictionary<int, int> map, bool symbol)
    {
        // Format 4: runs where both the code and the glyph id go up by one share a delta; others get a segment each.
        var segments = new List<(int Start, int End, int Delta)>();
        foreach (var (code, glyph) in map)
        {
            if (segments.Count > 0 && segments[^1].End == code - 1 && code + segments[^1].Delta == glyph)
                segments[^1] = (segments[^1].Start, code, segments[^1].Delta);
            else segments.Add((code, code, glyph - code));
        }
        segments.Add((0xFFFF, 0xFFFF, 1));
        int n = segments.Count;
        int searchRange = 2 * (1 << (int)Math.Floor(Math.Log2(n)));
        var sub = new Buf().U16(4).U16(0).U16(0).U16(n * 2).U16(searchRange).U16((int)Math.Log2(searchRange / 2)).U16(n * 2 - searchRange);
        foreach (var s in segments) sub.U16(s.End);
        sub.U16(0);
        foreach (var s in segments) sub.U16(s.Start);
        foreach (var s in segments) sub.U16((s.Delta + 65536) % 65536);
        foreach (var _ in segments) sub.U16(0);
        byte[] body = sub.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(2), (ushort)body.Length);
        return new Buf().U16(0).U16(1).U16(3).U16(symbol ? 0 : 1).U32(12).Bytes(body).ToArray();
    }

    private static byte[] Os2(List<Outline> o, SortedDictionary<int, int> cmap, bool symbol, int weightClass, bool bold, bool italic,
        int ascender, int descender, int lineGap, int winAscent, int winDescent, Afm? afm, Type1Font f, bool kerned)
    {
        var widths = o.Select(g => g.Width).Where(w => w > 0).ToList();
        int avg = widths.Count > 0 ? (int)Math.Round(widths.Average()) : 0;
        uint r1 = 0, cp1 = 0;
        foreach (int c in cmap.Keys)
        {
            if (c < 0x80) r1 |= 1u << 0;
            else if (c < 0x100) r1 |= 1u << 1;
            else if (c < 0x180) r1 |= 1u << 2;
            else if (c is >= 0x2000 and < 0x2070) r1 |= 1u << 31;
        }
        if (symbol) cp1 = 1u << 31;
        else
        {
            cp1 = 1u << 0; // Latin 1
            if (cmap.Keys.Any(c => c is 0x0141 or 0x0142 or 0x0150 or 0x0151 or 0x010C or 0x0159)) cp1 |= 1u << 1; // Latin 2
        }
        int fsSelection = (italic ? 0x01 : 0) | (bold ? 0x20 : 0);
        if (!italic && !bold) fsSelection |= 0x40;
        int first = cmap.Count > 0 ? Math.Min(cmap.Keys.Min(), 0xFFFF) : 0x20, last = cmap.Count > 0 ? Math.Min(cmap.Keys.Max(), 0xFFFF) : 0x20;
        int under = (int)Math.Round(afm?.UnderlineThickness ?? f.UnderlineThickness);
        int xHeight = (int)Math.Round(afm?.XHeight ?? 0), capHeight = (int)Math.Round(afm?.CapHeight ?? 0);
        return new Buf().U16(4).I16(avg).U16(weightClass).U16(5).U16(0)
            .I16(650).I16(600).I16(0).I16(75).I16(650).I16(600).I16(0).I16(350)
            .I16(under).I16(xHeight > 0 ? xHeight / 2 + under : 250).I16(0)
            .Bytes(new byte[10])
            .U32(r1).U32(0).U32(0).U32(0).Tag("    ").U16(fsSelection).U16(first).U16(last)
            .I16(ascender).I16(descender).I16(lineGap).U16(winAscent).U16(winDescent)
            .U32(cp1).U32(0).I16(xHeight).I16(capHeight).U16(0).U16(32).U16(kerned ? 2 : 0).ToArray();
    }

    private static byte[] Kern(Dictionary<(int, int), int> pairs)
    {
        var sorted = pairs.OrderBy(p => p.Key.Item1).ThenBy(p => p.Key.Item2).Take(10920).ToList(); // one subtable holds up to 64 KB
        int n = sorted.Count;
        int sr = (1 << (int)Math.Floor(Math.Log2(Math.Max(1, n)))) * 6;
        var b = new Buf().U16(0).U16(1).U16(0).U16(14 + 6 * n).U16(1).U16(n).U16(sr).U16((int)Math.Log2(sr / 6)).U16(n * 6 - sr);
        foreach (var ((l, r), v) in sorted) b.U16(l).U16(r).I16(v);
        return b.ToArray();
    }

    /// <summary>A GPOS table with one 'kern' lookup of glyph pairs (PairPos format 1), split into subtables under 64 KB.</summary>
    private static byte[] Gpos(Dictionary<(int, int), int> pairs)
    {
        var byFirst = pairs.GroupBy(p => p.Key.Item1).OrderBy(g => g.Key)
            .Select(g => (First: g.Key, Seconds: g.OrderBy(p => p.Key.Item2).Select(p => (p.Key.Item2, p.Value)).ToList())).ToList();
        var subtables = new List<byte[]>();
        var chunk = new List<(int First, List<(int, int)> Seconds)>();
        int size = 0;
        void Flush()
        {
            if (chunk.Count == 0) return;
            subtables.Add(PairPos(chunk));
            chunk = new List<(int, List<(int, int)>)>();
            size = 0;
        }
        foreach (var g in byFirst)
        {
            int add = 2 + 2 + 2 + 4 * g.Seconds.Count;
            if (size + add > 60000) Flush();
            chunk.Add((g.First, g.Seconds));
            size += add;
        }
        Flush();

        // Lookup: type 2, flags 0, offsets to its subtables.
        var lookup = new Buf().U16(2).U16(0).U16(subtables.Count);
        int offset = 6 + 2 * subtables.Count;
        foreach (var s in subtables) { lookup.U16(offset); offset += s.Length; }
        foreach (var s in subtables) lookup.Bytes(s);
        byte[] lookupBytes = lookup.ToArray();
        byte[] lookupList = new Buf().U16(1).U16(4).Bytes(lookupBytes).ToArray();
        byte[] featureList = new Buf().U16(1).Tag("kern").U16(8).U16(0).U16(1).U16(0).ToArray();
        // Scripts: DFLT and latn, each with a default language system using feature 0.
        byte[] langSys = new Buf().U16(0).U16(0xFFFF).U16(1).U16(0).ToArray();
        byte[] script = new Buf().U16(4).U16(0).Bytes(langSys).ToArray();
        var scriptList = new Buf().U16(2).Tag("DFLT").U16(14).Tag("latn").U16(14 + script.Length).Bytes(script).Bytes(script).ToArray();
        int scriptOff = 10, featureOff = scriptOff + scriptList.Length, lookupOff = featureOff + featureList.Length;
        return new Buf().U16(1).U16(0).U16(scriptOff).U16(featureOff).U16(lookupOff).Bytes(scriptList).Bytes(featureList).Bytes(lookupList).ToArray();
    }

    private static byte[] PairPos(List<(int First, List<(int, int)> Seconds)> chunk)
    {
        var sets = chunk.Select(c =>
        {
            var b = new Buf().U16(c.Seconds.Count);
            foreach (var (second, value) in c.Seconds) b.U16(second).I16(value);
            return b.ToArray();
        }).ToList();
        int headerSize = 10 + 2 * sets.Count;
        var coverage = new Buf().U16(1).U16(chunk.Count);
        foreach (var c in chunk) coverage.U16(c.First);
        byte[] cov = coverage.ToArray();
        var b = new Buf().U16(1).U16(headerSize).U16(0x0004).U16(0).U16(sets.Count);
        int off = headerSize + cov.Length;
        foreach (var s in sets) { b.U16(off); off += s.Length; }
        b.Bytes(cov);
        foreach (var s in sets) b.Bytes(s);
        return b.ToArray();
    }

    /// <summary>Assembles the tables into an OpenType file, with checksums and head.checkSumAdjustment.</summary>
    private static byte[] Sfnt(SortedDictionary<string, byte[]> tables)
    {
        int n = tables.Count;
        int searchRange = (1 << (int)Math.Floor(Math.Log2(n))) * 16;
        var dir = new Buf().Tag("OTTO").U16(n).U16(searchRange).U16((int)Math.Log2(searchRange / 16)).U16(n * 16 - searchRange);
        int offset = 12 + 16 * n;
        var body = new Buf();
        int headAt = 0;
        foreach (var (tag, data) in tables)
        {
            if (tag == "head") headAt = offset;
            dir.Tag(tag).U32(Checksum(data)).U32((uint)offset).U32((uint)data.Length);
            body.Bytes(data);
            int pad = (4 - data.Length % 4) % 4;
            for (int i = 0; i < pad; i++) body.U8(0);
            offset += data.Length + pad;
        }
        byte[] file = dir.Bytes(body.ToArray()).ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(headAt + 8), 0xB1B0AFBA - Checksum(file));
        return file;
    }

    private static uint Checksum(byte[] d)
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

/// <summary>The parts of an Adobe Font Metrics file the conversion uses.</summary>
public sealed class Afm
{
    public string? FontName, FullName, FamilyName, Weight, Version;
    public double? ItalicAngle, UnderlinePosition, UnderlineThickness, CapHeight, XHeight, Ascender, Descender;
    public List<(string, string, int)> Kerning { get; } = new();

    public static Afm Read(string path)
    {
        var afm = new Afm();
        foreach (string raw in File.ReadLines(path, Encoding.Latin1))
        {
            string line = raw.Trim();
            int sp = line.IndexOf(' ');
            if (sp < 0) continue;
            string key = line[..sp], value = line[(sp + 1)..].Trim();
            double? Num() => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
            switch (key)
            {
                case "FontName": afm.FontName = value; break;
                case "FullName": afm.FullName = value; break;
                case "FamilyName": afm.FamilyName = value; break;
                case "Weight": afm.Weight = value; break;
                case "Version": afm.Version = value; break;
                case "ItalicAngle": afm.ItalicAngle = Num(); break;
                case "UnderlinePosition": afm.UnderlinePosition = Num(); break;
                case "UnderlineThickness": afm.UnderlineThickness = Num(); break;
                case "CapHeight": afm.CapHeight = Num(); break;
                case "XHeight": afm.XHeight = Num(); break;
                case "Ascender": afm.Ascender = Num(); break;
                case "Descender": afm.Descender = Num(); break;
                case "KPX":
                {
                    var p = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length >= 3 && double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var k))
                        afm.Kerning.Add((p[0], p[1], (int)Math.Round(k)));
                    break;
                }
            }
        }
        return afm;
    }
}

/// <summary>The parts of a Windows Printer Font Metrics file the conversion uses: the names and style flags Windows grouped the font by, and kerning.</summary>
public sealed class Pfm
{
    public string FaceName = "";
    public int Weight, Ascent, PixHeight, CharSet;
    public bool Italic;
    public List<(int, int, int)> Kerning { get; } = new();

    public static Pfm Read(string path)
    {
        byte[] d = File.ReadAllBytes(path);
        if (d.Length < 117) throw new FontParseException("The .pfm file is too short.");
        var pfm = new Pfm
        {
            Ascent = BitConverter.ToInt16(d, 74),
            Italic = d[80] != 0,
            Weight = BitConverter.ToUInt16(d, 83),
            CharSet = d[85],
            PixHeight = BitConverter.ToInt16(d, 88),
        };
        int face = BitConverter.ToInt32(d, 105);
        if (face > 0 && face < d.Length)
        {
            int end = Array.IndexOf(d, (byte)0, face);
            pfm.FaceName = Encoding.Latin1.GetString(d, face, (end < 0 ? d.Length : end) - face).Trim();
        }
        if (d.Length >= 117 + 30)
        {
            int kernAt = BitConverter.ToInt32(d, 117 + 14);
            if (kernAt > 0 && kernAt + 2 <= d.Length)
            {
                int count = BitConverter.ToUInt16(d, kernAt);
                for (int i = 0; i < count && kernAt + 2 + i * 4 + 4 <= d.Length; i++)
                {
                    int at = kernAt + 2 + i * 4;
                    pfm.Kerning.Add((d[at], d[at + 1], BitConverter.ToInt16(d, at + 2)));
                }
            }
        }
        return pfm;
    }
}
