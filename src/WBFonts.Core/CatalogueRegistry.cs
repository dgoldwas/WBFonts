using System.Text.Json;

namespace WBFonts.Core;

/// <summary>
/// Remembers which library database (catalogue) is open and which were opened recently. It lives in a
/// small file in the default data folder, outside any catalogue, so the desktop app and the command-line
/// tool agree on which catalogue is current. With no record yet, the current catalogue is the original
/// <c>wbfonts.db</c> in the default data folder.
/// </summary>
public static class CatalogueRegistry
{
    public const string DefaultFileName = "wbfonts.db", Extension = ".wbfonts";
    private const string FileName = "catalogues.json";
    private const int MaxRecent = 10;
    private static readonly object Gate = new();

    private sealed class State
    {
        public string? Current { get; set; }
        public bool Closed { get; set; }
        public List<string> Recent { get; set; } = new();
    }

    private static string StatePath => Path.Combine(Engine.DefaultDataFolder, FileName);

    /// <summary>The original catalogue in the default data folder.</summary>
    public static string DefaultCatalogue => Path.Combine(Engine.DefaultDataFolder, DefaultFileName);

    /// <summary>The catalogue to open at start, or null when the last one was closed and none is open.</summary>
    public static string? Current
    {
        get
        {
            var s = Load();
            return s.Closed ? null : s.Current ?? DefaultCatalogue;
        }
    }

    /// <summary>Catalogues opened recently that still exist, most recent first.</summary>
    public static IReadOnlyList<string> Recent => Load().Recent.Where(File.Exists).ToList();

    /// <summary>Records <paramref name="path"/> as the open catalogue, or none open when it is null.</summary>
    public static void SetCurrent(string? path)
    {
        lock (Gate)
        {
            var s = Load();
            if (path is null) { s.Closed = true; }
            else
            {
                path = Path.GetFullPath(path);
                s.Closed = false;
                s.Current = path;
                s.Recent.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
                s.Recent.Insert(0, path);
                if (s.Recent.Count > MaxRecent) s.Recent.RemoveRange(MaxRecent, s.Recent.Count - MaxRecent);
            }
            Save(s);
        }
    }

    /// <summary>Drops a catalogue from the recent list, for one that can no longer be opened.</summary>
    public static void Forget(string path)
    {
        lock (Gate)
        {
            var s = Load();
            s.Recent.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
            Save(s);
        }
    }

    /// <summary>A catalogue's name for menus and titles: the file name without its extension; the original one is "My Fonts catalogue".</summary>
    public static string DisplayName(string path) =>
        Path.GetFileName(path).Equals(DefaultFileName, StringComparison.OrdinalIgnoreCase)
            && Path.GetFullPath(Path.GetDirectoryName(path)!).TrimEnd('\\').Equals(Path.GetFullPath(Engine.DefaultDataFolder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            ? "Default library database"
            : Path.GetFileNameWithoutExtension(path);

    private static State Load()
    {
        try
        {
            return File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new State() : new State();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new State(); }
    }

    private static void Save(State s)
    {
        Directory.CreateDirectory(Engine.DefaultDataFolder);
        string temp = StatePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, StatePath, overwrite: true);
    }
}
