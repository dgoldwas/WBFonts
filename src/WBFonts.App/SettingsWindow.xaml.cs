using System.Windows;
using System.Windows.Controls;
using WBFonts.Core.Data;

namespace WBFonts.App;

/// <summary>Theme, accent, the font folder and the font-handling switches. Every change applies and is saved at once.</summary>
public partial class SettingsWindow : Window
{
    public const string ThemeKey = "ui.theme", AccentKey = "ui.accent", CopyKey = "import.copyToVault";

    private readonly Database _db;
    private readonly WBFonts.Core.Sources.GooglePreviews? _previews;
    private readonly Action? _clearPreviews;
    private readonly Func<string, Task<string?>>? _moveFontFolder;
    private readonly WBFonts.Core.Sharing.SharedLibrary? _sharing;
    private readonly Action<bool>? _setSharing;
    private readonly Func<Task<WBFonts.Core.Sharing.SyncReport?>>? _syncNow;
    private string _fontFolder;
    private bool _loading = true;

    /// <param name="moveFontFolder">Moves the font folder to the folder given; returns the font folder afterwards, or null if it didn't move.</param>
    /// <param name="setSharing">Turns sharing the library through the font folder on or off.</param>
    /// <param name="syncNow">Runs a sharing pass now and returns what it did, or null if it couldn't run.</param>
    public SettingsWindow(Database db, string fontFolder, Func<string, Task<string?>>? moveFontFolder = null,
        WBFonts.Core.Sources.GooglePreviews? previews = null, Action? clearPreviews = null,
        WBFonts.Core.Sharing.SharedLibrary? sharing = null, Action<bool>? setSharing = null, Func<Task<WBFonts.Core.Sharing.SyncReport?>>? syncNow = null)
    {
        _db = db;
        _sharing = sharing;
        _setSharing = setSharing;
        _syncNow = syncNow;
        _fontFolder = fontFolder;
        _moveFontFolder = moveFontFolder;
        _previews = previews;
        _clearPreviews = clearPreviews;
        InitializeComponent();
        FontFolderText.Text = fontFolder;
        ChangeFontFolderButton.IsEnabled = moveFontFolder is not null;
        WindowFrame.Attach(this, Root, null, null, CloseButton, 52);

        (Theme.Mode switch { "System" => ThemeSystem, "Light" => ThemeLight, _ => ThemeDark }).IsChecked = true;
        foreach (var tint in Theme.Tints)
        {
            var pick = new RadioButton
            {
                GroupName = "Accent", Content = tint.Name, Tag = tint.Name, Background = Theme.Swatch(tint),
                Style = (Style)FindResource("TintPill"), IsChecked = tint == Theme.CurrentTint,
            };
            pick.Checked += (_, _) => Apply(Theme.Mode, tint.Name);
            TintPicks.Children.Add(pick);
        }
        AutoStartBox.IsChecked = Shell.StartsAtSignIn;
        CopyBox.IsChecked = CopiesToVault(db);
        SearchFolderBox.IsChecked = db.GetSetting(WBFonts.Core.Library.FontFolderLookup.EnabledSetting) != "false";
        ShowPreviewUsage();
        ShowSharing();
        _loading = false;
    }

    /// <summary>Whether the library is shared, and which other computers have been heard from.</summary>
    private void ShowSharing(string? lastPass = null)
    {
        if (_sharing is null || _setSharing is null) { SharingPanel.Visibility = Visibility.Collapsed; return; }
        bool on = _sharing.Enabled;
        SharingBox.IsChecked = on;
        SharingStatusPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        var peers = _sharing.Peers;
        string heard = peers.Count == 0
            ? "No other computer has been heard from yet. Turn this on in WBFonts on the other computer too, then let your sync program run."
            : string.Join("\n", peers.Select(p => $"{p.Name}: {p.Fonts:N0} fonts, last heard {p.Written.ToLocalTime():g}" + (p.Problem is null ? "" : ". " + p.Problem)));
        SharingText.Text = (lastPass is null ? "" : lastPass + "\n") + heard;
    }

    private void Sharing_Click(object sender, RoutedEventArgs e)
    {
        if (_sharing is null || _setSharing is null) return;
        _setSharing(SharingBox.IsChecked == true);
        ShowSharing();
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        if (_syncNow is null) return;
        SyncNowButton.IsEnabled = false;
        try
        {
            var report = await _syncNow();
            ShowSharing(report?.Describe() ?? "WBFonts is busy with something else; try again in a moment.");
        }
        finally { SyncNowButton.IsEnabled = true; }
    }

    private void ShowPreviewUsage()
    {
        if (_previews is null) { PreviewsPanel.Visibility = Visibility.Collapsed; return; }
        var (files, bytes) = _previews.Usage();
        PreviewsText.Text = files == 0 ? "No previews kept."
            : $"{files:N0} previews kept, {bytes / 1048576.0:N1} MB. Each is a few kilobytes and is fetched again when needed.";
        ClearPreviewsButton.IsEnabled = files > 0;
    }

    private void ClearPreviews_Click(object sender, RoutedEventArgs e)
    {
        _clearPreviews?.Invoke();
        ShowPreviewUsage();
    }

    /// <summary>Whether added fonts are copied into the vault; on unless the user turned it off.</summary>
    public static bool CopiesToVault(Database db) => db.GetSetting(CopyKey) != "false";

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loading && sender is RadioButton { Tag: string mode }) Apply(mode, Theme.CurrentTint.Name);
    }

    private void Apply(string mode, string accent)
    {
        if (_loading) return;
        Theme.Apply(mode, accent);
        _db.SetSetting(ThemeKey, Theme.Mode);
        _db.SetSetting(AccentKey, Theme.CurrentTint.Name);
    }

    private void OpenFontFolder_Click(object sender, RoutedEventArgs e)
    {
        System.IO.Directory.CreateDirectory(_fontFolder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_fontFolder) { UseShellExecute = true });
    }

    private async void ChangeFontFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_moveFontFolder is null) return;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the font folder" };
        if (System.IO.Directory.Exists(_fontFolder)) dialog.InitialDirectory = System.IO.Path.GetDirectoryName(_fontFolder);
        if (dialog.ShowDialog(this) != true) return;
        ChangeFontFolderButton.IsEnabled = false;
        try
        {
            if (await _moveFontFolder(dialog.FolderName) is { } moved) FontFolderText.Text = _fontFolder = moved;
            ShowSharing(); // the new folder may hold a shared library the user just chose to join
        }
        finally { ChangeFontFolderButton.IsEnabled = true; }
    }

    private void AutoStart_Click(object sender, RoutedEventArgs e) => Shell.StartsAtSignIn = AutoStartBox.IsChecked == true;

    private void Copy_Click(object sender, RoutedEventArgs e) => _db.SetSetting(CopyKey, CopyBox.IsChecked == true ? "true" : "false");

    private void SearchFolder_Click(object sender, RoutedEventArgs e) =>
        _db.SetSetting(WBFonts.Core.Library.FontFolderLookup.EnabledSetting, SearchFolderBox.IsChecked == true ? "true" : "false");

    private void Done_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Shows the page for the tab picked; the others stay laid out (Hidden) so the window keeps its height.</summary>
    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (AppearancePage is null || FolderPage is null || FontsPage is null) return;
        AppearancePage.Visibility = sender == TabAppearance ? Visibility.Visible : Visibility.Hidden;
        FolderPage.Visibility = sender == TabFolder ? Visibility.Visible : Visibility.Hidden;
        FontsPage.Visibility = sender == TabFonts ? Visibility.Visible : Visibility.Hidden;
    }
}
