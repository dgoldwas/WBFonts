using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Import;
using WBFonts.Core.Library;
using WBFonts.Core.Sources;

namespace WBFonts.Core;

/// <summary>
/// Everything WBFonts does, wired together over one data folder. The desktop application and the
/// command-line tool both sit on top of this class.
/// </summary>
public sealed class Engine : IDisposable
{
    public string DataFolder { get; }
    public string VaultFolder { get; }
    public Database Database { get; }
    public ActivationService Activation { get; }
    public LibraryService Library { get; }
    public PostScriptService PostScript { get; }
    public FontFinder Finder { get; }
    public SystemFontsSource SystemFonts { get; }
    public AdobeFontsSource AdobeFonts { get; }
    public GoogleFontsSource GoogleFonts { get; }
    public GooglePreviews GooglePreviews { get; }
    public MonotypeVaultImporter MonotypeImporter { get; }
    public RelinkService Relink { get; }
    public FontFixService Fixes { get; }
    public SystemFontSwitch SystemSwitch { get; }

    private FileSystemWatcher[] _adobeWatchers = Array.Empty<FileSystemWatcher>();
    private Timer? _adobeDebounce;

    /// <summary>Raised on a background thread after the Adobe library has been refreshed because Creative Cloud changed its fonts.</summary>
    public event Action? AdobeFontsChanged;

    /// <summary>%LOCALAPPDATA%\WBFonts unless the WBFONTS_DATA environment variable points elsewhere.</summary>
    public static string DefaultDataFolder =>
        Environment.GetEnvironmentVariable("WBFONTS_DATA") is { Length: > 0 } custom
            ? Path.GetFullPath(custom) // one spelling, so paths built from it compare equal
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WBFonts");

    /// <summary>The library database (catalogue) file this engine has open.</summary>
    public string CataloguePath { get; }

    /// <summary>The catalogue's name as people see it: its file name without the extension.</summary>
    public string CatalogueName => CatalogueRegistry.DisplayName(CataloguePath);

    /// <summary>
    /// Opens a catalogue, creating it when the file does not exist yet. With no <paramref name="cataloguePath"/>,
    /// the catalogue is <c>wbfonts.db</c> in <paramref name="dataFolder"/> (or the default data folder).
    /// </summary>
    public Engine(string? dataFolder = null, IFontLoader? loader = null, ISessionMarker? session = null, string? adobeSyncRoot = null,
        IFontRegistry? fontRegistry = null, string? cataloguePath = null)
    {
        CataloguePath = cataloguePath is not null
            ? Path.GetFullPath(cataloguePath)
            : Path.Combine(Path.GetFullPath(dataFolder ?? DefaultDataFolder), CatalogueRegistry.DefaultFileName);
        DataFolder = Path.GetDirectoryName(CataloguePath)!;
        VaultFolder = VaultFolderFor(CataloguePath);
        Directory.CreateDirectory(VaultFolder);
        Database = new Database(CataloguePath);
        loader ??= new GdiFontLoader();
        fontRegistry ??= new WindowsFontRegistry();
        Activation = new ActivationService(Database, loader, session ?? new RegistrySessionMarker());
        Library = new LibraryService(Database, VaultFolder, Activation);
        PostScript = new PostScriptService(Database, Activation, DataFolder);
        Finder = new FontFinder(Database, Activation);
        Relink = new RelinkService(Database, Library, Activation);
        Fixes = new FontFixService(Database, Library, Activation);
        SystemSwitch = new SystemFontSwitch(fontRegistry, loader);
        SystemFonts = new SystemFontsSource(Database, fontRegistry);
        AdobeFonts = new AdobeFontsSource(Database, adobeSyncRoot);
        GoogleFonts = new GoogleFontsSource(Database, Library);
        GooglePreviews = new GooglePreviews(DataFolder);
        MonotypeImporter = new MonotypeVaultImporter(Database, Library);
    }

