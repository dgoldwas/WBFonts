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
    /// <summary>The font folder: where fonts copied into WBFonts are kept, with the Deleted folder inside it.</summary>
    public string VaultFolder => Library.VaultRoot;
    /// <summary>The catalogue setting holding the font folder chosen in Settings; empty or missing means the default beside the catalogue.</summary>
    public const string FontFolderSetting = "storage.fontFolder";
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
        Database = new Database(CataloguePath);
        string fontFolder = Database.GetSetting(FontFolderSetting) is { Length: > 0 } chosen ? Path.GetFullPath(chosen) : VaultFolderFor(CataloguePath);
        // A font folder on a drive that isn't connected just shows its fonts as missing until it is.
        try { Directory.CreateDirectory(fontFolder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        loader ??= new GdiFontLoader();
        fontRegistry ??= new WindowsFontRegistry();
        Activation = new ActivationService(Database, loader, session ?? new RegistrySessionMarker());
        Library = new LibraryService(Database, fontFolder, Activation);
        PostScript = new PostScriptService(Database, Activation, Library);
        Finder = new FontFinder(Database, Activation);
        Relink = new RelinkService(Database, Library, Activation);
        Fixes = new FontFixService(Database, Library, Activation);
        SystemSwitch = new SystemFontSwitch(fontRegistry, loader);
        SystemFonts = new SystemFontsSource(Database, fontRegistry);
        AdobeFonts = new AdobeFontsSource(Database, adobeSyncRoot);
        GoogleFonts = new GoogleFontsSource(Database, Library);
        GooglePreviews = new GooglePreviews(DataFolder);
        MonotypeImporter = new MonotypeVaultImporter(Database, Library);
        MoveLegacyFolders();
    }

    /// <summary>
    /// Earlier versions kept corrected fonts' originals in the vault's ".originals" folder and retired PostScript fonts in
    /// the data folder; both now live in the font folder's Deleted folder. Moved once; left where they are if that fails.
    /// </summary>
    private void MoveLegacyFolders()
    {
        try
        {
            string originals = Path.Combine(VaultFolder, ".originals");
            if (Directory.Exists(originals) && !Directory.Exists(Library.OriginalsRoot))
            {
                MoveTree(originals, Library.OriginalsRoot);
                Database.RebaseOriginalBackups(".originals\\", Path.GetRelativePath(VaultFolder, Library.OriginalsRoot) + "\\");
            }
            string retired = Path.Combine(DataFolder, "Retired PostScript fonts");
            if (Directory.Exists(retired) && !Directory.Exists(Library.RetiredPostScriptRoot) && !LibraryService.IsInside(retired, VaultFolder))
            {
                MoveTree(retired, Library.RetiredPostScriptRoot);
                RewriteManifests(Library.RetiredPostScriptRoot, retired, Library.RetiredPostScriptRoot);
            }
            WriteDeletedReadMe();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void WriteDeletedReadMe()
    {
        if (!Directory.Exists(Library.DeletedRoot)) return;
        string readMe = Path.Combine(Library.DeletedRoot, "READ ME.txt");
        if (File.Exists(readMe)) return;
        File.WriteAllText(readMe,
            "WBFonts puts font files here instead of deleting them for good. Nothing in this folder is part of your library.\r\n\r\n" +
            "Deleted fonts: fonts you deleted in WBFonts, in a folder for each time.\r\n" +
            "Retired PostScript fonts: PostScript Type 1 files replaced by an OpenType or TrueType font.\r\n" +
            "Originals of corrected fonts: each font file as it was before you corrected it in WBFonts. Put back the original font needs these;\r\n" +
            "deleting one means that font can no longer be put back.\r\n");
    }

    /// <summary>
    /// Moves every file under <paramref name="from"/> to the same place under <paramref name="to"/>, which may be on another
    /// drive; a name already taken there gets a number. Returns the files that had to be renamed. On failure the files
    /// already moved go back and the error is thrown.
    /// </summary>
    internal static Dictionary<string, string> MoveTree(string from, string to, IProgress<ImportProgress>? progress = null)
    {
        var files = Directory.GetFiles(from, "*", SearchOption.AllDirectories);
        var moved = new List<(string From, string To)>();
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            for (int i = 0; i < files.Length; i++)
            {
                progress?.Report(new ImportProgress(i, files.Length, files[i]));
                string wanted = Path.Combine(to, Path.GetRelativePath(from, files[i]));
                string target = LibraryService.FreePath(wanted);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(files[i], target);
                moved.Add((files[i], target));
                if (!target.Equals(wanted, StringComparison.OrdinalIgnoreCase)) renamed[wanted] = target;
            }
        }
        catch
        {
            foreach (var (source, target) in moved)
                try { Directory.CreateDirectory(Path.GetDirectoryName(source)!); File.Move(target, source); }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        progress?.Report(new ImportProgress(files.Length, files.Length, ""));
        RemoveEmptyFolders(from);
        return renamed;
    }

    /// <summary>Deletes the empty folders under <paramref name="root"/>, and the root itself if it ends up empty.</summary>
    private static void RemoveEmptyFolders(string root)
    {
        try
        {
            foreach (string dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>The PostScript clean-up manifests record full paths; point them at where the files are now.</summary>
    private static void RewriteManifests(string folder, string oldRoot, string newRoot)
    {
        if (!Directory.Exists(folder)) return;
        string oldJson = oldRoot.Replace("\\", "\\\\"), newJson = newRoot.Replace("\\", "\\\\");
        foreach (string manifest in Directory.GetFiles(folder, "manifest.json", SearchOption.AllDirectories))
        {
            try
            {
                string text = File.ReadAllText(manifest);
                if (text.Contains(oldJson, StringComparison.OrdinalIgnoreCase))
                    File.WriteAllText(manifest, text.Replace(oldJson, newJson, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Deactivates fonts. Google fonts among them are deleted as well: their downloaded files go and they leave the
    /// catalogue, since a Google family is downloaded again in one click. Returns the activation result and how many
    /// Google font files were deleted.
    /// </summary>
    public (ActivationResult Result, int GoogleFilesDeleted) Deactivate(IReadOnlyCollection<long> faceIds)
    {
        var result = Activation.Deactivate(faceIds);
        return (result, GoogleFonts.RemoveFonts(faceIds));
    }

    /// <summary>The default font folder, beside the catalogue: "Vault", or "&lt;name&gt; Vault".</summary>
    public string DefaultFontFolder => VaultFolderFor(CataloguePath);

    /// <summary>
    /// Makes <paramref name="newFolder"/> the font folder, moving everything in the current one there: the fonts copied into
    /// WBFonts, Google Fonts downloads and the Deleted folder. Active fonts there are switched off while their files move,
    /// then back on. Fonts kept elsewhere are not touched. Returns how many files moved.
    /// </summary>
    public int MoveFontFolder(string newFolder, IProgress<ImportProgress>? progress = null)
    {
        newFolder = Path.GetFullPath(newFolder).TrimEnd('\\');
        string oldFolder = Path.GetFullPath(VaultFolder).TrimEnd('\\');
        if (newFolder.Equals(oldFolder, StringComparison.OrdinalIgnoreCase)) return 0;
        if (Path.GetPathRoot(newFolder + "\\")!.TrimEnd('\\').Equals(newFolder, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a folder for your fonts, not a whole drive.");
        if (LibraryService.IsInside(newFolder, oldFolder))
            throw new ArgumentException("The new font folder can't be inside the current one.");
        if (LibraryService.IsInside(oldFolder, newFolder))
            throw new ArgumentException("The new font folder can't contain the current one. Choose a folder beside it, or a new folder.");
        if (LibraryService.IsInside(DataFolder, newFolder))
            throw new ArgumentException("The new font folder can't contain the library database. Choose another folder.");
        Directory.CreateDirectory(newFolder);

        var active = Database.GetFaces(new FaceQuery())
            .Where(f => f.Activation is ActivationMode.Temporary or ActivationMode.Permanent && LibraryService.IsInside(f.FilePath, oldFolder))
            .GroupBy(f => f.Activation).ToDictionary(g => g.Key, g => (IReadOnlyCollection<long>)g.Select(f => f.Id).ToList());
        foreach (var ids in active.Values) Activation.Deactivate(ids);
        int count;
        try
        {
            count = Directory.Exists(oldFolder) ? Directory.GetFiles(oldFolder, "*", SearchOption.AllDirectories).Length : 0;
            var renamed = Directory.Exists(oldFolder) ? MoveTree(oldFolder, newFolder, progress) : new Dictionary<string, string>();
            Database.InTransaction(() =>
            {
                Database.RebasePaths(oldFolder + "\\", newFolder + "\\");
                foreach (var (wanted, actual) in renamed) Database.ReplaceFilePath(wanted, actual);
                Database.SetSetting(FontFolderSetting, newFolder.Equals(DefaultFontFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? "" : newFolder);
            });
            Library.VaultRoot = newFolder;
            try { RewriteManifests(Library.DeletedRoot, oldFolder, newFolder); } // only notes for people; the move is done
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        finally
        {
            foreach (var (mode, ids) in active) Activation.Activate(ids, mode);
        }
        return count;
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
            copy.SetSetting(FontFolderSetting, ""); // its own font folder, beside it, never this one's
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
