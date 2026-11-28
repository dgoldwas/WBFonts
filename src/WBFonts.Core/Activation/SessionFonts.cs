using System.Diagnostics;
using System.Runtime.InteropServices;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Activation;

/// <summary>Another font loaded in the Windows session that an app may pick instead of the one WBFonts has.</summary>
/// <param name="Name">The other font's face name and style as Windows lists it.</param>
/// <param name="Type1">It is a PostScript Type 1 font, which current Adobe apps can't draw.</param>
/// <param name="LikelyLoader">A font manager running now that probably loaded it, or null.</param>
public sealed record FontConflict(string Name, bool Type1, string? LikelyLoader)
{
    public string Describe(string psName) =>
        $"Another program has a different {psName} loaded" + (Type1 ? " (PostScript Type 1)" : "") +
        (LikelyLoader is null ? "" : $", probably {LikelyLoader}, which is running") + "; apps may use that one instead";
}

/// <summary>
/// Finds fonts loaded in the Windows session (by Windows, another font manager, or another copy) that clash with a font
/// WBFonts handles: the same family with the same weight and slant, or the same PostScript name, but a different file.
/// Apps look fonts up by those names, so they may pick the other file. That happened with Monotype Connect, whose
/// FMCore.exe loaded old Type 1 copies of fonts WBFonts had as OpenType: Photoshop chose the Type 1 copy and couldn't
/// draw it. Windows can't hand back a Type 1 font's data, so those are recognised by their type; other copies are
/// compared by their 'head' table, which differs between different files.
/// </summary>
public static class SessionFonts
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (DateTime At, List<SessionFace> Faces)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5); // the Adobe panels ask every few seconds

    /// <summary>One style of a family as Windows lists it.</summary>
    internal sealed record SessionFace(string Family, int Weight, bool Italic, bool Type1, string? PostScriptName, byte[]? Head);

    /// <summary>The clash for <paramref name="face"/>, or null when Windows has no other font that could stand in for it.</summary>
    public static FontConflict? Find(FaceRow face)
    {
        if (!OperatingSystem.IsWindows() || face.Format == FontFormat.PostScriptType1 || face.Missing) return null;
        byte[]? ours = null;
        try { ours = SfntTable(face.FilePath, face.FaceIndex, "head"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (ours is null) return null;
        foreach (string family in new[] { face.Family, face.GdiFamily }.Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var other in InFamily(family))
            {
                bool samePs = other.PostScriptName is { } ps && ps.Equals(face.PostScriptName, StringComparison.OrdinalIgnoreCase);
                bool sameStyle = other.Weight == NormalWeight(face.Weight) && other.Italic == face.IsItalic;
                if (other.Type1)
                {
                    // Windows can't give a Type 1 font's PostScript name. Old Type 1 fonts often put the style in the
                    // family name and leave the weight at 400 ("Badhouse Bold", 400), so a family named for our style
                    // counts as well as the same weight.
                    bool namedForStyle = face.Style.Length > 0 && !face.Style.Equals("Regular", StringComparison.OrdinalIgnoreCase)
                                         && other.Family.EndsWith(" " + face.Style, StringComparison.OrdinalIgnoreCase);
                    if (other.Italic == face.IsItalic && (sameStyle || namedForStyle)) return new FontConflict(Label(other), true, LikelyLoader());
                    continue;
                }
                if (!samePs && !sameStyle) continue;
                if (other.Head is null || other.Head.AsSpan().SequenceEqual(ours)) continue; // ours, or an identical copy
                // A different font that only shares the style (another member of the family) is fine; one with our name isn't.
                if (samePs || other.PostScriptName is null) return new FontConflict(Label(other), false, LikelyLoader());
            }
        }
        return null;
    }

    private static int NormalWeight(int weight) => weight <= 0 ? 400 : weight;
    private static string Label(SessionFace f) => $"{f.Family} {(f.Weight >= 600 ? "Bold" : f.Weight <= 300 ? "Light" : "Regular")}{(f.Italic ? " Italic" : "")}";

    /// <summary>A running program known to load fonts into the session, named for the person.</summary>
    private static string? LikelyLoader()
    {
        foreach (var (process, name) in new[]
                 {
                     ("FMCore", "Monotype Connect or Extensis Connect (FMCore.exe)"),
                     ("Suitcase Fusion", "Suitcase Fusion"),
                     ("FontAgent", "FontAgent"),
                     ("FontBase", "FontBase"),
                     ("NexusFont", "NexusFont"),
                 })
        {
            var found = Process.GetProcessesByName(process);
            bool running = found.Length > 0;
            foreach (var p in found) p.Dispose();
            if (running) return name;
        }
        return null;
    }

    internal static List<SessionFace> InFamily(string family)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(family, out var hit) && DateTime.UtcNow - hit.At < CacheFor) return hit.Faces;
            var faces = Enumerate(family);
            Cache[family] = (DateTime.UtcNow, faces);
            return faces;
        }
    }

    /// <summary>Forgets what was listed, after WBFonts itself changes what is loaded.</summary>
    public static void Forget() { lock (Gate) Cache.Clear(); }

    private static List<SessionFace> Enumerate(string family)
    {
        var faces = new List<SessionFace>();
        if (family.Length > 31) return faces; // LOGFONT holds 32 characters
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return faces;
        try
        {
            var styles = new List<(LOGFONTW Font, uint Flags, uint Type)>();
            var query = new LOGFONTW { lfCharSet = DEFAULT_CHARSET, lfFaceName = family };
            EnumFontFamExProc callback = (IntPtr elfe, IntPtr ntme, uint type, IntPtr _) =>
            {
                var lf = Marshal.PtrToStructure<LOGFONTW>(elfe);
                uint flags = (uint)Marshal.ReadInt32(ntme, NtmFlagsOffset);
                if (!styles.Any(s => s.Font.lfWeight == lf.lfWeight && s.Font.lfItalic == lf.lfItalic && s.Flags == flags
                                     && s.Font.lfFaceName == lf.lfFaceName))
                    styles.Add((lf, flags, type));
                return 1;
            };
            EnumFontFamiliesExW(dc, ref query, callback, IntPtr.Zero, 0);
            GC.KeepAlive(callback);
            foreach (var (lf, flags, type) in styles)
            {
                bool type1 = (flags & NTM_TYPE1) != 0;
                string? ps = null;
                byte[]? head = null;
                // OpenType PS fonts don't report themselves as TrueType, but GetFontData reads them; raster fonts just fail.
                if (!type1 && (type & RASTER_FONTTYPE) == 0)
                {
                    var request = lf;
                    request.lfOutPrecision = OUT_OUTLINE_PRECIS;
                    IntPtr font = CreateFontIndirectW(ref request);
                    if (font != IntPtr.Zero)
                    {
                        IntPtr old = SelectObject(dc, font);
                        head = GetTable(dc, "head");
                        if (GetTable(dc, "name") is { } name) ps = FontReader.PostScriptNameFromNameTable(name);
                        SelectObject(dc, old);
                        DeleteObject(font);
                    }
                }
                faces.Add(new SessionFace(lf.lfFaceName, lf.lfWeight, lf.lfItalic != 0, type1, ps, head));
            }
        }
        finally { DeleteDC(dc); }
        return faces;
    }

    private static byte[]? GetTable(IntPtr dc, string tag)
    {
        uint t = (uint)(tag[0] | tag[1] << 8 | tag[2] << 16 | tag[3] << 24);
        uint size = GetFontData(dc, t, 0, null, 0);
        if (size == GDI_ERROR || size == 0 || size > 16 * 1024 * 1024) return null;
        var data = new byte[size];
        return GetFontData(dc, t, 0, data, size) == size ? data : null;
    }

    /// <summary>One table of an sfnt font file (or of one face of a collection), or null.</summary>
    internal static byte[]? SfntTable(string path, int faceIndex, string tag)
    {
        using var file = File.OpenRead(path);
        var reader = new BinaryReader(file);
        uint Read32() { var b = reader.ReadBytes(4); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
        ushort Read16() { var b = reader.ReadBytes(2); return (ushort)(b[0] << 8 | b[1]); }
        uint start = 0;
        uint version = Read32();
        if (version == 0x74746366) // 'ttcf'
        {
            Read32();
            uint count = Read32();
            if (faceIndex >= count) return null;
            file.Position = 12 + 4 * faceIndex;
            start = Read32();
            file.Position = start;
            Read32();
        }
        int tables = Read16();
        file.Position = start + 12;
        for (int i = 0; i < tables; i++)
        {
            string name = new(reader.ReadChars(4));
            Read32();
            uint offset = Read32(), length = Read32();
            if (name != tag) continue;
            if (length > 16 * 1024 * 1024) return null;
            file.Position = offset;
            return reader.ReadBytes((int)length);
        }
        return null;
    }

    // ---- GDI --------------------------------------------------------------------------------------------------------

    private const byte DEFAULT_CHARSET = 1;
    private const byte OUT_OUTLINE_PRECIS = 8;
    private const uint RASTER_FONTTYPE = 1;
    private const uint NTM_TYPE1 = 0x00100000;
    private const uint GDI_ERROR = 0xFFFFFFFF;
    private const int NtmFlagsOffset = 60; // NEWTEXTMETRICW.ntmFlags, after the 60-byte TEXTMETRICW

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LOGFONTW
    {
        public int lfHeight, lfWidth, lfEscapement, lfOrientation, lfWeight;
        public byte lfItalic, lfUnderline, lfStrikeOut, lfCharSet, lfOutPrecision, lfClipPrecision, lfQuality, lfPitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string lfFaceName;
    }

    private delegate int EnumFontFamExProc(IntPtr lpelfe, IntPtr lpntme, uint fontType, IntPtr lParam);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int EnumFontFamiliesExW(IntPtr hdc, ref LOGFONTW lpLogfont, EnumFontFamExProc lpProc, IntPtr lParam, uint dwFlags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateFontIndirectW(ref LOGFONTW lf);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern uint GetFontData(IntPtr hdc, uint table, uint offset, byte[]? buffer, uint length);
}
