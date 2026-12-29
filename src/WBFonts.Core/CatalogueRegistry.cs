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
    /// <exception cref="IOException">Another program kept the file held, so which catalogue it names isn't known.</exception>
    public static string? Current
    {
        get
        {
            // Asked as WBFonts starts: worth waiting for. Never guessed, or the wrong database would open and be recorded as the current one.
            var s = Load(attempts: 100) ?? throw new IOException($"Another program is using {StatePath}, which says which library database is open. Nothing was changed. Try again in a moment, or open the database yourself.");
            return s.Closed ? null : s.Current ?? DefaultCatalogue;
        }
    }

    /// <summary>Catalogues opened recently that still exist, most recent first.</summary>
    public static IReadOnlyList<string> Recent => (Load() ?? new State()).Recent.Where(File.Exists).ToList();

    /// <summary>Records <paramref name="path"/> as the open catalogue, or none open when it is null.</summary>
    public static void SetCurrent(string? path)
    {
        if (path is not null) path = Path.GetFullPath(path);
        Change(s =>
        {
            s.Closed = path is null;
            if (path is null) return;
            s.Current = path;
            s.Recent.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
            s.Recent.Insert(0, path);
            if (s.Recent.Count > MaxRecent) s.Recent.RemoveRange(MaxRecent, s.Recent.Count - MaxRecent);
        });
    }

    /// <summary>Drops a catalogue from the recent list, for one that can no longer be opened.</summary>
    public static void Forget(string path) =>
        Change(s => s.Recent.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase)));

    /// <summary>A catalogue's name for menus and titles: the file name without its extension; the original one is "My Fonts catalogue".</summary>
    public static string DisplayName(string path) =>
        Path.GetFileName(path).Equals(DefaultFileName, StringComparison.OrdinalIgnoreCase)
            && Path.GetFullPath(Path.GetDirectoryName(path)!).TrimEnd('\\').Equals(Path.GetFullPath(Engine.DefaultDataFolder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            ? "Default library database"
            : Path.GetFileNameWithoutExtension(path);

    /// <summary>
    /// Reads the file, makes a change and saves it. When another program holds the file for longer than the retries, nothing is
    /// saved: a list that couldn't be read must not be replaced by an empty one.
    /// </summary>
    private static void Change(Action<State> change)
    {
        lock (Gate)
        {
            if (Load() is not { } s) return;
            change(s);
            Retry(() => { Save(s); return s; });
        }
    }

    /// <summary>What the file says; an empty state when it is missing or damaged, and null when it can't be read.</summary>
    private static State? Load(int attempts = 10) => Retry(() =>
    {
        try { return JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new State(); }
        catch (Exception ex) when (ex is JsonException or FileNotFoundException or DirectoryNotFoundException) { return new State(); }
    }, attempts);

    /// <summary>Tries again every 20 ms while another program, such as a backup or a virus scanner, holds the file; null when it never lets go.</summary>
    private static State? Retry(Func<State> action, int attempts = 10)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return action(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= attempts) return null;
                Thread.Sleep(20);
            }
        }
    }

    private static void Save(State s)
    {
        Directory.CreateDirectory(Engine.DefaultDataFolder);
        string temp = StatePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, StatePath, overwrite: true);
    }
}
