using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WBFonts.Core.Fonts;

/// <summary>
/// Reads face metadata from TrueType, OpenType, collection and PostScript Type 1 files.
/// It only parses headers and tables; it never executes font programs.
/// </summary>
public static partial class FontReader
{
    public const long MaxFileBytes = 256L * 1024 * 1024;

    private static readonly HashSet<string> FontExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".ttf", ".otf", ".ttc", ".otc", ".pfb" };

    /// <summary>True when the extension is one the importer picks up from folders.</summary>
    public static bool HasFontExtension(string path) => FontExtensions.Contains(Path.GetExtension(path));

    /// <summary>Reads every face in a file. Throws <see cref="FontParseException"/> for non-fonts.</summary>
    public static IReadOnlyList<FontFaceInfo> ReadFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FontParseException("File not found.");
        if (info.Length < 12) throw new FontParseException("File is too small to be a font.");
        if (info.Length > MaxFileBytes) throw new FontParseException("File is too large.");
        byte[] data;
        try { data = File.ReadAllBytes(path); }
        catch (IOException ex) { throw new FontParseException("File could not be read: " + ex.Message); }
        catch (UnauthorizedAccessException ex) { throw new FontParseException("File could not be read: " + ex.Message); }
        return ReadBytes(data, path);
    }

    public static IReadOnlyList<FontFaceInfo> ReadBytes(byte[] data, string path)
    {
        if (data.Length < 12) throw new FontParseException("File is too small to be a font.");
        uint tag = BinaryPrimitives.ReadUInt32BigEndian(data);
        try
        {
            if (tag == 0x74746366) // 'ttcf'
            {
                uint count = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8));
                if (count == 0 || count > 1024) throw new FontParseException("Collection header is invalid.");
                var faces = new List<FontFaceInfo>((int)count);
                for (int i = 0; i < count; i++)
                {
                    uint offset = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12 + i * 4));
                    faces.Add(ReadSfnt(data, (int)offset, path, i, (int)count));
                }
                return faces;
            }
            if (tag is 0x00010000 or 0x4F54544F or 0x74727565) // 1.0, 'OTTO', 'true'
                return new[] { ReadSfnt(data, 0, path, 0, 1) };
            if (data[0] == 0x80 && data[1] == 0x01)
                return new[] { ReadType1(data, path) };
        }
        catch (ArgumentOutOfRangeException) { throw new FontParseException("Font tables are truncated."); }
        catch (IndexOutOfRangeException) { throw new FontParseException("Font tables are truncated."); }
        catch (OverflowException) { throw new FontParseException("Font tables are malformed."); }
        throw new FontParseException("Not a supported font file.");
    }

    // ---- sfnt ---------------------------------------------------------------

    private readonly record struct Table(int Offset, int Length);

    private static FontFaceInfo ReadSfnt(byte[] d, int start, string path, int faceIndex, int faceCount)
    {
        if (start < 0 || start + 12 > d.Length) throw new FontParseException("Font header is out of range.");
        uint version = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(start));
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(start + 4));
        if (numTables == 0 || numTables > 512) throw new FontParseException("Font table directory is invalid.");
        var tables = new SortedDictionary<string, Table>(StringComparer.Ordinal);
        for (int i = 0; i < numTables; i++)
        {
            int rec = start + 12 + i * 16;
            string name = Encoding.ASCII.GetString(d, rec, 4);
            long off = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(rec + 8));
            long len = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(rec + 12));
            if (off + len > d.Length) throw new FontParseException($"Table '{name}' runs past the end of the file.");
            tables[name] = new Table((int)off, (int)len);
        }
        if (!tables.ContainsKey("name")) throw new FontParseException("Font has no name table.");
        bool cff = tables.ContainsKey("CFF ") || tables.ContainsKey("CFF2");
        if (!cff && !tables.ContainsKey("glyf") && !tables.ContainsKey("CBDT") && !tables.ContainsKey("sbix")
            && !tables.ContainsKey("SVG ") && !tables.ContainsKey("bdat") && !tables.ContainsKey("EBDT"))
            throw new FontParseException("Font has no glyph outlines.");

        var names = ReadNames(d, tables["name"]);
        string Get(int id) => names.TryGetValue(id, out var s) ? s : "";

        int weight = 400, width = 5, fsType = -1;
        bool italic = false, symbol = false;
        string vendor = "";
        if (tables.TryGetValue("OS/2", out var os2) && os2.Length >= 64)
        {
            var s = d.AsSpan(os2.Offset, os2.Length);
            weight = BinaryPrimitives.ReadUInt16BigEndian(s[4..]);
            width = BinaryPrimitives.ReadUInt16BigEndian(s[6..]);
            fsType = BinaryPrimitives.ReadUInt16BigEndian(s[8..]);
            vendor = CleanAscii(Encoding.ASCII.GetString(d, os2.Offset + 58, 4));
            int fsSelection = BinaryPrimitives.ReadUInt16BigEndian(s[62..]);
            italic = (fsSelection & 0x201) != 0; // ITALIC or OBLIQUE
        }
        int unitsPerEm = 0;
        if (tables.TryGetValue("head", out var head) && head.Length >= 54)
        {
            unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(head.Offset + 18));
            int macStyle = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(head.Offset + 44));
            if (!tables.ContainsKey("OS/2")) { italic = (macStyle & 2) != 0; if ((macStyle & 1) != 0) weight = 700; }
        }
        bool mono = false;
        if (tables.TryGetValue("post", out var post) && post.Length >= 16)
        {
            mono = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(post.Offset + 12)) != 0;
            if (!italic) italic = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(post.Offset + 4)) != 0;
        }
        int glyphs = tables.TryGetValue("maxp", out var maxp) && maxp.Length >= 6
            ? BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(maxp.Offset + 4)) : 0;

        var ranges = tables.TryGetValue("cmap", out var cmap) ? ReadCmap(d, cmap, out symbol) : new List<(int, int)>();

        string family = FirstNonEmpty(Get(16), Get(1));
        string style = FirstNonEmpty(Get(17), Get(2), "Regular");
        string full = FirstNonEmpty(Get(4), (family + " " + style).Trim());
        string ps = SanitizePostScriptName(FirstNonEmpty(Get(6), full.Replace(" ", "")));
        if (family.Length == 0) family = FirstNonEmpty(full, ps, Path.GetFileNameWithoutExtension(path));
        if (ps.Length == 0) throw new FontParseException("Font has no usable name.");

        bool layout = tables.ContainsKey("GSUB") || tables.ContainsKey("GPOS");
        var format = cff ? FontFormat.OpenTypePS : layout || version == 0x4F54544F ? FontFormat.OpenTypeTT : FontFormat.TrueType;

        return new FontFaceInfo
        {
            FilePath = path,
            FaceIndex = faceIndex,
            FaceCount = faceCount,
            PostScriptName = ps,
            Family = family,
            Style = style,
            FullName = full,
            GdiFamily = FirstNonEmpty(Get(1), family),
            Version = CleanVersion(Get(5)),
            Foundry = FirstNonEmpty(Get(8), vendor),
            Designer = Get(9),
            Copyright = Get(0),
            Format = format,
            IsCollection = faceCount > 1,
            IsVariable = tables.ContainsKey("fvar"),
            IsItalic = italic,
            IsMonospace = mono,
            IsSymbol = symbol,
            IsColor = tables.ContainsKey("COLR") || tables.ContainsKey("SVG ") || tables.ContainsKey("CBDT") || tables.ContainsKey("sbix"),
            Weight = weight is >= 1 and <= 1000 ? weight : 400,
            Width = width is >= 1 and <= 9 ? width : 5,
            GlyphCount = glyphs,
            UnitsPerEm = unitsPerEm,
            EmbeddingFlags = fsType,
            Fingerprint = Fingerprint(d, tables),
            UnicodeRanges = ranges,
        };
    }

    /// <summary>
    /// Hashes the face's table contents in tag order. The head checksum adjustment and any digital
    /// signature are excluded so that re-signed or re-packaged copies of the same font still match.
    /// </summary>
    private static string Fingerprint(byte[] d, SortedDictionary<string, Table> tables)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> zero = stackalloc byte[4];
        foreach (var (tag, t) in tables)
        {
            if (tag == "DSIG") continue;
            sha.AppendData(Encoding.ASCII.GetBytes(tag));
            if (tag == "head" && t.Length >= 12)
            {
                sha.AppendData(d, t.Offset, 8);
                sha.AppendData(zero);
                sha.AppendData(d, t.Offset + 12, t.Length - 12);
            }
            else sha.AppendData(d, t.Offset, t.Length);
        }
        return Convert.ToHexString(sha.GetHashAndReset(), 0, 16).ToLowerInvariant();
    }

    /// <summary>The PostScript name (name ID 6) in a 'name' table on its own, as Windows' GetFontData returns it.</summary>
    internal static string? PostScriptNameFromNameTable(byte[] name) =>
        ReadNames(name, new Table(0, name.Length)).GetValueOrDefault(6);

    private static Dictionary<int, string> ReadNames(byte[] d, Table t)
    {
        var best = new Dictionary<int, (int Rank, string Value)>();
        var s = d.AsSpan(t.Offset, t.Length);
        if (s.Length < 6) return new();
        int count = BinaryPrimitives.ReadUInt16BigEndian(s[2..]);
        int storage = BinaryPrimitives.ReadUInt16BigEndian(s[4..]);
        for (int i = 0; i < count; i++)
        {
            int rec = 6 + i * 12;
            if (rec + 12 > s.Length) break;
            int platform = BinaryPrimitives.ReadUInt16BigEndian(s[rec..]);
            int encoding = BinaryPrimitives.ReadUInt16BigEndian(s[(rec + 2)..]);
            int language = BinaryPrimitives.ReadUInt16BigEndian(s[(rec + 4)..]);
            int nameId = BinaryPrimitives.ReadUInt16BigEndian(s[(rec + 6)..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(s[(rec + 8)..]);
            int offset = BinaryPrimitives.ReadUInt16BigEndian(s[(rec + 10)..]);
            if (nameId > 25 || length == 0 || storage + offset + length > s.Length) continue;
            // Prefer Windows English, then any Windows, then Unicode, then Mac English.
            int rank = platform switch
            {
                3 when language == 0x409 => 4,
                3 => 2,
                0 => 3,
                1 when language == 0 => 1,
                _ => 0,
            };
            if (rank == 0) continue;
            if (best.TryGetValue(nameId, out var cur) && cur.Rank >= rank) continue;
            var raw = s.Slice(storage + offset, length);
            string value = platform == 1 ? DecodeMacRoman(raw) : Encoding.BigEndianUnicode.GetString(raw);
            if (platform == 3 && encoding == 0 && value.All(c => c >= 0xF000)) // symbol encoding
                value = new string(value.Select(c => (char)(c - 0xF000)).ToArray());
            value = CleanText(value);
            if (value.Length > 0) best[nameId] = (rank, value);
        }
        return best.ToDictionary(kv => kv.Key, kv => kv.Value.Value);
    }

    private static List<(int, int)> ReadCmap(byte[] d, Table t, out bool symbol)
    {
        symbol = false;
        var result = new List<(int, int)>();
        var s = d.AsSpan(t.Offset, t.Length);
        if (s.Length < 4) return result;
        int count = BinaryPrimitives.ReadUInt16BigEndian(s[2..]);
        int bestOffset = -1, bestRank = 0;
        for (int i = 0; i < count; i++)
        {
            int rec = 4 + i * 8;
            if (rec + 8 > s.Length) break;
            int platform = BinaryPrimitives.ReadUInt16BigEndian(s[rec..]);
            int encoding = BinaryPrimitives.ReadUInt16BigEndian(s[(rec + 2)..]);
            long offset = BinaryPrimitives.ReadUInt32BigEndian(s[(rec + 4)..]);
            if (offset + 4 > s.Length) continue;
            int format = BinaryPrimitives.ReadUInt16BigEndian(s[(int)offset..]);
            int rank = (platform, encoding, format) switch
            {
                (3, 10, 12) => 6,
                (0, _, 12) => 5,
                (3, 1, 4) => 4,
                (0, _, 4) => 3,
                (3, 0, 4) => 2,
                _ => 0,
            };
            if (rank == 2) symbol = true;
            if (rank > bestRank) { bestRank = rank; bestOffset = (int)offset; }
        }
        if (bestOffset < 0) return result;
        if (bestRank > 2) symbol = false;
        var sub = s[bestOffset..];
        int fmt = BinaryPrimitives.ReadUInt16BigEndian(sub);
        if (fmt == 4 && sub.Length >= 14)
        {
            int segCount = BinaryPrimitives.ReadUInt16BigEndian(sub[6..]) / 2;
            int endBase = 14, startBase = 16 + segCount * 2;
            if (startBase + segCount * 2 > sub.Length) return result;
            for (int i = 0; i < segCount; i++)
            {
                int end = BinaryPrimitives.ReadUInt16BigEndian(sub[(endBase + i * 2)..]);
                int start = BinaryPrimitives.ReadUInt16BigEndian(sub[(startBase + i * 2)..]);
                if (start == 0xFFFF || end < start) continue;
                AddRange(result, start, end);
            }
        }
        else if (fmt == 12 && sub.Length >= 16)
        {
            long groups = BinaryPrimitives.ReadUInt32BigEndian(sub[12..]);
            for (long i = 0; i < groups; i++)
            {
                int rec = (int)(16 + i * 12);
                if (rec + 12 > sub.Length) break;
                long start = BinaryPrimitives.ReadUInt32BigEndian(sub[rec..]);
                long end = BinaryPrimitives.ReadUInt32BigEndian(sub[(rec + 4)..]);
                if (end < start || end > 0x10FFFF) continue;
                AddRange(result, (int)start, (int)end);
            }
        }
        return result;
    }

    private static void AddRange(List<(int Start, int End)> list, int start, int end)
    {
        if (list.Count > 0 && list[^1].End + 1 >= start && start >= list[^1].Start)
            list[^1] = (list[^1].Start, Math.Max(list[^1].End, end));
        else list.Add((start, end));
    }

    // ---- Type 1 -------------------------------------------------------------

    private static FontFaceInfo ReadType1(byte[] d, string path)
    {
        int asciiLength = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(2));
        if (asciiLength <= 0 || 6 + (long)asciiLength > d.Length) throw new FontParseException("Type 1 header is invalid.");
        string header = Encoding.Latin1.GetString(d, 6, Math.Min(asciiLength, 16 * 1024));
        string Find(Regex rx) { var m = rx.Match(header); return m.Success ? CleanText(m.Groups[1].Value) : ""; }
        string ps = SanitizePostScriptName(Find(Type1FontName()));
        if (ps.Length == 0) throw new FontParseException("Type 1 font has no FontName.");
        string family = FirstNonEmpty(Find(Type1FamilyName()), ps);
        string full = FirstNonEmpty(Find(Type1FullName()), ps);
        string weightName = Find(Type1Weight());
        string style = full.StartsWith(family, StringComparison.OrdinalIgnoreCase) && full.Length > family.Length
            ? full[family.Length..].Trim(' ', '-') : FirstNonEmpty(weightName, "Regular");
        if (style.Length == 0) style = "Regular";
        bool italic = double.TryParse(Find(Type1ItalicAngle()), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var angle) && angle != 0;
        string companion = Path.ChangeExtension(path, ".pfm");
        return new FontFaceInfo
        {
            FilePath = path,
            PostScriptName = ps,
            Family = family,
            Style = style,
            FullName = full,
            GdiFamily = family,
            Version = Find(Type1Version()),
            Copyright = Find(Type1Notice()),
            Format = FontFormat.PostScriptType1,
            IsItalic = italic,
            IsMonospace = header.Contains("/isFixedPitch true", StringComparison.Ordinal),
            Weight = WeightFromName(weightName),
            Fingerprint = Convert.ToHexString(SHA256.HashData(d), 0, 16).ToLowerInvariant(),
            CompanionPath = File.Exists(companion) ? companion : null,
        };
    }

    [GeneratedRegex(@"/FontName\s*/([^\s/\[\]{}()<>%]+)")] private static partial Regex Type1FontName();
    [GeneratedRegex(@"/FamilyName\s*\(([^)]*)\)")] private static partial Regex Type1FamilyName();
    [GeneratedRegex(@"/FullName\s*\(([^)]*)\)")] private static partial Regex Type1FullName();
    [GeneratedRegex(@"/Weight\s*\(([^)]*)\)")] private static partial Regex Type1Weight();
    [GeneratedRegex(@"/version\s*\(([^)]*)\)")] private static partial Regex Type1Version();
    [GeneratedRegex(@"/Notice\s*\(([^)]*)\)")] private static partial Regex Type1Notice();
    [GeneratedRegex(@"/ItalicAngle\s+(-?[\d.]+)")] private static partial Regex Type1ItalicAngle();

    // ---- helpers ------------------------------------------------------------

    internal static int WeightFromName(string name)
    {
        string n = name.ToLowerInvariant().Replace(" ", "").Replace("-", "");
        if (n.Contains("thin") || n.Contains("hairline")) return 100;
        if (n.Contains("extralight") || n.Contains("ultralight")) return 200;
        if (n.Contains("semibold") || n.Contains("demibold") || n == "demi") return 600;
        if (n.Contains("extrabold") || n.Contains("ultrabold")) return 800;
        if (n.Contains("black") || n.Contains("heavy")) return 900;
        if (n.Contains("light")) return 300;
        if (n.Contains("medium")) return 500;
        if (n.Contains("bold")) return 700;
        return 400;
    }

    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

    private static string CleanText(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value) if (!char.IsControl(c)) sb.Append(c);
        return sb.ToString().Trim();
    }

    private static string CleanAscii(string value) => new string(value.Where(c => c is > ' ' and < (char)127).ToArray());

    private static string SanitizePostScriptName(string value) =>
        new string(value.Where(c => c is > ' ' and < (char)127 && "[](){}<>/%".IndexOf(c) < 0).ToArray());

    private static string CleanVersion(string value)
    {
        string v = value.Trim();
        if (v.StartsWith("Version ", StringComparison.OrdinalIgnoreCase)) v = v[8..];
        int semi = v.IndexOf(';');
        if (semi > 0) v = v[..semi];
        return v.Trim();
    }

    /// <summary>Mac OS Roman code points 0x80–0xFF, sixteen per row.</summary>
    internal static readonly string MacRomanHigh =
        "ÄÅÇÉÑÖÜáàâäãåçéè" + "êëíìîïñóòôöõúùûü" + "†°¢£§•¶ß®©™´¨≠ÆØ" + "∞±≤≥¥µ∂∑∏π∫ªºΩæø" +
        "¿¡¬√ƒ≈∆«»… ÀÃÕŒœ" + "–—“”‘’÷◊ÿŸ⁄€‹›ﬁﬂ" + "‡·‚„‰ÂÊÁËÈÍÎÏÌÓÔ" + "ÒÚÛÙıˆ˜¯˘˙˚¸˝˛ˇ";

    private static string DecodeMacRoman(ReadOnlySpan<byte> raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (byte b in raw) sb.Append(b < 0x80 ? (char)b : MacRomanHigh[b - 0x80]);
        return sb.ToString();
    }
}
