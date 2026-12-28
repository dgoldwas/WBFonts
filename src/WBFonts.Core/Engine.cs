using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Import;
using WBFonts.Core.Library;
using WBFonts.Core.Sharing;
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
    /// <summary>The catalogue setting holding the font folder chosen in Preferences; empty or missing means the default beside the catalogue.</summary>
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
    /// <summary>Verify database and Verify font folder.</summary>
    public VerifyService Verify { get; }
    public FontFixService Fixes { get; }
    public SystemFontSwitch SystemSwitch { get; }
    /// <summary>Sharing this library with the user's other computers through the font folder.</summary>
    public SharedLibrary Sharing { get; }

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
        Library.OwnedFolders.Add(GoogleFolderFor(CataloguePath));
        Sharing = new SharedLibrary(Database, Library, Activation, AppVersion);
        // In a shared font folder, fonts are loaded from copies of their own, so the folder's files are never held open.
        Activation.CopiesFolder = SiblingFolder(CataloguePath, "Active fonts");
        Activation.UsesPrivateCopy = path => Sharing.Enabled && Library.IsInFontFolder(path);
        PostScript = new PostScriptService(Database, Activation, Library);
        Finder = new FontFinder(Database, Activation);
        Finder.FontFolder = new FontFolderLookup(Database, Library, EnsureDefaultLibrary);
        Relink = new RelinkService(Database, Library, Activation);
        // Only the real Windows loader can say whether Windows accepts a font; tests' fake loader can't.
        Verify = new VerifyService(Database, Library, Activation, loader is GdiFontLoader ? GdiFontLoader.CanLoadPrivately : null);
        Fixes = new FontFixService(Database, Library, Activation);
        SystemSwitch = new SystemFontSwitch(fontRegistry, loader);
        SystemFonts = new SystemFontsSource(Database, fontRegistry);
        AdobeFonts = new AdobeFontsSource(Database, adobeSyncRoot);
        GoogleFonts = new GoogleFontsSource(Database, Library, folder: GoogleFolderFor(CataloguePath));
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

    /// <summary>The running program's version, written into this computer's shared-library state.</summary>
    public static string AppVersion { get; set; } = Updates.UpdateService.CurrentVersion;

    /// <summary>A folder beside a catalogue for its own use: "Google Fonts" beside the original <c>wbfonts.db</c>, "&lt;name&gt; Google Fonts" beside any other.</summary>
    private static string SiblingFolder(string cataloguePath, string name)
    {
        string full = Path.GetFullPath(cataloguePath);
        string folder = Path.GetDirectoryName(full)!;
        return Path.GetFileName(full).Equals(CatalogueRegistry.DefaultFileName, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(folder, name)
            : Path.Combine(folder, Path.GetFileNameWithoutExtension(full) + " " + name);
    }

    /// <summary>Where a catalogue keeps Google Fonts downloads: beside it, never in the font folder (which may be shared between computers).</summary>
    public static string GoogleFolderFor(string cataloguePath) => SiblingFolder(cataloguePath, "Google Fonts");

    /// <summary>
    /// Earlier versions downloaded Google fonts into the font folder's "Google Fonts" folder. They are this computer's own
    /// (deactivating one deletes it), so they move out, beside the catalogue. Call once the session's fonts are restored:
    /// active ones are switched off while their files move, then back on. Returns how many files moved.
    /// </summary>
    public int MoveGoogleDownloadsOutOfFontFolder()
    {
        string old = Path.Combine(VaultFolder, "Google Fonts"), now = GoogleFonts.Folder;
        if (old.Equals(now, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(old)) return 0;
        var google = Database.GetLibraries().Where(l => l.Kind == LibraryKind.Google).Select(l => l.Id).ToHashSet();
        var theirs = Database.GetFaces(new FaceQuery { LibraryKind = LibraryKind.Google }).Where(f => LibraryService.IsInside(f.FilePath, old)).ToList();
        // A "Google Fonts" folder that holds none of the downloads is the user's own folder of that name: leave it.
        if (theirs.Count == 0 || google.Count == 0) return 0;
        var active = theirs.Where(f => f.Activation is ActivationMode.Temporary or ActivationMode.Permanent)
            .GroupBy(f => f.Activation).ToDictionary(g => g.Key, g => (IReadOnlyCollection<long>)g.Select(f => f.Id).ToList());
        foreach (var ids in active.Values) Activation.Deactivate(ids);
        int count = 0;
        try
        {
            count = Directory.GetFiles(old, "*", SearchOption.AllDirectories).Length;
            var renamed = MoveTree(old, now);
            Database.InTransaction(() =>
            {
                Database.RebasePaths(old + "\\", now + "\\");
                foreach (var (wanted, actual) in renamed) Database.ReplaceFilePath(wanted, actual);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { count = 0; } // in use: tried again next time
        finally
        {
            foreach (var (mode, ids) in active) Activation.Activate(ids, mode);
        }
        return count;
    }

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
            copy.ResetSharing(); // the copy's own font folder isn't shared with anyone until its owner says so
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
        if (local is not null) return local;
        // The first library is the same library on every computer sharing it, unless that one was deleted along the way.
        bool mainUsed = Database.HasFact("lib", Database.MainLibraryUid) || Database.GetLibraries().Any(l => l.Uid == Database.MainLibraryUid);
        return Database.CreateLibrary("My Fonts", uid: mainUsed ? null : Database.MainLibraryUid);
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

    // ---- sharing the library through the font folder -------------------------

    private FileSystemWatcher? _folderWatcher;
    private Timer? _shareTimer;
    private long _folderChangedAt, _seenVersion = -1, _seenVersionAt, _syncedVersion = -1;
    private int _sharingBusy, _syncRequested;
    private const int FolderQuietMs = 4000, CatalogueQuietMs = 2000;

    /// <summary>Raised on a background thread after a pass that did something: took in another computer's changes, followed the font folder, or wrote this computer's state.</summary>
    public event Action<SyncReport>? LibrarySynced;

    /// <summary>Raised on a background thread while a pass reads or takes in font files.</summary>
    public event Action<ImportProgress>? SharingProgress;

    /// <summary>
    /// Keeps a shared library in step while WBFonts runs: watches the font folder (for files the mirror brings and the
    /// other computers' state) and the catalogue (for changes made here), and runs a pass once each has gone quiet.
    /// Does nothing when the library isn't shared.
    /// </summary>
    public void StartSharing()
    {
        StopSharing();
        if (!Sharing.Enabled) return;
        try
        {
            if (Directory.Exists(VaultFolder))
            {
                var w = new FileSystemWatcher(VaultFolder)
                {
                    IncludeSubdirectories = true, InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                };
                w.Created += OnFolderChange; w.Deleted += OnFolderChange; w.Renamed += OnFolderChange; w.Changed += OnFolderChange;
                w.Error += (_, _) => Interlocked.Exchange(ref _folderChangedAt, Environment.TickCount64); // too much at once to list: just look
                w.EnableRaisingEvents = true;
                _folderWatcher = w;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        Interlocked.Exchange(ref _folderChangedAt, Environment.TickCount64 - FolderQuietMs); // the first tick looks at everything
        _shareTimer = new Timer(_ => ShareTick(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    /// <summary>
    /// Turns sharing this library through the font folder on or off. Turning it on reloads the fonts active from the font
    /// folder out of private copies, so the folder's files are no longer held open; it does not start the background watch
    /// (<see cref="StartSharing"/> does).
    /// </summary>
    public void SetSharing(bool on)
    {
        Sharing.Enabled = on;
        if (!on) { StopSharing(); return; }
        var inPlace = Database.GetManagedActiveFiles().Where(f => f.Loaded is null && Library.IsInFontFolder(f.Path)).ToList();
        foreach (var group in inPlace.GroupBy(f => f.Activation))
        {
            var ids = group.SelectMany(f => Database.GetFacesByFile(f.Id)).Select(f => f.Id).ToList();
            Activation.Deactivate(ids);
            Activation.Activate(ids, group.Key);
        }
    }

    public void StopSharing()
    {
        _shareTimer?.Dispose();
        _shareTimer = null;
        _folderWatcher?.Dispose();
        _folderWatcher = null;
    }

    private void OnFolderChange(object sender, FileSystemEventArgs e)
    {
        // This computer's own state file, and its temporary name while it is written, are no news.
        if (Path.GetFileName(e.FullPath).StartsWith(Database.DeviceId, StringComparison.OrdinalIgnoreCase)) return;
        Interlocked.Exchange(ref _folderChangedAt, Environment.TickCount64);
    }

    private void ShareTick()
    {
        if (Interlocked.CompareExchange(ref _sharingBusy, 1, 0) != 0) return;
        try
        {
            if (!Sharing.Enabled) return;
            long now = Environment.TickCount64;
            long folderAt = Interlocked.Read(ref _folderChangedAt);
            bool folder = folderAt != 0 && now - folderAt >= FolderQuietMs;
            long version = Database.WriteVersion;
            if (version != _seenVersion) { _seenVersion = version; _seenVersionAt = now; }
            bool catalogue = version != _syncedVersion && now - _seenVersionAt >= CatalogueQuietMs;
            bool requested = Interlocked.Exchange(ref _syncRequested, 0) == 1;
            if (!folder && !catalogue && !requested) return;
            if (folder) Interlocked.CompareExchange(ref _folderChangedAt, 0, folderAt);
            RunSync(folder);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // The catalogue was closed under the pass, or the folder went away: the next tick starts afresh.
        }
        finally { Interlocked.Exchange(ref _sharingBusy, 0); }
    }

    private SyncReport RunSync(bool scan)
    {
        var report = Sharing.Sync(scan, new Progress(p => SharingProgress?.Invoke(p)));
        if (report.Deferred) Interlocked.Exchange(ref _folderChangedAt, Environment.TickCount64); // look again when the other program is done
        _syncedVersion = Database.WriteVersion;
        if (report.Ran && (report.CatalogueChanged || report.StateWritten || report.HeardFrom.Count > 0)) LibrarySynced?.Invoke(report);
        return report;
    }

    /// <summary>Has the background watch run a pass (without walking the font folder) on its next tick. Returns at once.</summary>
    public void RequestSync() => Interlocked.Exchange(ref _syncRequested, 1);

    /// <summary>Runs a full pass now, waiting for one already under way. For "Sync now" and for closing.</summary>
    public SyncReport SyncNow(bool scan = true)
    {
        var wait = new SpinWait();
        while (Interlocked.CompareExchange(ref _sharingBusy, 1, 0) != 0) wait.SpinOnce();
        try { return RunSync(scan); }
        finally { Interlocked.Exchange(ref _sharingBusy, 0); }
    }

    /// <summary>Reports straight away on the calling thread; System.Progress would post to whatever context made it.</summary>
    private sealed class Progress(Action<ImportProgress> report) : IProgress<ImportProgress>
    {
        public void Report(ImportProgress value) => report(value);
    }

    public void Dispose()
    {
        StopWatchingAdobeFonts();
        StopSharing();
        _adobeDebounce?.Dispose();
        Database.Dispose();
    }
}
