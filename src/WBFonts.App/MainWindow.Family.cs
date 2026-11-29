using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.App;

// The family page, after Monotype Connect's: one style leads with a large preview, and tabs beneath show its
// details (Info), its characters (Glyphs) and every style of the family (Styles). It covers the list and
// details panes; Back or Esc returns to the list. While it is open the family's styles are selected in the
// list, so the toolbar's Activate, Keep active and Deactivate act on the whole family.
public partial class MainWindow
{
    private const int GlyphColumns = 14, MaxPageGlyphs = 20000;
    private List<long> _familyIds = new();
    private string _familyName = "";
    private long _familyCurrentId;
    private List<FaceItem> _familyFaces = new();
    private int _glyphVersion;
    private long _glyphsFaceId = -1; // the style whose characters the Glyphs tab holds

    // ---- opening and closing -------------------------------------------------

    /// <summary>The styles of a font's family among the fonts the list is showing now.</summary>
    private List<FaceItem> FamilyFacesInList(FaceItem face) =>
        FaceList.ItemsSource is IEnumerable<FaceItem> items
            ? items.Where(i => string.Equals(i.Family, face.Family, StringComparison.OrdinalIgnoreCase)).ToList()
            : new List<FaceItem> { face };

    private void OpenFamily(IReadOnlyList<FaceItem> faces, FaceItem? current = null, RadioButton? tab = null)
    {
        if (faces.Count == 0) return;
        _familyName = faces[0].Family;
        _familyIds = faces.Select(f => f.Id).ToList();
        _familyCurrentId = (current ?? new FamilyGroup(_familyName, faces).Representative).Id;
        SelectFaces(faces, keepOthers: false);
        FamilyPage.Visibility = Visibility.Visible;
        RefreshFamilyPage();
        (tab ?? TabStyles).IsChecked = true;
        ShowFamilyTab();
        StylesPane.ScrollIntoView(StylesPane.Items.Cast<StyleEntry>().FirstOrDefault(s => s.IsCurrent));
    }

    private void CloseFamily()
    {
        if (!FamilyPage.IsVisible) return;
        HideFamilyPage();
        // Back to the list with the style that was being looked at in view.
        if (FaceList.ItemsSource is IEnumerable<FaceItem> items && items.FirstOrDefault(i => i.Id == _familyCurrentId) is { } item)
        {
            if (item.Group is { IsExpanded: false } && FaceList.SelectedItems.Count <= 1) item.Group.IsExpanded = true;
            FaceList.ScrollIntoView(item);
        }
        FaceList.Focus();
    }

    private void HideFamilyPage()
    {
        FamilyPage.Visibility = Visibility.Collapsed;
        _glyphVersion++; // drop any glyph load still running
        _glyphsFaceId = -1;
        GlyphRows.ItemsSource = null;
    }

    private void OnFamilyBack(object sender, RoutedEventArgs e) => CloseFamily();

