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
    public SystemFontsSource SystemFonts { get; }
    public AdobeFontsSource AdobeFonts { get; }
    public GoogleFontsSource GoogleFonts { get; }
    public MonotypeVaultImporter MonotypeImporter { get; }
    public RelinkService Relink { get; }
    public SystemFontSwitch SystemSwitch { get; }

    private FileSystemWatcher[] _adobeWatchers = Array.Empty<FileSystemWatcher>();
    private Timer? _adobeDebounce;

    /// <summary>Raised on a background thread after the Adobe library has been refreshed because Creative Cloud changed its fonts.</summary>
    public event Action? AdobeFontsChanged;

    /// <summary>%LOCALAPPDATA%\WBFonts unless the WBFONTS_DATA environment variable points elsewhere.</summary>
    public static string DefaultDataFolder =>
        Environment.GetEnvironmentVariable("WBFONTS_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WBFonts");

    public Engine(string? dataFolder = null, IFontLoader? loader = null, ISessionMarker? session = null, string? adobeSyncRoot = null,
        IFontRegistry? fontRegistry = null)
    {
        DataFolder = Path.GetFullPath(dataFolder ?? DefaultDataFolder);
        VaultFolder = Path.Combine(DataFolder, "Vault");
        Directory.CreateDirectory(VaultFolder);
        Database = new Database(Path.Combine(DataFolder, "wbfonts.db"));
        loader ??= new GdiFontLoader();
        fontRegistry ??= new WindowsFontRegistry();
        Activation = new ActivationService(Database, loader, session ?? new RegistrySessionMarker());
        Library = new LibraryService(Database, VaultFolder, Activation);
        Relink = new RelinkService(Database, Library, Activation);
        SystemSwitch = new SystemFontSwitch(fontRegistry, loader);
        SystemFonts = new SystemFontsSource(Database, fontRegistry);
        AdobeFonts = new AdobeFontsSource(Database, adobeSyncRoot);
        GoogleFonts = new GoogleFontsSource(Database, Library);
        MonotypeImporter = new MonotypeVaultImporter(Database, Library);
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
