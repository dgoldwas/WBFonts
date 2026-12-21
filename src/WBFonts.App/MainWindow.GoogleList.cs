using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WBFonts.Core.Data;

namespace WBFonts.App;

// The Google Fonts catalogue as a list of families that open to show their styles, and its details pane.
public partial class MainWindow
{
    private List<GoogleItem> _googleFamilies = new();
    private ObservableCollection<GoogleItem> _googleRows = new();
    private readonly HashSet<string> _googleExpanded = new(StringComparer.OrdinalIgnoreCase);
    private int _googleDetailVersion;

    /// <summary>Shows families in the order given, each open family followed by its styles.</summary>
    private void ShowGoogleRows(IReadOnlyList<GoogleItem> families)
    {
        foreach (var old in _googleRows.Where(r => !r.IsStyle)) old.PropertyChanged -= OnGoogleFamilyChanged;
        var rows = new ObservableCollection<GoogleItem>();
        foreach (var family in families)
        {
            family.IsExpanded = _googleExpanded.Contains(family.FamilyName) && family.Family.StyleKeys.Count > 1;
            family.PropertyChanged += OnGoogleFamilyChanged;
            rows.Add(family);
            if (family.IsExpanded) foreach (var style in StyleRows(family)) rows.Add(style);
        }
        _googleRows = rows;
        GoogleList.ItemsSource = rows;
    }

    private static IEnumerable<GoogleItem> StyleRows(GoogleItem family) => family.Family.StyleKeys.Select(k => new GoogleItem(family.Family, k));