    /// <summary>
    /// Where a catalogue keeps the fonts copied into it: "Vault" beside the original <c>wbfonts.db</c>,
    /// and "&lt;name&gt; Vault" beside any other catalogue, so catalogues in one folder never share font files.
    /// </summary>
    public static string VaultFolderFor(string cataloguePath)
    {
        string full = Path.GetFullPath(cataloguePath);
        string folder = Path.GetDirectoryName(full)!;
        return Path.GetFileName(full).Equals(CatalogueRegistry.DefaultFileName, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(folder, "Vault")
            : Path.Combine(folder, Path.GetFileNameWithoutExtension(full) + " Vault");
    }

    /// <summary>
    /// Writes a complete copy of this catalogue to <paramref name="newPath"/>, with a copy of its vault beside
    /// it, so the two can be used and changed independently. Fonts active here are recorded as active in the
    /// copy and come back when it is opened. Returns how many vault files were copied.
    /// </summary>
    public int SaveCopyAs(string newPath, IProgress<ImportProgress>? progress = null)
    {
        newPath = Path.GetFullPath(newPath);
        if (newPath.Equals(CataloguePath, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choose a different file to save the copy to.");
        string newVault = VaultFolderFor(newPath);
        if (Directory.Exists(newVault) && Directory.EnumerateFileSystemEntries(newVault).Any())
            throw new IOException($"There is already a vault folder at {newVault}. Choose another name, or move that folder first.");
        DeleteCatalogueFiles(newPath);
        Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
        Database.Checkpoint();
        Database.BackupTo(newPath);

        var files = Directory.Exists(VaultFolder) ? Directory.GetFiles(VaultFolder, "*", SearchOption.AllDirectories) : Array.Empty<string>();
        for (int i = 0; i < files.Length; i++)
        {
            progress?.Report(new ImportProgress(i, files.Length, files[i]));
            string target = Path.Combine(newVault, Path.GetRelativePath(VaultFolder, files[i]));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(files[i], target, overwrite: false);
        }
        Directory.CreateDirectory(newVault);
        using (var copy = new Database(newPath))
        {
            // The copy points at its own vault; the trailing separator keeps "Vault" from matching "Vault2".
            copy.RebasePaths(VaultFolder.TrimEnd('\\') + "\\", newVault.TrimEnd('\\') + "\\");
            copy.SetSetting(ActivationService.UnloadedSetting, Activation.SessionToken);
        }
        progress?.Report(new ImportProgress(files.Length, files.Length, ""));
        return files.Length;
    }

    /// <summary>Deletes a catalogue file and its write-ahead log files (not its vault).</summary>
    public static void DeleteCatalogueFiles(string cataloguePath)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (string suffix in new[] { "", "-wal", "-shm" })
            if (File.Exists(cataloguePath + suffix)) File.Delete(cataloguePath + suffix);
    }

    /// <summary>Creates the first personal library so there is somewhere to add fonts.</summary>
    public Data.Library EnsureDefaultLibrary()
    {
        var local = Database.GetLibraries().FirstOrDefault(l => l.Kind == LibraryKind.Local);
        return local ?? Database.CreateLibrary("My Fonts");
    }

    /// <summary>Re-reads the Windows and Adobe fonts so their libraries match what is on the machine now.</summary>
    public (SourceRefresh System, SourceRefresh Adobe) RefreshExternalSources() => (SystemFonts.Refresh(), AdobeFonts.Refresh());

    /// <summary>Keeps the Adobe library current while WBFonts runs by watching Creative Cloud's sync folder.</summary>
    public void StartWatchingAdobeFonts()
    {
        StopWatchingAdobeFonts();
        if (!AdobeFonts.IsAvailable) return;
        var watchers = new List<FileSystemWatcher>();
        foreach (string folder in new[] { AdobeFonts.SystemActiveFolder, AdobeFonts.AppsOnlyFolder })
        {
            if (!Directory.Exists(folder)) continue;
            var w = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            w.Created += OnAdobeChange; w.Deleted += OnAdobeChange; w.Renamed += OnAdobeChange; w.Changed += OnAdobeChange;
            w.EnableRaisingEvents = true;
            watchers.Add(w);
        }
        _adobeWatchers = watchers.ToArray();
    }

    // Creative Cloud touches many files during one sync; wait for it to go quiet before re-reading.
    private void OnAdobeChange(object sender, FileSystemEventArgs e)
    {
        _adobeDebounce ??= new Timer(_ =>
        {
            try { AdobeFonts.Refresh(); AdobeFontsChanged?.Invoke(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        });
        _adobeDebounce.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);
    }

    public void StopWatchingAdobeFonts()
    {
        foreach (var w in _adobeWatchers) w.Dispose();
        _adobeWatchers = Array.Empty<FileSystemWatcher>();
    }

    public void Dispose()
    {
        StopWatchingAdobeFonts();
        _adobeDebounce?.Dispose();
        Database.Dispose();
    }
}
