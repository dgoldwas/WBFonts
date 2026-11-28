using System.Buffers.Binary;
using System.Text;
using WBFonts.Core;
using WBFonts.Core.Activation;
using WBFonts.Core.Sources;

namespace WBFonts.Tests;

/// <summary>Builds small but structurally valid TrueType files so tests do not depend on installed fonts.</summary>
internal static class TestFont
{
    public static byte[] Build(string family, string style = "Regular", string? psName = null, string version = "Version 1.000",
        int weight = 400, bool italic = false, byte filler = 0)
    {
        psName ??= (family + "-" + style).Replace(" ", "");
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["OS/2"] = Os2(weight, italic),
            ["cmap"] = Cmap(),
            ["glyf"] = new byte[] { filler, 0, 0, 0 },
            ["head"] = Head(),
            ["maxp"] = Maxp(3),
            ["name"] = Name(new() { [1] = family, [2] = style, [4] = $"{family} {style}".Trim(), [5] = version, [6] = psName, [8] = "Test Foundry" }),
            ["post"] = new byte[32],
        };
        int offset = 12 + tables.Count * 16;
        var header = new byte[offset];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), (ushort)tables.Count);
        var body = new MemoryStream();
        int i = 0;
        foreach (var (tag, data) in tables)
        {
            int rec = 12 + i++ * 16;
            Encoding.ASCII.GetBytes(tag).CopyTo(header, rec);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(rec + 8), (uint)(offset + body.Length));
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(rec + 12), (uint)data.Length);
            body.Write(data);
            while (body.Length % 4 != 0) body.WriteByte(0);
        }
        return header.Concat(body.ToArray()).ToArray();
    }

    public static string Write(string folder, string fileName, string family, string style = "Regular", string? psName = null,
        string version = "Version 1.000", byte filler = 0)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, fileName);
        File.WriteAllBytes(path, Build(family, style, psName, version, filler: filler));
        return path;
    }

    private static byte[] Head()
    {
        var b = new byte[54];
        BinaryPrimitives.WriteUInt32BigEndian(b, 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(12), 0x5F0F3CF5);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(18), 1000);
        return b;
    }

    private static byte[] Maxp(ushort glyphs)
    {
        var b = new byte[32];
        BinaryPrimitives.WriteUInt32BigEndian(b, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(4), glyphs);
        return b;
    }

    private static byte[] Os2(int weight, bool italic)
    {
        var b = new byte[78];
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(4), (ushort)weight);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(6), 5);
        Encoding.ASCII.GetBytes("TEST").CopyTo(b, 58);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(62), (ushort)(italic ? 1 : 0x40));
        return b;
    }

    private static byte[] Cmap()
    {
        // One format 4 subtable covering A–Z plus the required terminating segment.
        var sub = new byte[32];
        BinaryPrimitives.WriteUInt16BigEndian(sub, 4);
        BinaryPrimitives.WriteUInt16BigEndian(sub.AsSpan(2), 32);
        BinaryPrimitives.WriteUInt16BigEndian(sub.AsSpan(6), 4); // segCountX2
        BinaryPrimitives.WriteUInt16BigEndian(sub.AsSpan(14), 0x5A);   // end codes
        BinaryPrimitives.WriteUInt16BigEndian(sub.AsSpan(16), 0xFFFF);
        BinaryPrimitives.WriteUInt16BigEndian(sub.AsSpan(20), 0x41);   // start codes
        BinaryPrimitives.WriteUInt16BigEndian(sub.AsSpan(22), 0xFFFF);
        var table = new byte[12 + sub.Length];
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(4), 3);
        BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(8), 12);
        sub.CopyTo(table, 12);
        return table;
    }

    private static byte[] Name(Dictionary<int, string> names)
    {
        var strings = new MemoryStream();
        var records = new MemoryStream();
        foreach (var (id, value) in names.OrderBy(n => n.Key))
        {
            byte[] encoded = Encoding.BigEndianUnicode.GetBytes(value);
            var rec = new byte[12].AsSpan();
            BinaryPrimitives.WriteUInt16BigEndian(rec, 3);
            BinaryPrimitives.WriteUInt16BigEndian(rec[2..], 1);
            BinaryPrimitives.WriteUInt16BigEndian(rec[4..], 0x409);
            BinaryPrimitives.WriteUInt16BigEndian(rec[6..], (ushort)id);
            BinaryPrimitives.WriteUInt16BigEndian(rec[8..], (ushort)encoded.Length);
            BinaryPrimitives.WriteUInt16BigEndian(rec[10..], (ushort)strings.Length);
            records.Write(rec);
            strings.Write(encoded);
        }
        var head = new byte[6];
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(2), (ushort)names.Count);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(4), (ushort)(6 + records.Length));
        return head.Concat(records.ToArray()).Concat(strings.ToArray()).ToArray();
    }
}

/// <summary>Stands in for Windows: records what would have been loaded.</summary>
internal sealed class FakeLoader : IFontLoader
{
    public readonly Dictionary<string, int> Loaded = new(StringComparer.OrdinalIgnoreCase);
    public int Broadcasts;
    public HashSet<string> Refuse = new(StringComparer.OrdinalIgnoreCase);