    private void OnGoogleFamilyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(GoogleItem.IsExpanded) || sender is not GoogleItem family) return;
        int at = _googleRows.IndexOf(family);
        if (at < 0) return;
        bool shown = at + 1 < _googleRows.Count && _googleRows[at + 1].IsStyle;
        if (family.IsExpanded && !shown)
        {
            _googleExpanded.Add(family.FamilyName);
            int i = at + 1;
            foreach (var style in StyleRows(family)) _googleRows.Insert(i++, style);
        }
        else if (!family.IsExpanded && shown)
        {
            _googleExpanded.Remove(family.FamilyName);
            while (at + 1 < _googleRows.Count && _googleRows[at + 1].IsStyle) _googleRows.RemoveAt(at + 1);
        }
    }

    /// <summary>Right opens the selected families, Left closes them (from a style, it goes back to its family).</summary>
    private void OnGoogleListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Right or Key.Left) || GoogleList.SelectedItem is not GoogleItem item) return;
        if (e.Key == Key.Right && !item.IsStyle) { item.IsExpanded = true; e.Handled = true; }
        else if (e.Key == Key.Left)
        {
            var family = item.IsStyle ? _googleRows.FirstOrDefault(r => !r.IsStyle && r.FamilyName == item.FamilyName) : item;
            if (family is null) return;
            family.IsExpanded = false;
            GoogleList.SelectedItem = family;
            (GoogleList.ItemContainerGenerator.ContainerFromItem(family) as ListViewItem)?.Focus();
            e.Handled = true;
        }
    }

    private void OnGoogleSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ShowGoogleDetails();
        UpdateGoogleButtons();
    }

    /// <summary>The action bar's count and buttons for the selected Google families.</summary>
    private void UpdateGoogleButtons()
    {
        var selected = GoogleList.SelectedItems.Cast<GoogleItem>().ToList();
        SelectionText.Text = selected.Count == 0 ? "Nothing selected" : $"{selected.Count:N0} selected";
        GoogleDownloadButton.IsEnabled = selected.Any(g => !g.Family.Installed);
        GoogleActivateButton.IsEnabled = selected.Count > 0;
        bool installed = selected.Count > 0 && selected.All(g => g.Family.Installed);
        GoogleActivateLabel.Text = installed ? "Activate" : "Download and activate";
        GoogleActivateButton.ToolTip = installed ? "Activate until you sign out or restart"
            : "Download and activate until you sign out or restart";
        GoogleRemoveButton.IsEnabled = selected.Any(g => g.Family.Installed);
    }

    /// <summary>The details pane for the selected Google family or style: a sample, what the catalogue says, and styles.</summary>
    private async void ShowGoogleDetails()
    {
        DetailBody.Visibility = Visibility.Collapsed;
        var selected = GoogleList.SelectedItems.Cast<GoogleItem>().ToList();
        var families = selected.Select(g => g.FamilyName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (selected.Count == 0)
        {
            GoogleDetails.Visibility = DetailKind.Visibility = Visibility.Collapsed;
            DetailTitle.Text = "Nothing selected";
            DetailStatus.Text = "Select a family to see its details. Click its arrow, or press Right, to see its styles.";
            return;
        }
        GoogleDetails.Visibility = DetailKind.Visibility = Visibility.Visible;
        if (families.Count > 1)
        {
            DetailKind.Text = "GOOGLE FONTS";
            DetailTitle.Text = $"{families.Count:N0} families";
            int downloaded = selected.Where(g => !g.IsStyle).Count(g => g.Family.Installed);
            DetailStatus.Text = downloaded == 0 ? "None downloaded yet." : $"{downloaded:N0} already downloaded.";
            GoogleDetailFacts.ItemsSource = null;
            GoogleDetailStyles.ItemsSource = null;
            GoogleDetailStylesLabel.Visibility = Visibility.Collapsed;
            GoogleDetailGlyphs.FilePath = GoogleDetailPreview.FilePath = "";
            GoogleDetailGlyphs.Text = GoogleDetailPreview.Text = "";
            return;
        }

        var item = selected[0];
        var f = item.Family;
        DetailKind.Text = item.IsStyle ? "GOOGLE FONTS STYLE" : "GOOGLE FONTS FAMILY";
        DetailTitle.Text = item.IsStyle ? $"{f.Family} {item.Name}" : f.Family;
        DetailStatus.Text = f.Installed ? "Downloaded into the Google Fonts library." : "Not downloaded. The sample comes from Google; nothing is installed.";

        var facts = new List<InfoFact> { new("Category", Dash(f.Category)) };
        if (f.Designers.Length > 0) facts.Add(new InfoFact(f.Designers.Contains(',') ? "Designers" : "Designer", f.Designers));
        facts.Add(new InfoFact("Styles", f.StyleKeys.Count == 0 ? f.StyleCount.ToString() : $"{f.StyleKeys.Count:N0}"));
        if (f.Axes.Length > 0) facts.Add(new InfoFact("Variable", f.Axes));
        if (f.Subsets.Length > 0) facts.Add(new InfoFact("Languages", f.Subsets));
        if (f.Popularity is > 0 and < int.MaxValue) facts.Add(new InfoFact("Popularity", $"#{f.Popularity:N0} on Google Fonts"));
        if (f.DateAdded.Length > 0) facts.Add(new InfoFact("Added to Google Fonts", f.DateAdded));
        if (f.LastModified.Length > 0) facts.Add(new InfoFact("Updated", f.LastModified));
        GoogleDetailFacts.ItemsSource = facts;
        var styles = f.StyleKeys.Select(GoogleItem.StyleName).ToList();
        GoogleDetailStyles.ItemsSource = styles;
        GoogleDetailStylesLabel.Visibility = styles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (styles.Count == 0)
            GoogleDetailFacts.ItemsSource = facts.Append(new InfoFact("Note", "Refresh the catalog to see each style and the designers.")).ToList();

        // The sample: "Aa Gg" and the preview sentence, in this style (or the family's regular), fetched from Google.
        int version = ++_googleDetailVersion;
        string sentence = PreviewText;
        GoogleDetailGlyphs.Text = "Aa Gg";
        GoogleDetailPreview.Text = sentence;
        GoogleDetailGlyphs.FilePath = GoogleDetailPreview.FilePath = "";
        string? path = await _engine.GooglePreviews.GetAsync(f.Family, "Aa Gg" + sentence, item.PreviewStyle, _lifetime.Token);
        if (version != _googleDetailVersion || path is null) return;
        GoogleDetailGlyphs.FilePath = GoogleDetailPreview.FilePath = path;
        static string Dash(string s) => string.IsNullOrWhiteSpace(s) ? "--" : s;
    }
}