    private void OnFamilyHeaderOpen(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FamilyGroup group }) OpenFamily(group.Faces);
        e.Handled = true;
    }

    private void OnDetailFamilyLink(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        if (sel.Count > 0) OpenFamily(FamilyFacesInList(sel[0]), sel.Count == 1 ? sel[0] : null);
    }

    private void OnViewFamilyMenu(object sender, RoutedEventArgs e)
    {
        if (FaceList.SelectedItem is FaceItem face) OpenFamily(FamilyFacesInList(face), Selected.Count == 1 ? face : null);
        else ShowStatus("Select a font to see its family.");
    }

    private void SelectFaces(IEnumerable<FaceItem> faces, bool keepOthers)
    {
        _bulkSelecting = true;
        try
        {
            if (!keepOthers) FaceList.SelectedItems.Clear();
            foreach (var face in faces)
                if (!FaceList.SelectedItems.Contains(face)) FaceList.SelectedItems.Add(face);
        }
        finally { _bulkSelecting = false; }
        UpdateFamilySelection();
        UpdateDetails();
        UpdateButtons();
    }

    // ---- filling the page ----------------------------------------------------

    /// <summary>Reads the family's styles again, so activation and favourites made anywhere show here.</summary>
    private void RefreshFamilyPage()
    {
        var names = _libraryNames;
        var byId = _db.GetFacesByIds(_familyIds).ToDictionary(f => f.Id);
        // Same order as the list: width, weight, upright before italic.
        _familyFaces = _familyIds.Where(byId.ContainsKey).Select(id => new FaceItem(byId[id], names.GetValueOrDefault(byId[id].LibraryId, "")))
            .OrderBy(f => f.Row.Width).ThenBy(f => f.Row.Weight).ThenBy(f => f.Row.IsItalic).ThenBy(f => f.Style, StringComparer.OrdinalIgnoreCase).ToList();
        if (_familyFaces.Count == 0) { HideFamilyPage(); return; } // the family was removed
        var current = _familyFaces.FirstOrDefault(f => f.Id == _familyCurrentId) ?? _familyFaces[0];
        _familyCurrentId = current.Id;

        int active = _familyFaces.Count(f => f.Row.IsActive);
        FamilyTitle.Text = _familyName;
        FamilyCounts.Text = $"{_familyFaces.Count:N0} {(_familyFaces.Count == 1 ? "style" : "styles")}"
                            + (active == 0 ? "" : active == _familyFaces.Count ? " · all active" : $" · {active:N0} active");

        HeroName.Text = current.Name;
        HeroStyle.Text = "// " + current.Style;
        HeroStarGlyph.Text = current.StarGlyph;
        HeroStarGlyph.Foreground = current.StarBrush;
        HeroStar.ToolTip = current.Row.Favorite ? "Remove from favourites" : "Add to favourites";
        HeroStateGlyph.Text = current.StateGlyph;
        HeroStateGlyph.Foreground = current.StatusBrush;
        HeroStateText.Text = current.StateLabel;
        HeroState.IsEnabled = current.CanToggle;
        HeroState.ToolTip = current.StateTip;
        ToolTipService.SetShowOnDisabled(HeroState, true);
        HeroPreview.FilePath = current.FilePath;
        HeroPreview.FaceIndex = current.FaceIndex;
        HeroPreview.FallbackText = current.PreviewFallback;
        HeroPreview.GdiSource = current.GdiSource;
        HeroPreview.GdiFamily = current.GdiFamily;
        HeroPreview.GdiWeight = current.GdiWeight;
        HeroPreview.GdiItalic = current.GdiItalic;

        TabStyles.Content = $"Styles ({_familyFaces.Count:N0})";
        StylesPane.ItemsSource = _familyFaces.Select(f => new StyleEntry(f, f.Id == current.Id)).ToList();
        FillInfo(current);
        if (_glyphsFaceId != current.Id) LoadGlyphs(current); // only when another style leads; activation changes keep the same characters
    }

    private void FillInfo(FaceItem item)
    {
        var f = item.Row;
        var tags = _db.GetTagsForFace(f.Id);
        string libraries = string.Join(", ", _familyFaces.Where(x => x.Id == f.Id).Select(x => x.Library).Where(l => l.Length > 0));
        InfoLeft.ItemsSource = new List<InfoFact>
        {
            new("Name", item.Name),
            new("PostScript name", Dash(f.PostScriptName)),
            new("Family", f.Family),
            new("Style", "", new[] { item.Style }),
            new("Classification", Dash(f.Classification)),
            tags.Count > 0 ? new InfoFact("Tags", "", tags) : new InfoFact("Tags", "--"),
            new("Designer", Dash(f.Designer)),
        };
        InfoRight.ItemsSource = new List<InfoFact>
        {
            new("Type", Dash(item.Format)),
            new("Version", Dash(f.Version)),
            new("Weight / width", $"{f.Weight} / {f.Width}"),
            f.Foundry.Length > 0 ? new InfoFact("Foundry", "", new[] { f.Foundry }) : new InfoFact("Foundry", "--"),
            new("Library", Dash(libraries)),
            new("Stored", f.Storage switch
            {
                StorageKind.Vault => "In the WBFonts vault", StorageKind.InPlace => "Left in place",
                StorageKind.Adobe => "Managed by Adobe Creative Cloud", _ => "Installed in Windows",
            }),
            new("Added", f.DateAdded.ToLocalTime().ToString("d")),
            new("Corrected", f.Corrected ? "Yes, in WBFonts. The original file is kept" : "No"),
        };
        InfoNotes.Text = (f.Comment.Length > 0 ? f.Comment : "No notes. Add notes in the details pane of the font list.")
                         + (f.Copyright.Length > 0 ? "\n\n" + f.Copyright : "") + "\n\n" + f.FilePath;
        static string Dash(string s) => string.IsNullOrWhiteSpace(s) ? "--" : s;
    }

    /// <summary>Reads the style's character map off the UI thread and lays the characters out in rows.</summary>
    private async void LoadGlyphs(FaceItem item)
    {
        int version = ++_glyphVersion;
        _glyphsFaceId = item.Id;
        GlyphRows.ItemsSource = null;
        TabGlyphs.Content = "Glyphs";
        if (item.Row.Missing) { GlyphsCount.Text = "The font file is missing."; return; }
        GlyphsCount.Text = "Reading the font…";
        string? error = null;
        var codes = await Task.Run(() =>
        {
            var list = new List<int>();
            try
            {
                var faces = FontReader.ReadFile(item.FilePath);
                foreach (var (start, end) in faces[Math.Min(item.FaceIndex, faces.Count - 1)].UnicodeRanges)
                    for (int c = start; c <= end && list.Count < MaxPageGlyphs; c++)
                        if (c > 0x20 && c is not (>= 0x7F and <= 0xA0) and not (>= 0xD800 and <= 0xDFFF) && c != 0xFFFF && c != 0xAD) list.Add(c);
            }
            catch (Exception ex) when (ex is FontParseException or System.IO.IOException or UnauthorizedAccessException) { error = ex.Message; }
            return list;
        });
        if (version != _glyphVersion) return; // another style was chosen meanwhile
        if (error is not null) { GlyphsCount.Text = error; return; }
        var rows = new List<GlyphCell[]>();
        for (int i = 0; i < codes.Count; i += GlyphColumns)
            rows.Add(codes.Skip(i).Take(GlyphColumns).Select(c => new GlyphCell(item, c)).ToArray());
        GlyphRows.ItemsSource = rows;
        TabGlyphs.Content = $"Glyphs ({codes.Count:N0})";
        GlyphsCount.Text = codes.Count == 0 ? "This font maps no characters."
            : $"{codes.Count:N0} characters" + (codes.Count >= MaxPageGlyphs ? $" (the first {MaxPageGlyphs:N0} shown)" : "")
              + (item.Row.GlyphCount > 0 ? $" · {item.Row.GlyphCount:N0} glyphs in the font" : "");
    }

    // ---- tabs and styles -----------------------------------------------------

    private void OnFamilyTabChanged(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) ShowFamilyTab();
    }

    private void ShowFamilyTab()
    {
        InfoPane.Visibility = TabInfo.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        GlyphsPane.Visibility = TabGlyphs.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        StylesPane.Visibility = TabStyles.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Makes a style the one the page leads with.</summary>
    private void ShowStyle(FaceItem face, RadioButton? tab = null)
    {
        _familyCurrentId = face.Id;
        RefreshFamilyPage();
        if (tab is not null) { tab.IsChecked = true; ShowFamilyTab(); }
    }

    private void OnStyleViewInfo(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FaceItem face }) ShowStyle(face, TabInfo);
        e.Handled = true;
    }

    private void OnStyleCardClick(object sender, MouseButtonEventArgs e)
    {
        // A click anywhere else on a style's card makes it the lead style; the buttons on the card handle their own clicks.
        if (sender is FrameworkElement { DataContext: StyleEntry { IsCurrent: false } entry }) ShowStyle(entry.Face);
    }

    private void OnStylePill(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FaceItem face }) ToggleActivation(face);
        e.Handled = true;
    }

    private void OnFamilyStatePill(object sender, RoutedEventArgs e)
    {
        if (_familyFaces.FirstOrDefault(f => f.Id == _familyCurrentId) is { } face) ToggleActivation(face);
    }

    private void ToggleActivation(FaceItem face)
    {
        if (!face.CanToggle) return;
        if (face.Row.IsActive) DeactivateIds(new List<long> { face.Id });
        else ActivateIds(new List<long> { face.Id }, ActivationMode.Temporary);
    }

    private void OnStyleStar(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FaceItem face }) ToggleFavourite(face);
        e.Handled = true;
    }

    private void OnFamilyStar(object sender, RoutedEventArgs e)
    {
        if (_familyFaces.FirstOrDefault(f => f.Id == _familyCurrentId) is { } face) ToggleFavourite(face);
    }

    private void ToggleFavourite(FaceItem face)
    {
        RememberUsage((face.Row.Favorite ? "unmaking " : "making ") + face.Row.DisplayName + " a favourite", new[] { face.Id });
        _db.SetFavorite(new[] { face.Id }, !face.Row.Favorite);
        LoadFaces(); // refreshes the list and, through it, this page
    }

    // ---- actions on the lead style ------------------------------------------

    private FaceItem? CurrentStyle => _familyFaces.FirstOrDefault(f => f.Id == _familyCurrentId);

    private void OnFamilyReveal(object sender, RoutedEventArgs e)
    {
        if (CurrentStyle is { } face) Shell.RevealInExplorer(face.FilePath);
    }

    private void OnFamilyGlyphBrowser(object sender, RoutedEventArgs e)
    {
        if (CurrentStyle is { Row.Missing: false } face) new GlyphWindow(face) { Owner = this }.Show();
    }

    private void OnFamilyFindSimilar(object sender, RoutedEventArgs e)
    {
        if (CurrentStyle is not { } face || FaceList.ItemsSource is not IEnumerable<FaceItem> items) return;
        // Similar-font search works from the list's selection, so leave the page with just this style selected.
        var row = items.FirstOrDefault(i => i.Id == face.Id);
        if (row is null) { ShowStatus("This style is not in the list being shown; choose All fonts and try again."); return; }
        HideFamilyPage();
        SelectFaces(new[] { row }, keepOthers: false);
        OnFindSimilar(sender, e);
    }
}
