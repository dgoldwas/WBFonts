using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using WBFonts.Core;

namespace WBFonts.App;

public sealed record RecentCatalogue(string Name, string Path)
{
    public override string ToString() => Name; // what screen readers announce for the list item
}

/// <summary>Shown while no library database is open. Closing it exits WBFonts.</summary>
public partial class StartWindow : Window
{
    private bool _quiet;

    public StartWindow()
    {
        InitializeComponent();
        WindowFrame.Attach(this, Root, MinimizeButton, null, CloseButton, 44);
        WindowPlacement.Track(this, "Start");
        var recent = CatalogueRegistry.Recent.Select(p => new RecentCatalogue(CatalogueRegistry.DisplayName(p), p)).ToList();
        // The original database is always offered while it exists, even if it was never opened from a file.
        if (File.Exists(CatalogueRegistry.DefaultCatalogue) && !recent.Any(r => r.Path.Equals(CatalogueRegistry.DefaultCatalogue, StringComparison.OrdinalIgnoreCase)))
            recent.Add(new RecentCatalogue(CatalogueRegistry.DisplayName(CatalogueRegistry.DefaultCatalogue), CatalogueRegistry.DefaultCatalogue));
        RecentList.ItemsSource = recent;
        RecentLabel.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Closes the window without exiting WBFonts, once a database has been opened.</summary>
    public void CloseQuietly() { _quiet = true; Close(); }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_quiet) Dispatcher.BeginInvoke(() => ((App)Application.Current).ExitApplication());
    }

    private void OnNew(object sender, RoutedEventArgs e) => CatalogueCommands.New(this);
    private void OnOpen(object sender, RoutedEventArgs e) => CatalogueCommands.Open(this);

    private void OnRecent(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path }) CatalogueCommands.OpenPath(this, path);
    }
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

    /// <summary>Says what happens to the open database's active fonts before it is closed or swapped out. False when cancelled.</summary>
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
