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
    private ColumnSpec NameColumn => _allColumns[0];
    private ColumnSpec PreviewColumn => _allColumns[1];
    /// <summary>The shown columns, left to right, as the user arranged them. Name is always among them.</summary>
    private List<ColumnSpec> _chosenColumns = new();
    public ObservableCollection<ColumnSpec> ShownColumns { get; } = new();

    private const double FixedColumns = 26 + 22 + 40 + 14; // expander, state dot, family arrow, scroll bar
    private const double PreviewMinimum = 220;

    // The preview fills the room the other columns leave (with a readable minimum) until it is given a width by
    // dragging its edge; it can also be hidden. The list scrolls sideways when the columns are wider than the panel.
    private double? _previewFixed;
    private bool _resizing; // while an edge is dragged, the other widths hold still so the edge stays under the mouse

    private bool PreviewShown => _chosenColumns.Contains(PreviewColumn);
    /// <summary>Room for a name in its column, leaving space for the indent under a family and the favourite star.</summary>
    public double NameTextMaxWidth => Math.Max(60, NameColumn.Width - 48);

    private void LoadColumnSettings()
    {
        // "name:240,preview,type:110,foundry:140": the shown columns in order, each with its width (the preview's is
        // ui.previewWidth). Older versions saved only the optional columns, in ui.columns, with Name and Preview first.
        string? saved = _db.GetSetting("ui.columnLayout");
        if (saved is null)
        {
            string legacy = _db.GetSetting("ui.columns") ?? "type,foundry,library";
            string name = "name" + (_db.GetSetting("ui.nameWidth") is { } nw ? ":" + nw : "");
            saved = name + (_db.GetSetting("ui.previewShown") == "0" ? "" : ",preview") + "," + legacy;
        }
        _chosenColumns = new List<ColumnSpec>();
        foreach (string part in saved.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var bits = part.Split(':');
            if (_allColumns.FirstOrDefault(c => c.Key == bits[0]) is not { } column || _chosenColumns.Contains(column)) continue;
            if (bits.Length > 1 && double.TryParse(bits[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double w)) column.Width = w;
            _chosenColumns.Add(column);
        }
        if (!_chosenColumns.Contains(NameColumn)) _chosenColumns.Insert(0, NameColumn);
        _previewFixed = double.TryParse(_db.GetSetting("ui.previewWidth"), NumberStyles.Float, CultureInfo.InvariantCulture, out double pw) ? Math.Clamp(pw, 80, 3000) : null;
        foreach (var c in _allColumns) { c.PropertyChanged -= OnColumnChanged; c.PropertyChanged += OnColumnChanged; }
        string[] sort = (_db.GetSetting("ui.sort") ?? "").Split(':');
        _sortKey = sort[0];
        _sortDescending = sort.Length > 1 && sort[1] == "desc";
        UpdateSortMarks();
        Notify(nameof(NameTextMaxWidth));
        LayoutColumns();
    }

    private void SaveColumnSettings()
    {
        _db.SetSetting("ui.columnLayout", string.Join(",", _chosenColumns.Select(c =>
            c.Kind == ColumnKind.Preview ? c.Key : $"{c.Key}:{c.Width.ToString(CultureInfo.InvariantCulture)}")));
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
        if (e.PropertyName != nameof(ColumnSpec.Width) || ReferenceEquals(sender, PreviewColumn)) return;
        if (ReferenceEquals(sender, NameColumn)) Notify(nameof(NameTextMaxWidth));
        LayoutColumns();
    }

    /// <summary>
    /// Shows the chosen columns in order and sizes the preview: its own width once dragged, otherwise what the other
    /// columns leave (never under a readable minimum; the list scrolls sideways instead).
    /// </summary>
    private void LayoutColumns()
    {
        if (!_chosenColumns.SequenceEqual(ShownColumns))
        {
            // Moves keep the cells that are already there; only added or removed columns build new ones.
            for (int i = ShownColumns.Count - 1; i >= 0; i--)
                if (!_chosenColumns.Contains(ShownColumns[i])) ShownColumns.RemoveAt(i);
            for (int i = 0; i < _chosenColumns.Count; i++)
            {
                int at = ShownColumns.IndexOf(_chosenColumns[i]);
                if (at < 0) ShownColumns.Insert(i, _chosenColumns[i]);
                else if (at != i) ShownColumns.Move(at, i);
            }
        }
        double others = _chosenColumns.Where(c => c.Kind != ColumnKind.Preview).Sum(c => c.Width);
        if (!_resizing && PreviewShown)
            PreviewColumn.Width = _previewFixed ?? Math.Max(PreviewMinimum, FaceList.ActualWidth - FixedColumns - others);
        // The header is as wide as a row, so its columns line up when the list scrolls sideways.
        double rowWidth = FixedColumns - 14 + others + (PreviewShown ? PreviewColumn.Width : 0);
        ColumnHeaderGrid.Width = Math.Max(rowWidth, Math.Max(0, ColumnHeader.ActualWidth - ColumnHeader.Padding.Left - ColumnHeader.Padding.Right));
    }

    private void OnColumnResizeStarted(object sender, DragStartedEventArgs e) => _resizing = true;

    /// <summary>Keeps the column headings over their columns when the list scrolls sideways.</summary>
    private void OnFaceListScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer viewer && ReferenceEquals(viewer.TemplatedParent, FaceList)) ColumnHeaderShift.X = -e.HorizontalOffset;
    }

    private void OnColumnResize(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb { Tag: ColumnSpec column }) return;
        if (column.Kind == ColumnKind.Preview)
        {
            _previewFixed = Math.Clamp(Math.Round((_previewFixed ?? column.Width) + e.HorizontalChange), 80, 3000);
            column.Width = _previewFixed.Value;
            LayoutColumns();
        }
        else column.Width += e.HorizontalChange;
    }

    private void OnColumnResized(object sender, DragCompletedEventArgs e)
    {
        _resizing = false;
        SaveColumnSettings();
        LayoutColumns(); // a filling preview takes up the slack again
    }

    // ---- moving columns by dragging their headings ---------------------------------------

    private ColumnSpec? _pressedColumn;
    private Point _pressedAt;
    private bool _movingColumn;

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressedColumn = null;
        if (e.OriginalSource is not DependencyObject source || FindAncestor<Thumb>(source) is not null) return; // a resize edge
        if ((source as FrameworkElement ?? FindAncestor<FrameworkElement>(source))?.DataContext is ColumnSpec column)
        {
            _pressedColumn = column;
            _pressedAt = e.GetPosition(ColumnHeaderItems);
        }
    }

    private void OnHeaderMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedColumn is not { } column || e.LeftButton != MouseButtonState.Pressed) return;
        double x = e.GetPosition(ColumnHeaderItems).X;
        if (!_movingColumn)
        {
            if (Math.Abs(x - _pressedAt.X) < SystemParameters.MinimumHorizontalDragDistance) return;
            _movingColumn = true;
            column.IsDragging = true;
            ColumnHeaderItems.CaptureMouse(); // takes the press away from the heading, so it does not sort
            Mouse.OverrideCursor = Cursors.SizeAll;
        }
        // The heading goes to the place where it would sit under the mouse, so it does not flip back and forth
        // between neighbours of different widths.
        var others = _chosenColumns.Where(c => c != column).ToList();
        int current = _chosenColumns.IndexOf(column), target = current;
        double left = 0;
        for (int i = 0; i <= others.Count; i++)
        {
            if (x >= left && x < left + column.Width) { target = i; if (i == current) break; }
            if (i < others.Count) left += others[i].Width;
        }
        if (x < 0) target = 0;
        else if (x >= left + column.Width) target = others.Count;
        if (target == current) return;
        _chosenColumns.Remove(column);
        _chosenColumns.Insert(target, column);
        LayoutColumns();
    }

    private void OnHeaderMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_movingColumn)
        {
            e.Handled = true;
            ColumnHeaderItems.ReleaseMouseCapture();
            SaveColumnSettings();
        }
        EndHeaderDrag();
    }

    private void OnHeaderLostCapture(object sender, MouseEventArgs e)
    {
        if (_movingColumn) { SaveColumnSettings(); EndHeaderDrag(); }
    }

    private void EndHeaderDrag()
    {
        if (_pressedColumn is not null) _pressedColumn.IsDragging = false;
        if (_movingColumn) Mouse.OverrideCursor = null;
        _pressedColumn = null;
        _movingColumn = false;
    }

    private void OnChooseColumns(object sender, RoutedEventArgs e) => ShowColumnMenu(sender as UIElement);
    private void OnColumnHeaderRightClick(object sender, MouseButtonEventArgs e) { ShowColumnMenu(null); e.Handled = true; }

    /// <summary>The column menu: every column with a tick for the shown ones, then resets for columns and order.</summary>
    private void ShowColumnMenu(UIElement? target)
    {
        var menu = new ContextMenu();
        if (target is not null) { menu.PlacementTarget = target; menu.Placement = PlacementMode.Bottom; }
        menu.Items.Add(new MenuItem { Header = "Columns", IsEnabled = false });
        foreach (var column in _allColumns.Where(c => c.Kind != ColumnKind.Name))
        {
            var item = new MenuItem { Header = ColumnTitle(column.Header), IsCheckable = true, IsChecked = _chosenColumns.Contains(column), StaysOpenOnClick = true };
            item.Click += (_, _) =>
            {
                if (!item.IsChecked) _chosenColumns.Remove(column);
                else if (column.Kind == ColumnKind.Preview) _chosenColumns.Insert(_chosenColumns.IndexOf(NameColumn) + 1, column); // where it usually sits
                else _chosenColumns.Add(column);
                SaveColumnSettings();
                LayoutColumns();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Reset columns", ToolTip = "Show the usual columns, in their usual order and widths" };
        reset.Click += (_, _) =>
        {
            foreach (var c in _allColumns) c.Width = c.DefaultWidth;
            _chosenColumns = ColumnSpec.DefaultKeys.Select(k => _allColumns.First(c => c.Key == k)).ToList();
            _previewFixed = null;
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

    private void OnColumnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key } && _allColumns.FirstOrDefault(c => c.Key == key) is { Sortable: true }) SortBy(key, toggle: true);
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

    // ---- Google Fonts columns ------------------------------------------------------------
    // The catalogue is a GridView: headings drag to move and their edges to resize. Clicking one sorts by it (again to
    // reverse); right-clicking the headings chooses the columns. Family is always shown.

    private sealed record GoogleColumnSpec(string Key, string Header, double Width, string? Path, Func<GoogleItem, IComparable?> SortKey);

    private static readonly GoogleColumnSpec[] GoogleColumnSpecs =
    {
        new("family", "FAMILY", 240, null, g => g.Name),
        new("preview", "PREVIEW", 420, null, g => null),
        new("category", "CATEGORY", 120, "Category", g => NullIfEmpty(g.Category)),
        new("styles", "STYLES", 110, "Styles", g => g.Family.StyleCount),
        new("status", "STATUS", 110, null, g => g.Family.Installed ? 0 : 1), // downloaded first
        new("updated", "UPDATED", 100, "Updated", g => NullIfEmpty(g.Updated)),
        new("languages", "LANGUAGES", 380, "Subsets", g => NullIfEmpty(g.Subsets)),
    };
    private const string GoogleDefaultColumns = "family,preview,category,styles,status,updated,languages";

    private readonly Dictionary<GridViewColumn, GoogleColumnSpec> _googleColumns = new();
    private string _googleSortKey = "";
    private bool _googleSortDescending;
    private bool _buildingGoogleColumns;

    private static IComparable? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    private void LoadGoogleColumns()
    {
        if (_googleColumns.Count == 0)
        {
            GoogleGrid.Columns.CollectionChanged += (_, _) => { if (!_buildingGoogleColumns) SaveGoogleColumns(); };
            GoogleList.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnGoogleHeaderClick));
            GoogleList.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => SaveGoogleColumns()));
            GoogleGrid.ColumnHeaderContextMenu = new ContextMenu();
            GoogleGrid.ColumnHeaderContextMenu.Opened += (_, _) => FillGoogleColumnMenu(GoogleGrid.ColumnHeaderContextMenu);
            GoogleGrid.ColumnHeaderToolTip = "Click to sort; drag to move; right-click to choose columns";
        }
        string[] sort = (_db.GetSetting("ui.google.sort") ?? "").Split(':');
        _googleSortKey = sort[0];
        _googleSortDescending = sort.Length > 1 && sort[1] == "desc";
        string layout = _db.GetSetting("ui.google.columns") ?? GoogleDefaultColumns;
        if (_db.GetSetting("ui.google.previewAdded") is null)
        {
            // Layouts saved before the preview column existed get it once, after the family name.
            _db.SetSetting("ui.google.previewAdded", "1");
            if (!layout.Split(',').Any(p => p.StartsWith("preview", StringComparison.Ordinal)))
            {
                var parts = layout.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
                int at = parts.FindIndex(p => p.StartsWith("family", StringComparison.Ordinal));
                parts.Insert(at + 1, "preview");
                layout = string.Join(",", parts);
            }
        }
        BuildGoogleColumns(layout);
    }

    /// <summary>Shows the columns a layout names ("family:240,category,..."), in its order and at its widths.</summary>
    private void BuildGoogleColumns(string layout)
    {
        _buildingGoogleColumns = true;
        GoogleGrid.Columns.Clear();
        _googleColumns.Clear();
        foreach (string part in layout.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var bits = part.Split(':');
            if (GoogleColumnSpecs.FirstOrDefault(c => c.Key == bits[0]) is not { } spec || _googleColumns.ContainsValue(spec)) continue;
            double width = bits.Length > 1 && double.TryParse(bits[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double w) ? Math.Clamp(w, 40, 1200) : spec.Width;
            AddGoogleColumn(spec, width);
        }
        if (!_googleColumns.ContainsValue(GoogleColumnSpecs[0])) AddGoogleColumn(GoogleColumnSpecs[0], GoogleColumnSpecs[0].Width, at: 0);
        _buildingGoogleColumns = false;
        UpdateGoogleSortMarks();
    }

    private void AddGoogleColumn(GoogleColumnSpec spec, double width, int? at = null)
    {
        var column = new GridViewColumn { Width = width };
        if (spec.Path is null)
            column.CellTemplate = (DataTemplate)GoogleList.Resources[spec.Key switch { "preview" => "GooglePreviewCell", "family" => "GoogleFamilyCell", _ => "GoogleStatusCell" }];
        else column.DisplayMemberBinding = new System.Windows.Data.Binding(spec.Path);
        _googleColumns[column] = spec;
        GoogleGrid.Columns.Insert(at ?? GoogleGrid.Columns.Count, column);
    }

    private void SaveGoogleColumns()
    {
        _db.SetSetting("ui.google.columns", string.Join(",", GoogleGrid.Columns.Where(_googleColumns.ContainsKey)
            .Select(c => $"{_googleColumns[c].Key}:{Math.Round(c.ActualWidth > 0 ? c.ActualWidth : c.Width).ToString(CultureInfo.InvariantCulture)}")));
        _db.SetSetting("ui.google.sort", _googleSortKey + (_googleSortDescending ? ":desc" : ":asc"));
    }

    private void FillGoogleColumnMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = "Columns", IsEnabled = false });
        foreach (var spec in GoogleColumnSpecs.Skip(1))
        {
            var shown = _googleColumns.FirstOrDefault(p => p.Value == spec).Key;
            var item = new MenuItem { Header = ColumnTitle(spec.Header), IsCheckable = true, IsChecked = shown is not null, StaysOpenOnClick = true };
            item.Click += (_, _) =>
            {
                var current = _googleColumns.FirstOrDefault(p => p.Value == spec).Key;
                if (item.IsChecked && current is null) AddGoogleColumn(spec, spec.Width);
                else if (!item.IsChecked && current is not null) { GoogleGrid.Columns.Remove(current); _googleColumns.Remove(current); }
                UpdateGoogleSortMarks();
                SaveGoogleColumns();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Reset columns", ToolTip = "Show every column, in the usual order and widths" };
        reset.Click += (_, _) => { BuildGoogleColumns(GoogleDefaultColumns); SaveGoogleColumns(); };
        menu.Items.Add(reset);
        var popular = new MenuItem { Header = "Most popular first", IsEnabled = _googleSortKey.Length > 0, ToolTip = "Google's own order" };
        popular.Click += (_, _) => SortGoogleBy("");
        menu.Items.Add(popular);
    }

    private void OnGoogleHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is GridViewColumnHeader { Role: not GridViewColumnHeaderRole.Padding, Column: { } column } && _googleColumns.TryGetValue(column, out var spec)
            && spec.Key != "preview")
            SortGoogleBy(spec.Key, toggle: true);
    }

    /// <summary>Sorts the catalogue by a column; the same column again reverses it. An empty key goes back to most popular first.</summary>
    private void SortGoogleBy(string key, bool toggle = false)
    {
        if (toggle && key == _googleSortKey) _googleSortDescending = !_googleSortDescending;
        else { _googleSortKey = key; _googleSortDescending = false; }
        UpdateGoogleSortMarks();
        SaveGoogleColumns();
        ShowGoogleItems(_googleFamilies);
    }

    private void UpdateGoogleSortMarks()
    {
        foreach (var (column, spec) in _googleColumns)
            column.Header = spec.Header + (spec.Key == _googleSortKey ? (_googleSortDescending ? " ▼" : " ▲") : "");
    }

    /// <summary>Lists the catalogue in the chosen order (Google's popularity order when none); empty values go last.</summary>
    private void ShowGoogleItems(List<GoogleItem> items)
    {
        var popular = items.OrderBy(i => i.Family.Popularity).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); // ties keep the most popular first
        var spec = GoogleColumnSpecs.FirstOrDefault(c => c.Key == _googleSortKey);
        if (spec is not null)
        {
            int Compare(IComparable? a, IComparable? b)
            {
                if (a is null || b is null) return a is null ? (b is null ? 0 : 1) : -1;
                int c = a is string sa && b is string sb ? string.Compare(sa, sb, StringComparison.CurrentCultureIgnoreCase) : a.CompareTo(b);
                return _googleSortDescending ? -c : c;
            }
            popular = popular.OrderBy(spec.SortKey, Comparer<IComparable?>.Create(Compare)).ToList();
        }
        _googleFamilies = items;
        ShowGoogleRows(popular);
        int downloaded = items.Count(i => i.Family.Installed);
        ListSubtitle.Text = $"{items.Count:N0} {(items.Count == 1 ? "family" : "families")} · {downloaded:N0} downloaded · " +
                            (spec is null ? "most popular first" : $"by {ColumnTitle(spec.Header).ToLowerInvariant()}{(_googleSortDescending ? ", reversed" : "")}");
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
        var counts = new Dictionary<string, int>();
        var filtered = on.Count == Sources.Length ? null : new List<FaceItem>();
        foreach (var item in items)
        {
            string source = SourceOf(item.Row);
            counts[source] = counts.GetValueOrDefault(source) + 1;
            if (filtered is not null && on.Contains(source)) filtered.Add(item);
        }
        foreach (var (chip, source, label) in new[] { (SourceLibraries, "libraries", "Your libraries"), (SourceWindows, "windows", "Windows"),
                                                    (SourceAdobe, "adobe", "Adobe"), (SourceGoogle, "google", "Google") })
        {
            chip.IsChecked = on.Contains(source);
            chip.Content = $"{label}  {counts.GetValueOrDefault(source):N0}";
        }
        return filtered ?? items;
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
