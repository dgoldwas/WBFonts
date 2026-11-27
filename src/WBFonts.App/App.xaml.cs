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

    public Engine Engine { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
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

        var pendingRestore = ArchiveService.RunPendingRestore(Engine.DefaultDataFolder);

        try { Engine = new Engine(); }
        catch (Exception ex)
        {
            MessageBox.Show("WBFonts could not open its font catalogue:\n\n" + ex.Message, "WBFonts", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }
        Engine.EnsureDefaultLibrary();
        Theme.Apply(Engine.Database.GetSetting(SettingsWindow.ThemeKey), Engine.Database.GetSetting(SettingsWindow.AccentKey));
        // Windows shutting down, or Setup replacing the program, must really close it rather than hide it in the tray.
        SessionEnding += (_, _) => ExitApplication();

        // Fonts that should stay active are loaded again here, once per sign-in.
        var restored = Engine.Activation.RestoreSession();

        _window = new MainWindow(Engine);
        _tray = new TrayIcon(ShowWindow, () => _window.DeactivateAll(), ExitApplication);
        if (restored.Issues.Count > 0)
            _window.ShowStatus($"{restored.Issues.Count} font(s) could not be re-activated — see Problem fonts.");

        var waiter = new Thread(() =>
        {
            while (_showSignal.WaitOne()) Dispatcher.BeginInvoke(ShowWindow);
        }) { IsBackground = true, Name = "show-signal" };
        waiter.Start();

        if (!background || pendingRestore is not null) ShowWindow();
        _window.BeginBackgroundRefresh();
        if (pendingRestore is { } restore)
        {
            if (restore.Result is { } r)
                Msg.Show(_window, $"Restored {r.Faces:N0} fonts from the archive." +
                    (r.MissingFiles > 0 ? $"\n\n{r.MissingFiles:N0} font files the archive refers to are not on this computer; see Problem fonts." : "") +
                    (r.BackupFolder is null ? "" : $"\n\nThe catalogue and vault that were here before were moved to:\n{r.BackupFolder}"), "Restore from archive");
            else Msg.Show(_window, "The archive could not be restored, and nothing was changed:\n\n" + restore.Error, "Restore from archive");
        }
    }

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
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public void SetTrayStatus(string text) => _tray?.SetStatus(text);

    public void ExitApplication()
    {
        _tray?.Dispose();
        _tray = null;
        _window?.CloseForExit();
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
