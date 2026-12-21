using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using WBFonts.Core.Data;

namespace WBFonts.App;

public partial class MainWindow
{
    // Keep browsing state local to this window. In particular, never write search terms to the catalog.
    private const int PinLimit = 8, HistoryLimit = 8;
    private readonly List<FaceItem> _pins = new();
    private readonly List<(FaceItem Face, string Node)> _recentFaces = new();
    private readonly List<(string Text, SearchField Field)> _recentSearches = new();
    private readonly DispatcherTimer _historyTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private (FaceItem Face, string Node)? _returnTo;

    // SQLite can reuse a deleted ID. Check the file and style before showing a previous choice.
    private static bool SameFace(FaceItem face, FaceRow row) =>
        face.Id == row.Id && face.FaceIndex == row.FaceIndex &&
        string.Equals(face.FilePath, row.FilePath, StringComparison.OrdinalIgnoreCase);

    private void UpdatePinButton(List<FaceItem> selection)
    {
        bool pinned = selection.Count > 0 && selection.All(f => _pins.Any(p => SameFace(p, f.Row)));
        PinButton.Content = PinMenu.Header = pinned ? "Unpin from comparison" : "Pin for comparison";
    }

    private void OnPinSelection(object sender, RoutedEventArgs e)
    {
        var selected = Selected;
        if (selected.Count == 0) return;
        var additions = selected.Where(f => !_pins.Any(p => SameFace(p, f.Row))).ToList();
        if (additions.Count == 0)
            _pins.RemoveAll(p => selected.Any(f => SameFace(p, f.Row)));
        else
        {
            if (_pins.Count + additions.Count > PinLimit)
            {
                ShowStatus($"Compare up to {PinLimit} fonts. Select fewer styles or unpin a font first.");
                return;
            }
            _pins.AddRange(additions.Select(f => new FaceItem(f.Row, f.Library)));
            CompareToggle.IsChecked = true;
        }
        ShowPins();
        if (additions.Count > 0) CompareScroll.ScrollToEnd();
    }

    private void OnUnpin(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FaceItem face }) _pins.Remove(face);
        ShowPins();
    }

    private void OnClearPins(object sender, RoutedEventArgs e)
    {
        _pins.Clear();
        ShowPins();
    }

    private void RefreshPins()
    {
        if (_pins.Count == 0) return;
        var rows = _db.GetFacesByIds(_pins.Select(f => f.Id).ToArray()).ToDictionary(r => r.Id);
        bool changed = false;
        for (int i = _pins.Count - 1; i >= 0; i--)
        {
            var pin = _pins[i];
            if (!rows.TryGetValue(pin.Id, out var row) || !SameFace(pin, row)) _pins.RemoveAt(i);
            else
            {
                string library = _libraryNames.GetValueOrDefault(row.LibraryId, "");
                if (row == pin.Row && library == pin.Library) continue;
                _pins[i] = new FaceItem(row, library);
            }
            changed = true;
        }
        if (changed) ShowPins();
    }

    private void OnListSpaceChanged(object sender, SizeChangedEventArgs e)
    {
        CompareScroll.MaxHeight = Math.Clamp((e.NewSize.Height - 48) * 0.52, 48, 190);
    }

    private void ShowPins()
    {
        CompareTray.Visibility = _pins.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        CompareToggle.Content = $"Compare  ·  {_pins.Count} pinned";
        PinnedItems.ItemsSource = _pins.ToArray();
        UpdatePinButton(Selected);
    }

    private void RememberFace(FaceItem face)
    {
        if (_node is null || _node.Kind == NavKind.GoogleCatalogue) return;
        _recentFaces.RemoveAll(x => x.Face.Id == face.Id);
        _recentFaces.Insert(0, (new FaceItem(face.Row, face.Library), _node.Key));
        if (_recentFaces.Count > HistoryLimit) _recentFaces.RemoveAt(HistoryLimit);
    }

    private void RememberSearch()
    {
        _historyTimer.Stop();
        var text = SearchBox.Text.Trim();
        if (text.Length == 0) return;
        var field = _node?.Kind == NavKind.GoogleCatalogue ? SearchField.Family : _searchIn;
        _recentSearches.RemoveAll(x => x.Field == field && x.Text.Equals(text, StringComparison.OrdinalIgnoreCase));
        _recentSearches.Insert(0, (text, field));
        if (_recentSearches.Count > HistoryLimit) _recentSearches.RemoveAt(HistoryLimit);
    }

    private void OnHistory(object sender, RoutedEventArgs e) => BuildHistoryMenu().IsOpen = true;

    private ContextMenu BuildHistoryMenu()
    {
        var menu = new ContextMenu { PlacementTarget = HistoryButton, Placement = PlacementMode.Bottom };
        void Add(string label, string hint, Action action)
        {
            var item = new MenuItem { Header = new TextBlock { Text = label, MaxWidth = 260,
                TextTrimming = TextTrimming.CharacterEllipsis }, InputGestureText = hint };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        if (_recentFaces.Count > 0) menu.Items.Add(new MenuItem { Header = "Recently viewed", IsEnabled = false });
        foreach (var entry in _recentFaces)
            Add(entry.Face.Name, entry.Face.Library, () =>
            {
                SearchBox.Clear();
                var key = Nav.ItemsSource is IEnumerable<NavNode> roots && Find(roots, entry.Node) is not null
                    ? entry.Node : "all";
                _returnTo = (entry.Face, key);
                if (_node?.Key == key) ReloadCurrent();
                else SelectNav(key);
            });

        if (_recentSearches.Count > 0)
        {
            if (_recentFaces.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Recent searches", IsEnabled = false });
        }
        foreach (var entry in _recentSearches)
            Add(entry.Text, SearchFields.First(f => f.Field == entry.Field).Short, () =>
            {
                if (_node?.Kind != NavKind.GoogleCatalogue)
                {
                    _searchIn = entry.Field;
                    _db.SetSetting("ui.searchIn", _searchIn.ToString());
                    ApplySearchField();
                }
                SearchBox.Text = entry.Text;
                RememberSearch();
                ReloadCurrent();
                SearchBox.Focus();
                SearchBox.SelectAll();
            });
        if (_recentFaces.Count + _recentSearches.Count == 0)
            menu.Items.Add(new MenuItem { Header = "No history this session", IsEnabled = false });
        else
        {
            menu.Items.Add(new Separator());
            Add("Clear history", "", () => { _historyTimer.Stop(); _recentFaces.Clear(); _recentSearches.Clear(); });
        }
        return menu;
    }

    private void RestoreRecentSelection(List<FaceItem> items)
    {
        if (_returnTo is not { } target) return;
        _returnTo = null;
        if (_node?.Key != target.Node) return;
        var face = items.FirstOrDefault(f => SameFace(target.Face, f.Row));
        if (face is null)
        {
            ShowStatus("This font is no longer in this view. Check the library and source filters.");
            return;
        }
        if (face.Group is { } group) group.IsExpanded = true;
        FaceList.SelectedItem = face;
        FaceList.ScrollIntoView(face);
        FaceList.Focus();
    }
}
