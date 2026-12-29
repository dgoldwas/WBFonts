using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WBFonts.Core;
using WBFonts.Core.Activation;
using WBFonts.Core.Library;
using WBFonts.Core.Sources;

namespace WBFonts.App;

public sealed record RecentCatalogue(string Name, string Path)
{
    public override string ToString() => Name; // what screen readers announce for the list item
}

/// <summary>
/// Shown while no library database is open, with the main window's top bar and menus: commands that need a database are grayed
/// out, and the rest work. Closing it exits WBFonts.
/// </summary>
public partial class StartWindow : Window
{
    private bool _quiet, _closed;
    private string? _working; // what a command from the menus is doing now
    private readonly UpdateFlow _updates;

    internal UpdateSource Updates { get => _updates.Source; set => _updates.Source = value; }
    /// <summary>Windows' own fonts, or a stand-in in tests.</summary>
    internal Func<SystemFontSwitch> WindowsFonts { get; init; } = () => new SystemFontSwitch(new WindowsFontRegistry(), new GdiFontLoader());

    public StartWindow()
    {
        InitializeComponent();
        WindowFrame.Attach(this, Root, MinimizeButton, MaximizeButton, CloseButton, 40, exactCaption: true);
        WindowPlacement.Track(this, "Start");
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Help, (_, _) => HelpCommands.Show(this)));
        var recent = CatalogueRegistry.Recent.Select(p => new RecentCatalogue(CatalogueRegistry.DisplayName(p), p)).ToList();
        // The original database is always offered while it exists, even if it was never opened from a file.
        if (File.Exists(CatalogueRegistry.DefaultCatalogue) && !recent.Any(r => r.Path.Equals(CatalogueRegistry.DefaultCatalogue, StringComparison.OrdinalIgnoreCase)))
            recent.Add(new RecentCatalogue(CatalogueRegistry.DisplayName(CatalogueRegistry.DefaultCatalogue), CatalogueRegistry.DefaultCatalogue));
        RecentList.ItemsSource = recent;
        RecentLabel.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _updates = new UpdateFlow(this, UpdateButton, UpdateButtonText, () => _working);
        if (_updates.StartChecks() is { } failure) ShowStatus(failure);
    }

    /// <summary>Closes the window without exiting WBFonts, once a database has been opened.</summary>
    public void CloseQuietly() { _quiet = true; Close(); }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_quiet) Dispatcher.BeginInvoke(() => ((App)Application.Current).ExitApplication());
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _updates.Stop();
        base.OnClosed(e);
    }

    private void ShowStatus(string? text)
    {
        StatusText.Text = text ?? "";
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnRecent(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path }) CatalogueCommands.OpenPath(this, path);
    }

    // ---- the menus --------------------------------------------------------------

    private void OnNewCatalogue(object sender, RoutedEventArgs e) => CatalogueCommands.New(this);
    private void OnOpenCatalogue(object sender, RoutedEventArgs e) => CatalogueCommands.Open(this);
    private void OnFileMenuOpened(object sender, RoutedEventArgs e) => CatalogueCommands.FillRecentMenu(this, RecentMenu);
    private void OnArchiveRestore(object sender, RoutedEventArgs e) => CatalogueCommands.Restore(this);
    private void OnExit(object sender, RoutedEventArgs e) => ((App)Application.Current).ExitApplication();

    private async void OnInstallAdobePlugins(object sender, RoutedEventArgs e)
    {
        if (_working is not null || AdobePluginCommands.Choose(this) is not { } hosts) return;
        try { await AdobePluginCommands.InstallAsync(this, hosts, text => ShowStatus(_working = text), () => _closed, text => { _working = null; ShowStatus(text); }); }
        finally { _working = null; }
    }

    private async void OnWindowsFontsRestore(object sender, RoutedEventArgs e)
    {
        if (_working is not null) return;
        ShowStatus(_working = "Turning fonts on…");
        string said;
        try
        {
            var result = await Task.Run(() => WindowsFonts().TurnOnAll());
            var (elevated, canceled) = await WindowsFontCommands.ElevateAsync(result.NeedElevation, off: false);
            int changed = result.Changed + elevated;
            said = changed == 0 && result.NeedElevation.Count == 0 ? "No Windows fonts are turned off."
                : $"{changed:N0} Windows font file(s) turned back on." + (canceled ? $" {result.NeedElevation.Count:N0} need an administrator's approval, which was not given." : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            said = "The fonts could not be turned back on: " + ex.Message;
        }
        finally { _working = null; }
        if (!_closed) ShowStatus(said);
    }

    private void OnCheckForUpdates(object sender, RoutedEventArgs e) => _updates.CheckNow();
    private void OnUpdate(object sender, RoutedEventArgs e) => _updates.OnPill();
    private void OnHelpFaq(object sender, RoutedEventArgs e) => HelpCommands.Show(this, HelpContent.FaqAnchor);
    private void OnHelpShortcuts(object sender, RoutedEventArgs e) => HelpCommands.Show(this, HelpContent.ShortcutsAnchor);
    private void OnReportProblem(object sender, RoutedEventArgs e) => HelpLinks.ReportProblem();
    private void OnWhatsNew(object sender, RoutedEventArgs e) => HelpLinks.Open(HelpLinks.Changelog);
    private void OnOpenGitHub(object sender, RoutedEventArgs e) => HelpLinks.Open(HelpLinks.Repository);
    private void OnOpenWarmButter(object sender, RoutedEventArgs e) => HelpLinks.Open(HelpLinks.WarmButter);
    private void OnOpenDataFolder(object sender, RoutedEventArgs e) => HelpCommands.OpenFolder(Engine.DefaultDataFolder);
    private void OnAbout(object sender, RoutedEventArgs e) => HelpCommands.About(this);
}

