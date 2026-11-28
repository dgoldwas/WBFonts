using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WBFonts.Core.Data;

namespace WBFonts.App;

/// <summary>
/// The font list's columns (which are shown, their widths, and sorting), the source filter for All fonts and smart sets,
/// and Shift-click range selection across font rows and family headings.
/// </summary>
public partial class MainWindow
{
    // ---- columns -------------------------------------------------------------------

    private readonly List<ColumnSpec> _allColumns = ColumnSpec.All();
    private List<ColumnSpec> _chosenColumns = new();
    /// <summary>The chosen columns that fit beside a readable preview; the last ones drop out as the list narrows.</summary>
    public ObservableCollection<ColumnSpec> ShownColumns { get; } = new();

    private double _nameWidth = 240;
    private const double FixedColumns = 26 + 22 + 40 + 14; // expander, state dot, family arrow, scroll bar
    private const double PreviewMinimum = 220;

    // The preview fills the room the other columns leave (with a readable minimum) until it is given a width by
    // dragging its edge; it can also be hidden. Columns run left to right, and the list scrolls sideways when they
    // are wider than the panel.
    private double? _previewFixed;
    private bool _previewShown = true;
    private double _previewWidth = 400;
    private bool _resizing; // while an edge is dragged, the other widths hold still so the edge stays under the mouse

    public GridLength NameColumnWidth => new(_nameWidth);
    public GridLength PreviewColumnWidth => new(_previewShown ? _previewWidth : 0);
    public Visibility PreviewVisibility => _previewShown ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>Room for a name in its column, leaving space for the indent under a family and the favourite star.</summary>
    public double NameTextMaxWidth => Math.Max(60, _nameWidth - 48);

    private void LoadColumnSettings()
    {
        // "type:110,foundry:140,library:110": the chosen columns in order, each with its width.
        string? saved = _db.GetSetting("ui.columns");
        _chosenColumns = new List<ColumnSpec>();
        foreach (string part in (saved ?? string.Join(",", ColumnSpec.DefaultKeys)).Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var bits = part.Split(':');
            if (_allColumns.FirstOrDefault(c => c.Key == bits[0]) is not { } column || _chosenColumns.Contains(column)) continue;
            if (bits.Length > 1 && double.TryParse(bits[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double w)) column.Width = w;
            _chosenColumns.Add(column);
        }
        if (double.TryParse(_db.GetSetting("ui.nameWidth"), NumberStyles.Float, CultureInfo.InvariantCulture, out double nw)) _nameWidth = Math.Clamp(nw, 120, 600);
        _previewShown = _db.GetSetting("ui.previewShown") != "0";
        _previewFixed = double.TryParse(_db.GetSetting("ui.previewWidth"), NumberStyles.Float, CultureInfo.InvariantCulture, out double pw) ? Math.Clamp(pw, 80, 3000) : null;
        foreach (var c in _allColumns) { c.PropertyChanged -= OnColumnChanged; c.PropertyChanged += OnColumnChanged; }
        Notify(nameof(PreviewVisibility));
        string[] sort = (_db.GetSetting("ui.sort") ?? "").Split(':');
        _sortKey = sort[0];
        _sortDescending = sort.Length > 1 && sort[1] == "desc";
        UpdateSortMarks();
        Notify(nameof(NameColumnWidth));
        Notify(nameof(NameTextMaxWidth));
        LayoutColumns();
    }

    private void SaveColumnSettings()
    {
        _db.SetSetting("ui.columns", string.Join(",", _chosenColumns.Select(c => $"{c.Key}:{c.Width.ToString(CultureInfo.InvariantCulture)}")));
        _db.SetSetting("ui.nameWidth", _nameWidth.ToString(CultureInfo.InvariantCulture));
        _db.SetSetting("ui.previewShown", _previewShown ? "1" : "0");
        _db.SetSetting("ui.previewWidth", _previewFixed is double f ? f.ToString(CultureInfo.InvariantCulture) : "auto");
        _db.SetSetting("ui.sort", _sortKey + (_sortDescending ? ":desc" : ":asc"));
    }

    private void OnFaceListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        LayoutActionBar(e.NewSize.Width - 24); // the header is inset 14 + 10 px from the list's edges
        LayoutColumns();
    }

