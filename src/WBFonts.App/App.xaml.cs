using System.Windows;
using WBFonts.Core;
using WBFonts.Core.Library;

namespace WBFonts.App;

public partial class App : Application
{
    private const string InstanceName = "WBFonts.SingleInstance.v1";
    private Mutex? _mutex;
    private EventWaitHandle? _showSignal;
    private TrayIcon? _tray;
    private MainWindow? _window;

    /// <summary>
    /// True when a test or the screenshot tool hosts these windows rather than WBFonts.exe itself. Then WBFonts never starts up
    /// by itself (which would open the real library), checks for updates or offers the Adobe plug-ins.
    /// </summary>
    public static readonly bool Hosted = IsHosted(System.Reflection.Assembly.GetEntryAssembly());

    /// <param name="entry">The program that was started. For WBFonts.exe it is this assembly, whatever started it and with whatever arguments.</param>
    public static bool IsHosted(System.Reflection.Assembly? entry) => entry != typeof(App).Assembly;

    /// <summary>The open library database's engine; null while none is open.</summary>
    public Engine? Engine { get; private set; }
    private StartWindow? _start;

    /// <summary>
    /// Opens a library database (creating it when the file does not exist) in place of the open one, whose
    /// fonts are taken out of Windows first. <paramref name="seedSettings"/> are copied into a new database
    /// so it keeps the look and preferences of the one it replaces. Returns false, after saying why, if it
    /// could not be opened; the open database then stays open.
    /// </summary>
    public bool OpenCatalogue(string path, bool show = true, Window? owner = null, IReadOnlyDictionary<string, string>? seedSettings = null)
    {
        path = System.IO.Path.GetFullPath(path);
        if (Engine is not null && Engine.CataloguePath.Equals(path, StringComparison.OrdinalIgnoreCase)) { ShowWindow(); return true; }
        if (System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 0 && !WBFonts.Core.Data.Database.IsCatalogue(path))
        {
            Msg.Show(owner ?? (Window?)_window ?? _start, $"{path}\n\nThis file is not a WBFonts library database.", "Open library database", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        Engine next;
        WBFonts.Core.Engine.AppVersion = WBFonts.Core.Updates.UpdateService.CurrentVersion;
        try { next = new Engine(cataloguePath: path); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            Msg.Show(owner ?? (Window?)_window ?? _start, $"WBFonts could not open the library database\n{path}\n\n{ex.Message}", "Open library database", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (seedSettings is not null)
        {
            var existing = next.Database.GetSettings();
            foreach (var (key, value) in seedSettings)
                if (!existing.ContainsKey(key) && !key.StartsWith("activation.", StringComparison.Ordinal) && !key.StartsWith("google.", StringComparison.Ordinal)
                    && !key.StartsWith("sync.", StringComparison.Ordinal) // sharing belongs to one database and its font folder
                    && key != WBFonts.Core.Engine.FontFolderSetting) // each database has its own font folder
                    next.Database.SetSetting(key, value);
        }

        CloseCurrent();
        Engine = next;
        CatalogueRegistry.SetCurrent(path);
        Engine.EnsureDefaultLibrary();
        Theme.Apply(Engine.Database.GetSetting(PreferencesWindow.ThemeKey), Engine.Database.GetSetting(PreferencesWindow.AccentKey));
        // Fonts that should be active are loaded again here: once per sign-in, or when this database was closed earlier.
        var restored = Engine.Activation.RestoreSession();
        // Google Fonts downloads used to live in the font folder; they are this PC's own, so they move out beside the database.
        try { Engine.MoveGoogleDownloadsOutOfFontFolder(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { }

        _window = new MainWindow(Engine);
        _start?.CloseQuietly();
        _start = null;
        if (restored.Issues.Count > 0)
            _window.ShowStatus($"{restored.Issues.Count} font(s) could not be re-activated — see Problem fonts.");
        else if (restored.FilesChanged > 0)
            _window.ShowStatus($"Opened {Engine.CatalogueName}; {restored.FilesChanged:N0} font file(s) active again.");
        if (show) ShowWindow();
        _window.BeginBackgroundRefresh();
        StartBridge();
        return true;
    }

    /// <summary>Closes the open library database: its fonts leave Windows, and WBFonts shows its start window.</summary>
    public void CloseCatalogue()
    {
        CloseCurrent();
        CatalogueRegistry.SetCurrent(null);
        ShowStart();
    }

    // The local connection Adobe plug-ins use to activate a document's fonts; see WBFonts.Core.Bridge.FontBridge.
    private WBFonts.Core.Bridge.FontBridge? _bridge;

    private void StartBridge()
    {
        if (Engine is null) return;
        try
        {
            // bridge.json always goes in the main data folder, wherever the open library database is, so plug-ins can find it.
            _bridge = new WBFonts.Core.Bridge.FontBridge(Engine.Finder, WBFonts.Core.Engine.DefaultDataFolder);
            _bridge.Activated += activation => Dispatcher.BeginInvoke(() => _window?.OnBridgeActivated(activation));
            _bridge.Start();
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or System.IO.IOException or UnauthorizedAccessException)
        {
            _bridge = null; // another program holds the ports; the rest of WBFonts works without it
        }
    }

    private void CloseCurrent()
    {
        _bridge?.Dispose();
        _bridge = null;
        if (Engine is null) return;
        FinishSharing();
        try { Engine.Activation.UnloadAll(); }
        catch (Exception ex) when (ex is System.IO.IOException or Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException) { }
        _window?.CloseForExit();
        _window = null;
        Engine.Dispose();
        Engine = null;
    }

    /// <summary>Writes down, for the user's other computers, whatever changed here since the last pass, before the database closes.</summary>
    private void FinishSharing()
    {
        if (Engine is null) return;
        try
        {
            Engine.StopSharing();
            // Closing is no time to ask, or to take many fonts out unasked: large removals wait for the next start.
            Engine.Sharing.ConfirmRemoval = _ => false;
            if (Engine.Sharing.Enabled) Engine.SyncNow(scan: false);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException or InvalidOperationException) { }
    }

    private void ShowStart()
    {
        Theme.Apply(null, null);
        _start ??= new StartWindow();
        _start.Show();
        if (_start.WindowState == WindowState.Minimized) _start.WindowState = WindowState.Normal;
        _start.Activate();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (Hosted) return;
        base.OnStartup(e);
        bool background = e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase);

        // Started elevated by WBFonts itself to switch fonts installed for all users; do that one job and leave.
        if (e.Args.Length == 3 && e.Args[0] == SystemFontsArgument)
        {
            Shutdown(RunSystemFontsHelper(e.Args[1], e.Args[2]));
            return;
        }

        // One WBFonts per user session: a second launch just brings the first one forward.
        _mutex = new Mutex(true, InstanceName, out bool first);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + ".Show");
        if (!first && e.Args.Contains(RestartedArgument))
        {
            // WBFonts restarted itself (after scheduling a restore); wait for the old copy to finish closing.
            try { first = _mutex.WaitOne(TimeSpan.FromSeconds(20)); }
            catch (AbandonedMutexException) { first = true; }
        }
        if (!first)
        {
            if (!background) _showSignal.Set();
            Shutdown();
            return;
        }

        bool reporting = false;
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            if (reporting) return; // a message box pumps messages; never stack one error report on another
            reporting = true;
            try { Msg.Show(_window, "WBFonts ran into a problem:\n\n" + args.Exception.Message, "WBFonts"); }
            finally { reporting = false; }
        };

        // The library database to open: the one open when WBFonts last ran, or none if it was closed.
        string? current = null, unread = null;
        try { current = CatalogueRegistry.Current; }
        catch (System.IO.IOException ex) { unread = ex.Message; }
        string restoreFolder = System.IO.Path.GetDirectoryName(current ?? CatalogueRegistry.DefaultCatalogue)!;
        // A restore waits for the next start when it isn't known which database it is for.
        var pendingRestore = unread is null ? ArchiveService.RunPendingRestore(restoreFolder) : null;
        if (pendingRestore is { Result: not null })
            current = System.IO.Path.Combine(restoreFolder, CatalogueRegistry.DefaultFileName); // a restore always writes wbfonts.db there

        // Windows shutting down, or Setup replacing the program, must really close it rather than hide it in the tray.
        SessionEnding += (_, _) => ExitApplication();
        // A background launch needs its icon immediately. For a visible launch, let WPF
        // draw the window before initializing Windows Forms and the notification menu.
        if (background || current is null) EnsureTray();
        else Dispatcher.InvokeAsync(EnsureTray, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var waiter = new Thread(() =>
        {
            while (_showSignal.WaitOne()) Dispatcher.BeginInvoke(ShowWindow);
        }) { IsBackground = true, Name = "show-signal" };
        waiter.Start();

        if (current is null || !OpenCatalogue(current, show: !background || pendingRestore is not null))
        {
            ShowStart();
            if (unread is not null) Msg.Show(_start, unread, "Open library database", MessageBoxButton.OK, MessageBoxImage.Warning);
            if (pendingRestore is { Result: null } failed) SayRestoreFailed(_start, failed.Error);
            return;
        }
        if (pendingRestore is { } restore)
        {
            if (restore.Result is { } r)
                Msg.Show(_window, $"Restored {r.Faces:N0} fonts from the archive." +
                    (r.MissingFiles > 0 ? $"\n\n{r.MissingFiles:N0} font files the archive refers to are not on this computer; see Problem fonts." : "") +
                    (r.BackupFolder is null ? "" : $"\n\nThe catalog and vault that were here before were moved to:\n{r.BackupFolder}"), "Restore from archive");
            else SayRestoreFailed(_window, restore.Error);
        }
    }

    private static void SayRestoreFailed(Window? owner, string? error) =>
        Msg.Show(owner, "The archive could not be restored, and nothing was changed:\n\n" + error, "Restore from archive");

    public const string SystemFontsArgument = "--system-fonts", RestartedArgument = "--restarted";

    /// <summary>Turns the fonts listed in a file off or on, for the elevated copy of WBFonts. Returns 0 on success.</summary>
    private static int RunSystemFontsHelper(string mode, string listFile)
    {
        try
        {
            var paths = System.IO.File.ReadAllLines(listFile).Where(l => l.Length > 0).ToList();
            var switcher = new WBFonts.Core.Sources.SystemFontSwitch(new WBFonts.Core.Sources.WindowsFontRegistry(), new WBFonts.Core.Activation.GdiFontLoader());
            var result = mode == "off" ? switcher.TurnOff(paths) : switcher.TurnOn(paths);
            return result.NeedElevation.Count == 0 ? 0 : 2;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException) { return 1; }
    }

    /// <summary>Closes this copy and starts a fresh one, which waits for this one to finish closing.</summary>
    public void Restart()
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, RestartedArgument) { UseShellExecute = false });
        ExitApplication();
    }

    private void ShowWindow()
    {
        if (_window is null) { ShowStart(); return; }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void EnsureTray()
    {
        if (!Dispatcher.HasShutdownStarted)
            _tray ??= new TrayIcon(ShowWindow, () => _window?.DeactivateAll(), ExitApplication);
    }

    public void SetTrayStatus(string text)
    {
        EnsureTray();
        _tray?.SetStatus(text);
    }

    public void Notify(string title, string text)
    {
        EnsureTray();
        _tray?.Notify(title, text);
    }

    public void ExitApplication()
    {
        _tray?.Dispose();
        _tray = null;
        _window?.CloseForExit();
        _start?.CloseQuietly();
        FinishSharing();
        Engine?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