    public int Add(string activationString)
    {
        if (Refuse.Contains(activationString)) return 0;
        Loaded[activationString] = Loaded.GetValueOrDefault(activationString) + 1;
        return 1;
    }

    public bool Remove(string activationString)
    {
        if (!Loaded.TryGetValue(activationString, out int count) || count == 0) return false;
        if (count == 1) Loaded.Remove(activationString); else Loaded[activationString] = count - 1;
        return true;
    }

    public void BroadcastChange() => Broadcasts++;
}

/// <summary>An in-memory stand-in for the registry lists of installed and turned-off fonts.</summary>
internal sealed class FakeRegistry : IFontRegistry
{
    private readonly Dictionary<(bool Machine, bool Off), Dictionary<string, string>> _lists = new();
    public bool CanWriteMachine { get; set; } = true;
    private Dictionary<string, string> List(bool machine, bool off) =>
        _lists.TryGetValue((machine, off), out var l) ? l : _lists[(machine, off)] = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<(string Name, string File)> Read(bool machine, bool turnedOff) => List(machine, turnedOff).Select(kv => (kv.Key, kv.Value)).ToList();
    public void Write(bool machine, bool turnedOff, string name, string file)
    {
        if (machine && !CanWriteMachine) throw new UnauthorizedAccessException();
        List(machine, turnedOff)[name] = file;
    }
    public void Delete(bool machine, bool turnedOff, string name)
    {
        if (machine && !CanWriteMachine) throw new UnauthorizedAccessException();
        List(machine, turnedOff).Remove(name);
    }
}

internal sealed class FakeSession : ISessionMarker
{
    public bool IsMarked { get; set; }
    public string? Token { get; set; } = "session-1";
    public void Mark() => IsMarked = true;
}