    private void OnColumnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ColumnSpec.Width)) LayoutColumns();
    }

    /// <summary>
    /// Shows the chosen columns in order and sizes the preview: its own width once dragged, otherwise what the other
    /// columns leave (never under a readable minimum; the list scrolls sideways instead).
    /// </summary>
    private void LayoutColumns()
    {
        if (!_chosenColumns.SequenceEqual(ShownColumns))
        {
            ShownColumns.Clear();
            foreach (var c in _chosenColumns) ShownColumns.Add(c);
        }
        double others = _nameWidth + _chosenColumns.Sum(c => c.Width);
        if (!_resizing)
            _previewWidth = _previewFixed ?? Math.Max(PreviewMinimum, FaceList.ActualWidth - FixedColumns - others);
        Notify(nameof(PreviewColumnWidth));
        // The header is as wide as a row, so its columns line up when the list scrolls sideways.
        double rowWidth = FixedColumns - 14 + others + (_previewShown ? _previewWidth : 0);
        ColumnHeaderGrid.Width = Math.Max(rowWidth, Math.Max(0, ColumnHeader.ActualWidth - ColumnHeader.Padding.Left - ColumnHeader.Padding.Right));
    }

    private void OnColumnResizeStarted(object sender, DragStartedEventArgs e) => _resizing = true;

    private void OnPreviewColumnResize(object sender, DragDeltaEventArgs e)
    {
        _previewFixed = Math.Clamp(Math.Round((_previewFixed ?? _previewWidth) + e.HorizontalChange), 80, 3000);
        _previewWidth = _previewFixed.Value;
        LayoutColumns();
    }

    /// <summary>Keeps the column headings over their columns when the list scrolls sideways.</summary>
    private void OnFaceListScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer viewer && ReferenceEquals(viewer.TemplatedParent, FaceList)) ColumnHeaderShift.X = -e.HorizontalOffset;
    }

    private void OnColumnResize(object sender, DragDeltaEventArgs e)
    {
        if (sender is Thumb { Tag: ColumnSpec column }) column.Width += e.HorizontalChange;
    }

    private void OnNameColumnResize(object sender, DragDeltaEventArgs e)
    {
        _nameWidth = Math.Clamp(Math.Round(_nameWidth + e.HorizontalChange), 120, 600);
        Notify(nameof(NameColumnWidth));
        Notify(nameof(NameTextMaxWidth));
        LayoutColumns();
    }

    private void OnColumnResized(object sender, DragCompletedEventArgs e)
    {
        _resizing = false;
        SaveColumnSettings();
        LayoutColumns(); // a filling preview takes up the slack again
    }

    private void OnChooseColumns(object sender, RoutedEventArgs e) => ShowColumnMenu(sender as UIElement);
    private void OnColumnHeaderRightClick(object sender, MouseButtonEventArgs e) { ShowColumnMenu(null); e.Handled = true; }

    /// <summary>The column menu: every column with a tick for the shown ones, then resets for columns and order.</summary>
    private void ShowColumnMenu(UIElement? target)
    {
        var menu = new ContextMenu();
        if (target is not null) { menu.PlacementTarget = target; menu.Placement = PlacementMode.Bottom; }
        menu.Items.Add(new MenuItem { Header = "Columns", IsEnabled = false });
        var preview = new MenuItem { Header = "Preview", IsCheckable = true, IsChecked = _previewShown, StaysOpenOnClick = true };
        preview.Click += (_, _) =>
        {
            _previewShown = preview.IsChecked;
            Notify(nameof(PreviewVisibility));
            SaveColumnSettings();
            LayoutColumns();
        };
        menu.Items.Add(preview);
        foreach (var column in _allColumns)
        {
            var item = new MenuItem { Header = ColumnTitle(column.Header), IsCheckable = true, IsChecked = _chosenColumns.Contains(column), StaysOpenOnClick = true };
            item.Click += (_, _) =>
            {
                if (item.IsChecked) _chosenColumns.Add(column); else _chosenColumns.Remove(column);
                SaveColumnSettings();
                LayoutColumns();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Reset columns" };
        reset.Click += (_, _) =>
        {
            foreach (var c in _allColumns) c.Width = c.DefaultWidth;
            _chosenColumns = ColumnSpec.DefaultKeys.Select(k => _allColumns.First(c => c.Key == k)).ToList();
            _nameWidth = 240;
            _previewFixed = null;
            _previewShown = true;
            Notify(nameof(PreviewVisibility));
            Notify(nameof(NameColumnWidth));
            Notify(nameof(NameTextMaxWidth));
            SaveColumnSettings();
            LayoutColumns();
        };
        menu.Items.Add(reset);
        var order = new MenuItem { Header = "Original order", IsEnabled = _sortKey.Length > 0, ToolTip = "By family, then weight and width, as WBFonts lists them" };
        order.Click += (_, _) => SortBy("");
        menu.Items.Add(order);
        menu.IsOpen = true;
    }

    private static string ColumnTitle(string header) => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(header.ToLowerInvariant()).Replace("Postscript", "PostScript");

    // ---- sorting -----------------------------------------------------------------------

    private string _sortKey = "";
    private bool _sortDescending;
    private string _nameSortMark = "";
    public string NameSortMark { get => _nameSortMark; private set { _nameSortMark = value; Notify(nameof(NameSortMark)); } }

    private void OnColumnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key }) SortBy(key, toggle: true);
    }

    /// <summary>Sorts by a column; clicking the same column again reverses it. An empty key goes back to WBFonts' own order.</summary>
    private void SortBy(string key, bool toggle = false)
    {
        if (toggle && key == _sortKey) _sortDescending = !_sortDescending;
        else { _sortKey = key; _sortDescending = false; }
        UpdateSortMarks();
        SaveColumnSettings();
        ReloadCurrent();
    }

    private void UpdateSortMarks()
    {
        string mark = _sortDescending ? " ▼" : " ▲";
        NameSortMark = _sortKey == "name" ? mark : "";
        foreach (var c in _allColumns) c.SortMark = c.Key == _sortKey ? mark : "";
    }

    /// <summary>
    /// Puts the list in the chosen order. In the Families view whole families move, by their most regular style's value,
    /// and each family keeps its styles in order. Empty values go last either way; ties keep WBFonts' own order.
    /// </summary>
    private List<FaceItem> ApplySort(List<FaceItem> items, bool grouped)
    {
        if (_sortKey.Length == 0) return items;
        Func<FaceItem, IComparable?> key = _sortKey == "name"
            ? (grouped ? f => f.Family : f => f.Name)
            : _allColumns.FirstOrDefault(c => c.Key == _sortKey) is { } column ? column.SortKey : _ => null;
        int Compare(IComparable? a, IComparable? b)
        {
            if (a is null || b is null) return a is null ? (b is null ? 0 : 1) : -1; // empty last, in either direction
            int c = a is string sa && b is string sb ? string.Compare(sa, sb, StringComparison.CurrentCultureIgnoreCase) : a.CompareTo(b);
            return _sortDescending ? -c : c;
        }
        var comparer = Comparer<IComparable?>.Create(Compare);
        if (!grouped) return items.OrderBy(key, comparer).ToList(); // OrderBy is stable
        return items.GroupBy(i => i.Family, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Faces: g.ToList(), Key: key(new FamilyGroup(g.Key, g.ToList()).Representative)))
            .OrderBy(g => g.Key, comparer)
            .SelectMany(g => g.Faces).ToList();
    }

    // ---- source filter (your libraries, Windows, Adobe, Google) --------------------------------

    private Dictionary<long, LibraryKind> _libraryKinds = new();
    private static readonly string[] Sources = { "libraries", "windows", "adobe", "google" };

    /// <summary>All fonts and smart sets span your libraries and the font services; those are the views that can be narrowed.</summary>
    private static bool CanFilterSources(NavNode node) => node.Key == "all" || node.SmartSetId is not null;

    private string SourceOf(FaceRow f) =>
        _localLibraryIds.Contains(f.LibraryId) ? "libraries"
        : _libraryKinds.GetValueOrDefault(f.LibraryId) switch { LibraryKind.System => "windows", LibraryKind.Adobe => "adobe", _ => "google" };

    private HashSet<string> SourcesShown(NavNode node) =>
        (_db.GetSetting("ui.sources." + node.Key) is { } saved ? saved.Split(',', StringSplitOptions.RemoveEmptyEntries) : Sources).ToHashSet();

    /// <summary>Narrows a view's fonts to the sources switched on, and shows each source's count on its switch.</summary>
    private List<FaceItem> ApplySourceFilter(NavNode node, List<FaceItem> items)
    {
        bool show = CanFilterSources(node);
        SourceFilterBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return items;
        var on = SourcesShown(node);
        var counts = items.GroupBy(i => SourceOf(i.Row)).ToDictionary(g => g.Key, g => g.Count());
        foreach (var (chip, source, label) in new[] { (SourceLibraries, "libraries", "Your libraries"), (SourceWindows, "windows", "Windows"),
                                                    (SourceAdobe, "adobe", "Adobe"), (SourceGoogle, "google", "Google") })
        {
            chip.IsChecked = on.Contains(source);
            chip.Content = $"{label}  {counts.GetValueOrDefault(source):N0}";
        }
        return on.Count == Sources.Length ? items : items.Where(i => on.Contains(SourceOf(i.Row))).ToList();
    }

    private void OnSourceFilterClick(object sender, RoutedEventArgs e)
    {
        if (_node is null || sender is not ToggleButton { Tag: string source } chip) return;
        var on = SourcesShown(_node);
        if (chip.IsChecked == true) on.Add(source); else on.Remove(source);
        _db.SetSetting("ui.sources." + _node.Key, string.Join(",", Sources.Where(on.Contains)));
        ReloadCurrent();
    }

    // ---- Shift-click ranges ----------------------------------------------------------------

    // Where the last plain or Ctrl click was: a font row, or a whole family when it was a family heading.
    private FaceItem? _anchor;
    private FamilyGroup? _anchorFamily;

    private void SetAnchor(FaceItem? face, FamilyGroup? family) { _anchor = face; _anchorFamily = family; }

    /// <summary>
    /// Selects everything from the anchor to what was Shift-clicked, through rows and family headings alike, in the order
    /// the list shows them. With Ctrl as well, the range is added to the selection.
    /// </summary>
    private bool SelectRangeTo(FaceItem? row, FamilyGroup? family)
    {
        if (FaceList.ItemsSource is not List<FaceItem> items || (_anchor is null && _anchorFamily is null)) return false;
        (int First, int Last) Span(FaceItem? f, FamilyGroup? g)
        {
            if (g is not null) { var idx = g.Faces.Select(x => items.IndexOf(x)).Where(i => i >= 0).ToList(); return idx.Count == 0 ? (-1, -1) : (idx.Min(), idx.Max()); }
            int i = f is null ? -1 : items.IndexOf(f);
            return (i, i);
        }
        var from = Span(_anchor, _anchorFamily);
        var to = Span(row, family);
        if (from.First < 0 || to.First < 0) return false;
        int lo = Math.Min(from.First, to.First), hi = Math.Max(from.Last, to.Last);
        bool add = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        SelectFaces(items.GetRange(lo, hi - lo + 1), keepOthers: add);
        return true;
    }
}