/// <summary>New, open, switch and close for library databases, shared by the main and start windows.</summary>
public static class CatalogueCommands
{
    private const string Filter = "WBFonts library database (*.wbfonts;*.db)|*.wbfonts;*.db|All files|*.*";
    private static App App => (App)Application.Current;

    public static void New(Window owner)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "New library database", Filter = "WBFonts library database (*.wbfonts)|*.wbfonts", DefaultExt = CatalogueRegistry.Extension,
            FileName = "Fonts" + CatalogueRegistry.Extension, OverwritePrompt = true, AddExtension = true,
            InitialDirectory = InitialFolder(),
        };
        if (dialog.ShowDialog(owner) != true) return;
        string path = Path.GetFullPath(dialog.FileName);
        if (App.Engine?.CataloguePath.Equals(path, StringComparison.OrdinalIgnoreCase) == true)
        {
            Msg.Show(owner, "That library database is the one open now. Choose another name for the new one.", "New library database");
            return;
        }
        if (!ConfirmLeave(owner, "New library database")) return;
        if (File.Exists(path))
        {
            try { Engine.DeleteCatalogueFiles(path); } // the save dialog has already asked about replacing it
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Msg.Show(owner, "The existing file could not be replaced:\n\n" + ex.Message, "New library database");
                return;
            }
        }
        // A new database starts empty but keeps this one's look and preferences.
        App.OpenCatalogue(path, owner: owner, seedSettings: App.Engine?.Database.GetSettings());
    }

    public static void Open(Window owner)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Open library database", Filter = Filter, InitialDirectory = InitialFolder() };
        if (dialog.ShowDialog(owner) == true) OpenPath(owner, dialog.FileName);
    }

    public static void OpenPath(Window owner, string path)
    {
        if (!File.Exists(path))
        {
            Msg.Show(owner, $"{path}\n\nThis library database is no longer there.", "Open library database");
            CatalogueRegistry.Forget(path);
            return;
        }
        if (App.Engine?.CataloguePath.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) == true) return;
        if (!ConfirmLeave(owner, "Open library database")) return;
        App.OpenCatalogue(path, owner: owner);
    }

    public static void Close(Window owner)
    {
        if (!ConfirmLeave(owner, "Close library database")) return;
        App.CloseCatalogue();
    }

    /// <summary>File › Open recent: the databases opened lately, other than the open one.</summary>
    public static void FillRecentMenu(Window owner, MenuItem menu)
    {
        menu.Items.Clear();
        foreach (string path in CatalogueRegistry.Recent.Where(p => !p.Equals(App.Engine?.CataloguePath, StringComparison.OrdinalIgnoreCase)))
        {
            var item = new MenuItem { Header = CatalogueRegistry.DisplayName(path).Replace("_", "__"), ToolTip = path };
            item.Click += (_, _) => OpenPath(owner, path);
            menu.Items.Add(item);
        }
        menu.IsEnabled = menu.Items.Count > 0;
    }

    /// <summary>File › Restore from archive. With no database open, it puts the archive in the default data folder.</summary>
    public static void Restore(Window owner)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Restore from archive", Filter = "WBFonts archive|*.wbfonts|All files|*.*" };
        if (dialog.ShowDialog(owner) == true) RestoreFrom(owner, dialog.FileName, App.Engine, App.Restart);
    }

    internal static void RestoreFrom(Window owner, string archive, Engine? engine, Action restart)
    {
        ArchiveManifest manifest;
        try { manifest = ArchiveService.ReadManifest(archive); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or System.Text.Json.JsonException)
        {
            Msg.Show(owner, "That file cannot be restored:\n\n" + ex.Message, "Restore from archive");
            return;
        }
        string holds = $"This archive holds {manifest.Faces:N0} fonts, saved {DateTime.Parse(manifest.Created, null, System.Globalization.DateTimeStyles.RoundtripKind).ToLocalTime():f}.\n\n";
        string text = engine is not null
            ? holds + $"Restoring replaces what WBFonts has now ({engine.Database.GetCounts().Faces:N0} fonts). The current catalog and vault are not deleted; they are moved to a Backup folder inside the WBFonts data folder.\n\n" +
              "All fonts are deactivated first, and WBFonts restarts to finish."
            : holds + "Restoring makes it the default library database. If there is one already, it and its vault are not deleted; they are moved to a Backup folder inside the WBFonts data folder.\n\n" +
              "WBFonts restarts to finish.";
        if (Dialogs.Choose(owner, "Restore from archive", text, "Restore and restart") != 0) return;
        engine?.Activation.DeactivateAll();
        string folder = engine?.DataFolder ?? Engine.DefaultDataFolder;
        Directory.CreateDirectory(folder);
        ArchiveService.SchedulePendingRestore(folder, archive);
        // At the next start the restore is looked for beside the current database, or in the default folder when there is none.
        if (engine is null) CatalogueRegistry.SetCurrent(null);
        restart();
    }

    /// <summary>Says what happens to the open database's active fonts before it is closed or swapped out. False when canceled.</summary>
    private static bool ConfirmLeave(Window owner, string title)
    {
        if (App.Engine is not { } engine) return true;
        int active = engine.Database.GetManagedActiveFiles().Count;
        if (active == 0) return true;
        return Dialogs.Choose(owner, title,
            $"{active:N0} font file(s) are active from \"{engine.CatalogueName}\". They are deactivated while it is closed, and come back when you open it again.",
            "Continue") == 0;
    }

    private static string InitialFolder() =>
        App.Engine is { } e ? e.DataFolder : Path.GetDirectoryName(CatalogueRegistry.DefaultCatalogue)!;
}
