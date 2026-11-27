using System.Windows;
using System.Windows.Controls;
using WBFonts.Core.Data;

namespace WBFonts.App;

/// <summary>Theme, accent and the two font-handling switches. Every change applies and is saved at once.</summary>
public partial class SettingsWindow : Window
{
    public const string ThemeKey = "ui.theme", AccentKey = "ui.accent", CopyKey = "import.copyToVault";

    private readonly Database _db;
    private bool _loading = true;

    public SettingsWindow(Database db)
    {
        _db = db;
        InitializeComponent();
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
        _loading = false;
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

    private void AutoStart_Click(object sender, RoutedEventArgs e) => Shell.StartsAtSignIn = AutoStartBox.IsChecked == true;

    private void Copy_Click(object sender, RoutedEventArgs e) => _db.SetSetting(CopyKey, CopyBox.IsChecked == true ? "true" : "false");

    private void Done_Click(object sender, RoutedEventArgs e) => Close();
}
