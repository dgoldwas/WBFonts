using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using WBFonts.Core.Data;
using WBFonts.Core.Library;

namespace WBFonts.App;

/// <summary>
/// Theme, accent, the font folder and the font-handling switches. OK saves every change; Cancel, Esc and the close button
/// save none, and put back the theme and accent, which show in the whole app while they are being chosen. Moving the font
/// folder, syncing and clearing previews are actions rather than settings: they happen when their button is pressed.
/// </summary>
public partial class PreferencesWindow : Window
{
    public const string ThemeKey = "ui.theme", AccentKey = "ui.accent", CopyKey = "import.copyToVault";

    private readonly Database _db;
    private readonly WBFonts.Core.Sources.GooglePreviews? _previews;
    private readonly Action? _clearPreviews;
    private readonly Func<string, Task<string?>>? _moveFontFolder;
    private readonly WBFonts.Core.Sharing.SharedLibrary? _sharing;
    private readonly Action<bool>? _setSharing;
    private readonly Func<Task<WBFonts.Core.Sharing.SyncReport?>>? _syncNow;
    private readonly Action<bool> _setStartsAtSignIn;
    private string _fontFolder;

    // As they were when the window opened: what Cancel goes back to, and what OK compares with, so it writes only changes.
    private readonly string _oldMode = Theme.Mode, _oldTint = Theme.CurrentTint.Name;
    private readonly bool _oldAutoStart, _oldCopy, _oldSearchFolder;
    private string _mode = Theme.Mode, _tint = Theme.CurrentTint.Name;
    private bool _saved;
    private readonly bool _ready;

    /// <param name="moveFontFolder">Moves the font folder to the folder given; returns the font folder afterwards, or null if it didn't move.</param>
    /// <param name="setSharing">Turns sharing the library through the font folder on or off.</param>
    /// <param name="syncNow">Runs a sharing pass now and returns what it did, or null if it couldn't run.</param>
    /// <param name="startsAtSignIn">Whether WBFonts starts at sign-in; read from Windows unless given.</param>
    /// <param name="setStartsAtSignIn">Turns that on or off; written to Windows unless given.</param>
    public PreferencesWindow(Database db, string fontFolder, Func<string, Task<string?>>? moveFontFolder = null,
        WBFonts.Core.Sources.GooglePreviews? previews = null, Action? clearPreviews = null,
        WBFonts.Core.Sharing.SharedLibrary? sharing = null, Action<bool>? setSharing = null, Func<Task<WBFonts.Core.Sharing.SyncReport?>>? syncNow = null,
        bool? startsAtSignIn = null, Action<bool>? setStartsAtSignIn = null)
    {
        _db = db;
        _sharing = sharing;
        _setSharing = setSharing;
        _syncNow = syncNow;
        _fontFolder = fontFolder;
        _moveFontFolder = moveFontFolder;
        _previews = previews;
        _clearPreviews = clearPreviews;
        _setStartsAtSignIn = setStartsAtSignIn ?? (on => Shell.StartsAtSignIn = on);
        InitializeComponent();
        FontFolderText.Text = fontFolder;
        ChangeFontFolderButton.IsEnabled = moveFontFolder is not null;
        WindowFrame.Attach(this, Root, null, MaximizeButton, CloseButton, 50);
        WindowPlacement.Track(this, "Preferences");

        (_mode switch { "System" => ThemeSystem, "Light" => ThemeLight, _ => ThemeDark }).IsChecked = true;
        foreach (var tint in Theme.Tints)
        {
            var pick = new RadioButton { GroupName = "Accent", Tag = tint, ToolTip = tint.Name, Style = (Style)FindResource("SwatchOption"), IsChecked = tint.Name == _tint };
            AutomationProperties.SetName(pick, tint.Name);
            pick.Checked += (_, _) => { _tint = tint.Name; Preview(); };
            TintPicks.Children.Add(pick);
        }
        ShowTints();
        AutoStartBox.IsChecked = _oldAutoStart = startsAtSignIn ?? Shell.StartsAtSignIn;
        CopyBox.IsChecked = _oldCopy = CopiesToVault(db);
        SearchFolderBox.IsChecked = _oldSearchFolder = db.GetSetting(FontFolderLookup.EnabledSetting) != "false";
        ShowPreviewUsage();
        SharingBox.IsChecked = sharing?.Enabled == true;
        ShowSharing();
        _ready = true;

        Theme.Changed += ShowTints;
        Loaded += (_, _) => (Tabs.SelectedItem as TabItem)?.Focus();
        Closed += (_, _) =>
        {
            Theme.Changed -= ShowTints;
            if (!_saved && (Theme.Mode != _oldMode || Theme.CurrentTint.Name != _oldTint)) Theme.Apply(_oldMode, _oldTint);
        };
    }

