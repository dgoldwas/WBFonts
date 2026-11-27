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
