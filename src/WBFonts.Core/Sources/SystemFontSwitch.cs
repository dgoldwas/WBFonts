using Microsoft.Win32;
using WBFonts.Core.Activation;

namespace WBFonts.Core.Sources;

/// <summary>The registry lists Windows keeps of installed fonts, and WBFonts' own list of the ones it has turned off.</summary>
public interface IFontRegistry
{
    /// <summary>Entries as (value name, file) pairs. <paramref name="machine"/> picks all-users or this user; <paramref name="turnedOff"/> picks WBFonts' list.</summary>
    IReadOnlyList<(string Name, string File)> Read(bool machine, bool turnedOff);
    void Write(bool machine, bool turnedOff, string name, string file);
    void Delete(bool machine, bool turnedOff, string name);
    /// <summary>Whether this process may change the all-users lists; that takes administrator rights.</summary>
    bool CanWriteMachine { get; }
}

public sealed class WindowsFontRegistry : IFontRegistry
{
    private const string FontsKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";
    private const string TurnedOffKey = @"SOFTWARE\WarmButter\WBFonts\Windows fonts turned off";

    private static RegistryKey Hive(bool machine) => machine ? Registry.LocalMachine : Registry.CurrentUser;

    public IReadOnlyList<(string Name, string File)> Read(bool machine, bool turnedOff)
    {
        using var key = Hive(machine).OpenSubKey(turnedOff ? TurnedOffKey : FontsKey);
        if (key is null) return Array.Empty<(string, string)>();
        return key.GetValueNames().Select(n => (n, key.GetValue(n) as string ?? "")).Where(v => v.Item2.Length > 0).ToList();
    }

    public void Write(bool machine, bool turnedOff, string name, string file)
    {
        using var key = Hive(machine).CreateSubKey(turnedOff ? TurnedOffKey : FontsKey, true);
        key.SetValue(name, file, RegistryValueKind.String);
    }

    public void Delete(bool machine, bool turnedOff, string name)
    {
        using var key = Hive(machine).OpenSubKey(turnedOff ? TurnedOffKey : FontsKey, true);
        key?.DeleteValue(name, false);
    }

    public bool CanWriteMachine
    {
        get
        {
            try { using var key = Registry.LocalMachine.OpenSubKey(FontsKey, true); return key is not null; }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return false; }
        }
    }
}

public sealed record SystemSwitchResult(int Changed, IReadOnlyList<string> Protected, IReadOnlyList<string> NeedElevation, IReadOnlyList<string> NotFound)
{
    public static SystemSwitchResult Empty { get; } = new(0, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
}

/// <summary>
/// Turns fonts installed in Windows off and back on. Turning one off unloads it and moves its line
/// from Windows' list of installed fonts to WBFonts' own list in the registry; the file is never touched,
/// and turning it back on puts the line back exactly as it was. The list lives in the registry, not in
/// the WBFonts catalogue, so the fonts can be restored even if the catalogue is lost.
/// Fonts Windows itself depends on are refused.
/// </summary>
public sealed class SystemFontSwitch(IFontRegistry registry, IFontLoader loader)
{
    // File-name prefixes of fonts that Windows, its dialogs or common documents rely on.
    private static readonly string[] ProtectedPrefixes =
    {
        "segoe", "segui", "segmdl", "seguisym", "seguiemj", "holomdl", "tahoma", "micross", "marlett", "symbol", "wingding", "webdings",
        "arial", "ariblk", "times", "cour", "consola", "calibri", "cambria", "verdana", "trebuc", "georgia", "lucon", "l_10646",
        "msgothic", "msyh", "msjh", "malgun", "meiryo", "yugoth", "simsun", "mingliu", "nirmala", "leelawui", "leelauib", "leeluisl",
        "gadugi", "ebrima", "javatext", "mvboli", "himalaya", "ntailu", "phagspa", "taile", "sylfaen", "mmrtext", "monbaiti", "msyi",
        "bahnschrift", "sitka", "impact", "comic", "pala", "framd", "gabriola", "constan", "corbel", "candara", "inkfree", "sans",
    };

    /// <summary>True for fonts that must stay on: anything not a TrueType/OpenType file, and the fonts Windows relies on.</summary>
    public static bool IsProtected(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".ttf" or ".otf" or ".ttc" or ".otc")) return true;
        string windowsFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        bool inWindowsFolder = Path.GetFullPath(path).StartsWith(Path.GetFullPath(windowsFonts) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        string name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        return inWindowsFolder && ProtectedPrefixes.Any(name.StartsWith);
    }

    /// <summary>Registry entries name a file in the Windows Fonts folder, or give a full path.</summary>
    public static string ResolvePath(string file) =>
        Path.IsPathRooted(file) ? file : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file);

    /// <summary>Fonts WBFonts has turned off, with whether each belongs to all users.</summary>
    public IReadOnlyList<(string Path, bool Machine)> TurnedOff() =>
        new[] { true, false }.SelectMany(machine => registry.Read(machine, true).Select(v => (ResolvePath(v.File), machine))).ToList();

    public SystemSwitchResult TurnOff(IReadOnlyCollection<string> paths) => Switch(paths, off: true);

    public SystemSwitchResult TurnOn(IReadOnlyCollection<string> paths) => Switch(paths, off: false);

    /// <summary>Turns every font WBFonts turned off back on. All-users fonts need administrator rights.</summary>
    public SystemSwitchResult TurnOnAll() => Switch(TurnedOff().Select(t => t.Path).ToList(), off: false);

    private SystemSwitchResult Switch(IReadOnlyCollection<string> paths, bool off)
    {
        var isProtected = new List<string>();
        var needElevation = new List<string>();
        var notFound = new List<string>();
        int changed = 0;
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (off && IsProtected(path)) { isProtected.Add(path); continue; }
            bool found = false;
            foreach (bool machine in new[] { true, false })
            {
                // A file can be listed more than once (one line per face of a collection, for instance).
                var entries = registry.Read(machine, turnedOff: !off)
                    .Where(v => string.Equals(ResolvePath(v.File), path, StringComparison.OrdinalIgnoreCase)).ToList();
                if (entries.Count == 0) continue;
                found = true;
                if (machine && !registry.CanWriteMachine) { needElevation.Add(path); break; }
                foreach (var (name, file) in entries)
                {
                    registry.Write(machine, turnedOff: off, name, file);   // record it in the destination list first,
                    registry.Delete(machine, turnedOff: !off, name);       // so an interruption never loses the entry
                }
                if (off) { for (int i = 0; i < 16 && loader.Remove(path); i++) { } }
                else loader.Add(path);
                changed++;
            }
            if (!found) notFound.Add(path);
        }
        if (changed > 0) loader.BroadcastChange();
        return new SystemSwitchResult(changed, isProtected, needElevation, notFound);
    }
}