    /// <summary>Whether added fonts are copied into the vault; on unless the user turned it off.</summary>
    public static bool CopiesToVault(Database db) => db.GetSetting(CopyKey) != "false";

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_mode != _oldMode || _tint != _oldTint)
        {
            _db.SetSetting(ThemeKey, _mode);
            _db.SetSetting(AccentKey, _tint);
        }
        void Save(string key, CheckBox box, bool old)
        {
            if (box.IsChecked == true != old) _db.SetSetting(key, old ? "false" : "true");
        }
        Save(CopyKey, CopyBox, _oldCopy);
        Save(FontFolderLookup.EnabledSetting, SearchFolderBox, _oldSearchFolder);
        if (AutoStartBox.IsChecked == true != _oldAutoStart) _setStartsAtSignIn(!_oldAutoStart);
        _saved = true;
        bool? share = SharingChange;
        DialogResult = true;
        // Last, once this window is out of the way: turning sharing on starts reading the font folder.
        if (share is bool on) _setSharing!(on);
    }

    // ---- appearance ---------------------------------------------------------

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { Tag: string mode }) return;
        _mode = mode;
        Preview();
    }

    /// <summary>Shows the theme and accent picked in the whole app; nothing is saved until OK.</summary>
    private void Preview() => Theme.Apply(_mode, _tint);

    /// <summary>Each swatch shows its accent as the current theme draws it, and the chosen one's name stands beside them.</summary>
    private void ShowTints()
    {
        TintName.Text = _tint;
        foreach (var pick in TintPicks.Children.OfType<RadioButton>())
            if (pick.Tag is Theme.Tint tint) pick.Background = new SolidColorBrush(Theme.IsDark ? tint.Dark : tint.LightFill);
    }

    // ---- font folder and sharing --------------------------------------------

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
        ChangeFontFolderButton.IsEnabled = OkButton.IsEnabled = false;
        bool shared = _sharing?.Enabled == true;
        try
        {
            if (await _moveFontFolder(dialog.FolderName) is { } moved) FontFolderText.Text = _fontFolder = moved;
            // The new folder may hold a shared library the user just chose to join.
            if (_sharing is not null && _sharing.Enabled != shared) SharingBox.IsChecked = _sharing.Enabled;
            ShowSharing();
        }
        finally { ChangeFontFolderButton.IsEnabled = OkButton.IsEnabled = true; }
    }

    /// <summary>What OK will turn sharing to, or null when the box is as sharing already is.</summary>
    private bool? SharingChange => _sharing is null || _setSharing is null || SharingBox.IsChecked == true == _sharing.Enabled ? null : !_sharing.Enabled;

    /// <summary>Whether the library is shared, or will be on OK, and which other computers have been heard from.</summary>
    private void ShowSharing(string? lastPass = null)
    {
        if (_sharing is null || _setSharing is null) { SharingPanel.Visibility = Visibility.Collapsed; return; }
        SyncNowButton.Visibility = _sharing.Enabled && SharingChange is null ? Visibility.Visible : Visibility.Collapsed;
        SharingStatusPanel.Visibility = _sharing.Enabled || SharingChange is not null ? Visibility.Visible : Visibility.Collapsed;
        if (SharingChange is bool on)
        {
            SharingText.Text = on ? "Sharing starts when you choose OK." : "Sharing stops when you choose OK.";
            return;
        }
        if (!_sharing.Enabled) return;
        var peers = _sharing.Peers;
        string heard = peers.Count == 0
            ? "No other computer has been heard from yet. Turn this on in WBFonts on the other computer too, then let your sync program run."
            : string.Join("\n", peers.Select(p => $"{p.Name}: {p.Fonts:N0} fonts, last heard {p.Written.ToLocalTime():g}" + (p.Problem is null ? "" : ". " + p.Problem)));
        SharingText.Text = (lastPass is null ? "" : lastPass + "\n") + heard;
    }

    private void Sharing_Click(object sender, RoutedEventArgs e) => ShowSharing();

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

    // ---- Google Fonts previews ----------------------------------------------

    private void ShowPreviewUsage(long cleared = 0)
    {
        if (_previews is null) { PreviewsPanel.Visibility = Visibility.Collapsed; return; }
        var (files, bytes) = _previews.Usage();
        PreviewsText.Text = files > 0 ? $"{files:N0} previews kept, {bytes / 1048576.0:N1} MB. Each is a few kilobytes and is fetched again when needed."
            : cleared > 0 ? $"Cleared {cleared / 1048576.0:N1} MB. Previews are fetched again as you scroll." : "No previews kept.";
        ClearPreviewsButton.IsEnabled = files > 0;
    }

    private void ClearPreviews_Click(object sender, RoutedEventArgs e)
    {
        long before = _previews?.Usage().Bytes ?? 0;
        _clearPreviews?.Invoke();
        ShowPreviewUsage(before);
    }
}