/// <summary>An engine over a throw-away data folder with fake activation.</summary>
internal sealed class TestEngine : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "wbfonts-tests", Guid.NewGuid().ToString("N"));
    public FakeLoader Loader { get; } = new();
    public FakeSession Session { get; } = new();
    public FakeRegistry Registry { get; } = new();
    public Engine Engine { get; }
    public string Fonts => Path.Combine(Root, "source");

    public TestEngine(string? adobeRoot = null)
    {
        Directory.CreateDirectory(Root);
        Engine = new Engine(Path.Combine(Root, "data"), Loader, Session, adobeRoot ?? Path.Combine(Root, "no-adobe"), Registry);
    }

    public void Dispose()
    {
        Engine.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Writes a small PostScript Type 1 font (.pfb, with a .pfm beside it) for tests: a square "A", an "acute", an "Aacute"
/// built with seac, a "B" drawn through a subroutine, and an "O" made of curves.
/// </summary>
internal static class TestType1
{
    public static string Write(string folder, string fileName, string fontName, string family, string weight = "Regular", int pfmWeight = 400)
    {
        Directory.CreateDirectory(folder);
        var charStrings = new (string Name, byte[] Code)[]
        {
            (".notdef", Cs(0, 500, "hsbw", "endchar")),
            ("space", Cs(0, 250, "hsbw", "endchar")),
            ("A", Cs(50, 600, "hsbw", 0, 0, "rmoveto", 500, 0, "rlineto", 0, 700, "rlineto", -500, 0, "rlineto", "closepath", "endchar")),
            ("acute", Cs(100, 300, "hsbw", 0, 750, "rmoveto", 100, 0, "rlineto", 0, 100, "rlineto", -100, 0, "rlineto", "closepath", "endchar")),
            ("Aacute", Cs(50, 600, "hsbw", 100, 250, 0, 65, 194, "seac")),
            ("B", Cs(40, 560, "hsbw", 0, 0, "rmoveto", 0, "callsubr", 0, 600, "rlineto", -480, 0, "rlineto", "closepath", "endchar")),
            ("O", Cs(30, 640, "hsbw", 290, 0, "rmoveto", 160, 0, 130, 130, 0, 160, "rrcurveto", 0, 160, -130, 130, -160, 0, "rrcurveto",
                     -160, 0, -130, -130, 0, -160, "rrcurveto", 0, -160, 130, -130, 160, 0, "rrcurveto", "closepath", "endchar")),
        };
        byte[] subr0 = Cs(480, 0, "rlineto", "return");

        var priv = new MemoryStream();
        void Text(string s) => priv.Write(System.Text.Encoding.Latin1.GetBytes(s));
        Text("dup /Private 8 dict dup begin\n/RD{string currentfile exch readstring pop}executeonly def\n/ND{noaccess def}executeonly def\n" +
             "/NP{noaccess put}executeonly def\n/lenIV 4 def\n/BlueValues [-15 0 700 715] def\n/StdHW [50] def\n/StdVW [80] def\n/Subrs 1 array\n");
        Text($"dup 0 {subr0.Length} RD "); priv.Write(subr0); Text(" NP\nND\n");
        Text($"2 index /CharStrings {charStrings.Length} dict dup begin\n");
        foreach (var (name, code) in charStrings) { Text($"/{name} {code.Length} RD "); priv.Write(code); Text(" ND\n"); }
        Text("end\nend\nreadonly put\nnoaccess put\ndup/FontName get exch definefont pop\nmark currentfile closefile\n");

        string clear = $"%!PS-AdobeFont-1.0: {fontName} 001.000\n12 dict begin\n/FontInfo 8 dict dup begin\n/version (001.000) readonly def\n" +
                       $"/Notice (Test font) readonly def\n/FullName ({family}{(weight == "Regular" ? "" : " " + weight)}) readonly def\n" +
                       $"/FamilyName ({family}) readonly def\n/Weight ({weight}) readonly def\n/ItalicAngle 0 def\n/isFixedPitch false def\n" +
                       "/UnderlinePosition -100 def\n/UnderlineThickness 50 def\nend readonly def\n" +
                       $"/FontName /{fontName} def\n/Encoding StandardEncoding def\n/PaintType 0 def\n/FontType 1 def\n" +
                       "/FontMatrix [0.001 0 0 0.001 0 0] readonly def\n/FontBBox {0 -15 640 850} readonly def\ncurrentdict end\ncurrentfile eexec\n";
        byte[] encrypted = Encrypt(priv.ToArray(), 55665);
        byte[] trailer = System.Text.Encoding.Latin1.GetBytes(new string('0', 512) + "\ncleartomark\n");

        var pfb = new MemoryStream();
        void Segment(int type, byte[] data) { pfb.WriteByte(0x80); pfb.WriteByte((byte)type); pfb.Write(BitConverter.GetBytes(data.Length)); pfb.Write(data); }
        Segment(1, System.Text.Encoding.Latin1.GetBytes(clear));
        Segment(2, encrypted);
        Segment(1, trailer);
        pfb.WriteByte(0x80); pfb.WriteByte(3);
        string path = Path.Combine(folder, fileName);
        File.WriteAllBytes(path, pfb.ToArray());
        File.WriteAllBytes(Path.ChangeExtension(path, ".pfm"), Pfm(family + (weight == "Regular" ? "" : " " + weight), pfmWeight));
        return path;
    }

    /// <summary>A minimal .pfm: the Windows face name and weight, and one kerning pair (A, B).</summary>
    private static byte[] Pfm(string face, int weight)
    {
        var d = new byte[117 + 30 + 64 + 2 + 4];
        BitConverter.GetBytes((short)700).CopyTo(d, 74);   // ascent
        BitConverter.GetBytes((ushort)weight).CopyTo(d, 83);
        BitConverter.GetBytes((short)1000).CopyTo(d, 88);  // pixel height
        int faceAt = 117 + 30;
        BitConverter.GetBytes(faceAt).CopyTo(d, 105);
        System.Text.Encoding.Latin1.GetBytes(face).CopyTo(d, faceAt);
        int kernAt = faceAt + 64;
        BitConverter.GetBytes(kernAt).CopyTo(d, 117 + 14);
        BitConverter.GetBytes((ushort)1).CopyTo(d, kernAt);
        d[kernAt + 2] = (byte)'A'; d[kernAt + 3] = (byte)'B';
        BitConverter.GetBytes((short)-40).CopyTo(d, kernAt + 4);
        return d;
    }

    private static byte[] Cs(params object[] program)
    {
        var b = new List<byte> { 0, 0, 0, 0 }; // lenIV bytes
        foreach (var item in program)
        {
            if (item is int v)
            {
                if (v is >= -107 and <= 107) b.Add((byte)(v + 139));
                else if (v is >= 108 and <= 1131) { int w = v - 108; b.Add((byte)(247 + (w >> 8))); b.Add((byte)w); }
                else if (v is >= -1131 and <= -108) { int w = -v - 108; b.Add((byte)(251 + (w >> 8))); b.Add((byte)w); }
                else { b.Add(255); b.AddRange(BitConverter.GetBytes(v).Reverse()); }
                continue;
            }
            switch ((string)item)
            {
                case "hsbw": b.Add(13); break;
                case "rmoveto": b.Add(21); break;
                case "rlineto": b.Add(5); break;
                case "rrcurveto": b.Add(8); break;
                case "closepath": b.Add(9); break;
                case "callsubr": b.Add(10); break;
                case "return": b.Add(11); break;
                case "endchar": b.Add(14); break;
                case "seac": b.Add(12); b.Add(6); break;
                default: throw new ArgumentException((string)item);
            }
        }
        return Encrypt(b.ToArray(), 4330);
    }

    private static byte[] Encrypt(byte[] plain, ushort key)
    {
        const ushort c1 = 52845, c2 = 22719;
        ushort r = key;
        var input = key == 55665 ? new byte[4].Concat(plain).ToArray() : plain;
        var output = new byte[input.Length];
        for (int i = 0; i < input.Length; i++)
        {
            byte c = (byte)(input[i] ^ (r >> 8));
            r = (ushort)((c + r) * c1 + c2);
            output[i] = c;
        }
        return output;
    }
}
