using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WBFonts.Core;
using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Import;
using WBFonts.Core.Library;

namespace WBFonts.App;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    public static readonly RoutedCommand FocusSearchCommand = new(), ActivateCommand = new(), ActivatePermanentCommand = new(),
        DeactivateCommand = new(), RefreshCommand = new(), CloseFamilyCommand = new(), SaveCommand = new(),
        ToggleDetailsCommand = new();

    private const string FaceDragFormat = "WBFonts.FaceIds";
    private const string DefaultPreviewText = "The quick brown fox jumps over the lazy dog";

    private readonly Engine _engine;
    private readonly Database _db;
    private readonly DispatcherTimer _previewSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly Dictionary<string, string> _pendingPreviewSettings = new();
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private Dictionary<long, string> _libraryNames = new();
    private HashSet<long> _localLibraryIds = new(); // the user's own libraries, as opposed to Windows, Adobe and Google
    private NavNode? _node;
    private readonly SimilarityIndex _similarity;
    private int _loadVersion;
    private bool _exiting, _busy, _loadingDetails;
    private Point _dragStart;
    private bool _dragArmed;
    // The Families view: one heading per family, its styles beneath. Expanded families stay open across reloads.
    private bool _groupByFamily;
    private List<FamilyGroup> _groups = new();
    private readonly HashSet<string> _expandedFamilies = new(StringComparer.OrdinalIgnoreCase);
    private bool _bulkSelecting;

    // The Specimens view: each font's sample across the whole list, wrapping, at its own (larger) size.
    private bool _specimens;
    private bool _specimenList; // the font list is showing, in the Specimens view
    private DataTemplate? _tableRowTemplate;
    private double _listSize = 26;
    private double _specimenSize = 56;
    private bool _settingSlider;
    private const double DefaultSpecimenSize = 56;

    private string _previewText = DefaultPreviewText;
    private double _previewSize = 26;
    public string PreviewText { get => _previewText; set { _previewText = value; Notify(nameof(PreviewText)); } }
    public double PreviewSize { get => _previewSize; set { _previewSize = value; Notify(nameof(PreviewSize)); Notify(nameof(HeroSize)); Notify(nameof(PreviewLineHeight)); } }
    /// <summary>Room for one line of preview, so rows don't change height when a Google sample arrives.</summary>
    public double PreviewLineHeight => Math.Ceiling(PreviewSize * 1.4);
    /// <summary>The family page's large preview follows the preview size, bigger.</summary>
    public double HeroSize => Math.Clamp(Math.Round(_previewSize * 1.75), 36, 110);

    private bool _compactActions;
    private double _fullActionsWidth;

    /// <summary>
    /// Fits the action bar to the list's width. The list is measured rather than the bar itself, because a panel whose
    /// content is too wide reports the content's width, not the room it was given.
    /// </summary>
    private void LayoutActionBar(double width)
    {
        // Too narrow for the labelled buttons: Keep active and Deactivate become icons (their tooltips still say what they do),
        // and the selection count gives up its room.
        if (!_compactActions) _fullActionsWidth = ActionButtons.ActualWidth;
        bool compact = width < _fullActionsWidth;
        if (compact != _compactActions)
        {
            _compactActions = compact;
            var labels = compact ? Visibility.Collapsed : Visibility.Visible;
            KeepActiveLabel.Visibility = DeactivateLabel.Visibility = SelectionPill.Visibility = labels;
            GoogleActivateLabel.Visibility = GoogleRemoveLabel.Visibility = labels;
            KeepActiveGlyph.Margin = DeactivateGlyph.Margin = compact ? new Thickness(0) : new Thickness(0, 0, 7, 0);
            ActionButtons.UpdateLayout();
        }
        // The preview box needs about 200 px beside the size readout and slider; otherwise it moves to its own line.
        bool wrap = width < ActionButtons.ActualWidth + 16 + 200 + 56 + 110;
        Grid.SetRow(PreviewControls, wrap ? 1 : 0);
        Grid.SetColumn(PreviewControls, wrap ? 0 : 1);
        Grid.SetColumnSpan(PreviewControls, wrap ? 2 : 1);
        PreviewControls.Margin = wrap ? new Thickness(0, 10, 0, 0) : new Thickness(16, 0, 0, 0);
        PreviewBox.HorizontalAlignment = wrap ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        PreviewBox.MaxWidth = wrap ? double.PositiveInfinity : 280; // on its own line it takes the width the slider leaves
    }

    /// <summary>
    /// The action bar serves both the font lists and the Google Fonts catalogue; only the buttons differ.
    /// Switching starts from the full layout so the new buttons are measured at their labelled width.
    /// </summary>
    private void SetActionBarMode(bool google)
    {
        var want = google ? Visibility.Visible : Visibility.Collapsed;
        if (GoogleActions.Visibility == want) return;
        GoogleActions.Visibility = want;
        FontActions.Visibility = google ? Visibility.Collapsed : Visibility.Visible;
        if (_compactActions)
        {
            _compactActions = false;
            KeepActiveLabel.Visibility = DeactivateLabel.Visibility = SelectionPill.Visibility = Visibility.Visible;
            GoogleActivateLabel.Visibility = GoogleRemoveLabel.Visibility = Visibility.Visible;
            KeepActiveGlyph.Margin = DeactivateGlyph.Margin = new Thickness(0, 0, 7, 0);
        }
        ActionButtons.UpdateLayout();
        var list = google ? (FrameworkElement)GoogleList : FaceList;
        if (list.ActualWidth > 0) LayoutActionBar(list.ActualWidth - 24);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public MainWindow(Engine engine)
    {
        _engine = engine;
        _db = engine.Database;
        _similarity = new SimilarityIndex(engine.Database, Path.Combine(WBFonts.Core.Engine.DefaultDataFolder, "similarity.log"));
        InitializeComponent();
        DataContext = this;
        WindowFrame.Attach(this, Root, MinimizeButton, MaximizeButton, CloseButton, 48);
        // Rows carry their own status colours, so they are rebuilt when the theme or accent changes.
        Theme.Changed += OnThemeChanged;
        ShowCatalogueName();
        CommandBindings.Add(new CommandBinding(SaveCommand, (_, _) => SaveCatalogue()));

        CommandBindings.Add(new CommandBinding(FocusSearchCommand, (_, _) => { SearchBox.Focus(); SearchBox.SelectAll(); }));
        CommandBindings.Add(new CommandBinding(ActivateCommand, (_, _) => Activate(ActivationMode.Temporary)));
        CommandBindings.Add(new CommandBinding(ActivatePermanentCommand, (_, _) => Activate(ActivationMode.Permanent)));
        CommandBindings.Add(new CommandBinding(DeactivateCommand, (_, _) => Deactivate()));
        CommandBindings.Add(new CommandBinding(RefreshCommand, (_, _) => RefreshSources()));
        CommandBindings.Add(new CommandBinding(UndoCommand, OnUndoKey));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Help, (_, _) => ShowHelp()));
        CommandBindings.Add(new CommandBinding(ToggleDetailsCommand, (_, _) => ShowDetailsPanel(!_detailsShown, remember: true)));
        CommandBindings.Add(new CommandBinding(CloseFamilyCommand, (_, _) => CloseFamily(), (_, e) => e.CanExecute = FamilyPage.IsVisible));

        _previewText = _db.GetSetting("ui.previewText") is { Length: > 0 } t ? t : DefaultPreviewText;
        if (double.TryParse(_db.GetSetting("ui.previewSize"), NumberStyles.Float, CultureInfo.InvariantCulture, out double size)) _listSize = Math.Clamp(size, 12, 72);
        _specimenSize = double.TryParse(_db.GetSetting("ui.specimenSize"), NumberStyles.Float, CultureInfo.InvariantCulture, out double big)
            ? Math.Clamp(big, SpecimenMinSize, SpecimenMaxSize) : DefaultSpecimenSize;
        _tableRowTemplate = FaceList.ItemTemplate;
        PreviewTextBox.Text = _previewText;
        FaceList.SizeChanged += OnFaceListSizeChanged;
        GoogleList.SizeChanged += (_, e) => LayoutActionBar(e.NewSize.Width - 24);
        FaceList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnFaceListScrolled));
        _specimens = _db.GetSetting("ui.viewMode") == "specimens";
        _groupByFamily = !_specimens && _db.GetSetting("ui.groupByFamily") == "1";
        ViewSpecimens.IsChecked = _specimens;
        ViewFamilies.IsChecked = _groupByFamily;
        ViewFonts.IsChecked = !_groupByFamily && !_specimens;
        if (double.TryParse(_db.GetSetting("ui.detailsWidth"), NumberStyles.Float, CultureInfo.InvariantCulture, out double detailsWidth))
            _detailsWidth = Math.Max(detailsWidth, DetailsColumn.MinWidth);
        ShowDetailsPanel(_db.GetSetting("ui.detailsHidden") != "1", remember: false);
        ApplyListMode(_specimens);
        LoadColumnSettings();
        LoadGoogleColumns();
        if (Enum.TryParse(_db.GetSetting("ui.searchIn"), out SearchField searchIn) && Enum.IsDefined(searchIn)) _searchIn = searchIn;

        _previewSaveTimer.Tick += (_, _) => SavePreviewSettings();
        _historyTimer.Tick += (_, _) => RememberSearch();
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); ReloadCurrent(); };
        _engine.Activation.Changed += OnActivationChanged;
        _engine.Activation.FilesSwitched += OnFilesSwitched;
        _engine.AdobeFontsChanged += OnAdobeFontsChanged;
        StartSharing();

        LoadFamiliesOpen();
        BuildNavigation();
        ApplySearchField();
        // Read the first list while WPF measures the window, even if its sidebar parent is folded.
        if (_loadVersion == 0 && _node?.Kind != NavKind.GoogleCatalogue) ReloadCurrent();
        else if (_loadVersion == 0)
            Dispatcher.BeginInvoke(() => { if (!_exiting && _loadVersion == 0) ReloadCurrent(); }, DispatcherPriority.Loaded);
        StartUpdateChecks();
        _studyTimer.Tick += OnStudyTick;
        InitGooglePreviews();
        StartAdobePluginOffer();
    }

    // ---- lifetime -----------------------------------------------------------

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_exiting) { e.Cancel = true; Hide(); } // closing the window keeps WBFonts in the notification area
        base.OnClosing(e);
    }

    // Engine events arrive on other threads and are handled on this window's. When another library database is opened,
    // the old one's fonts are unloaded (which raises Changed) and then it is closed; work queued from those events must
    // not reach the closed database, so this window stops listening and ignores anything already queued.
    private void OnActivationChanged() => Dispatcher.BeginInvoke(() => { if (!_exiting) UpdateCounts(); });

    private void OnAdobeFontsChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (_exiting) return;
        BuildNavigation();
        ReloadCurrent();
        ShowStatus("Adobe Fonts changed; the Adobe library was updated.");
    });

    public void CloseForExit()
    {
        foreach (var g in _groups) if (g.IsExpanded) _expandedFamilies.Add(g.Name); else _expandedFamilies.Remove(g.Name);
        SaveFamiliesOpen();
        SavePreviewSettings();
        SaveNavState();
        _exiting = true;
        _engine.Activation.Changed -= OnActivationChanged;
        _engine.Activation.FilesSwitched -= OnFilesSwitched;
        _engine.AdobeFontsChanged -= OnAdobeFontsChanged;
        StopSharing();
        Theme.Changed -= OnThemeChanged;
        _searchTimer.Stop();
        _historyTimer.Stop();
        _googleTextTimer.Stop();
        _updateTimer.Stop();
        _lifetime.Cancel();
        Close();
    }

    private void OnThemeChanged() { if (IsLoaded && !_exiting) ReloadCurrent(); }

    public void ShowStatus(string text) => StatusText.Text = text;

    /// <summary>Brings the Windows and Adobe libraries up to date after start-up without holding up the window.</summary>
    public async void BeginBackgroundRefresh()
    {
        try
        {
            ShowStatus("Reading Windows and Adobe fonts…");
            var (system, adobe) = await Task.Run(_engine.RefreshExternalSources);
            if (_exiting) return;
            _engine.StartWatchingAdobeFonts();
            // The initial list already reflects the catalog. Keep its selection and scroll position
            // when the startup scan confirms that nothing has changed.
            if (system.Changed || adobe.Changed)
            {
                BuildNavigation();
                ReloadCurrent();
            }
            ShowStatus(_engine.AdobeFonts.IsAvailable
                ? $"Windows fonts: {system.Total} files. Adobe Fonts: {adobe.Total} synced."
                : $"Windows fonts: {system.Total} files. Adobe Creative Cloud font sync was not found.");
            bool stale = !DateTime.TryParse(_db.GetSetting("google.catalogue.refreshed"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var when)
                         || DateTime.UtcNow - when > TimeSpan.FromDays(7);
            StudyNewFonts(); // Windows and Adobe fonts, and anything added before this version, get studied too
            // Only now: the first pass over a shared font folder must not run into the re-read of Windows and Adobe fonts.
            OfferSharing();
            _engine.StartSharing();
            if (stale) { await _engine.GoogleFonts.RefreshCatalogueAsync(); BuildNavigation(); }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidDataException or IOException or System.Text.Json.JsonException)
        {
            // Being offline is normal; the Google catalogue is fetched again when it is next opened.
        }
        catch (Exception ex) when (_exiting && ex is ObjectDisposedException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            // The library database was closed or swapped while this ran; nothing to report.
        }
    }

    // ---- navigation ---------------------------------------------------------

    private void BuildNavigation()
    {
        string? selectedKey = _node?.Key;
        // Rows keep whatever open or closed state they had, so a rebuild after a change does not fold the sidebar up.
        var wasExpanded = new Dictionary<string, bool>();
        void Remember(IEnumerable<NavNode> nodes) { foreach (var n in nodes) { wasExpanded[n.Key] = n.IsExpanded; Remember(n.Children); } }
        bool first = Nav.ItemsSource is null;
        if (Nav.ItemsSource is IEnumerable<NavNode> old) Remember(old);
        else
        {
            // The first build after opening: rows open as they were left, on the row that was showing.
            wasExpanded = SavedNavState();
            selectedKey ??= _db.GetSetting(NavSelectedKey);
        }
        var libraries = _db.GetLibraries();
        _libraryNames = libraries.ToDictionary(l => l.Id, l => l.Name);
        _localLibraryIds = libraries.Where(l => l.Kind == LibraryKind.Local).Select(l => l.Id).ToHashSet();
        _libraryKinds = libraries.ToDictionary(l => l.Id, l => l.Kind);
        var counts = _db.GetCounts(managedOnly: false);
        DisplayCounts(counts);
        var roots = new List<NavNode>
        {
            // Everything WBFonts knows: the libraries and the font services (Windows, Adobe, downloaded Google Fonts).
            new() { Key = "all", Title = "All fonts", Glyph = "", Query = new FaceQuery(), CountText = counts.Faces.ToString("N0") },
        };

        var smart = new NavNode { Key = "h:smart", Title = "Smart sets", Kind = NavKind.Header, AddTip = "Save the current search as a smart set" };
        foreach (var s in _db.GetSmartSets())
            smart.Children.Add(new NavNode
            {
                Key = "smart:" + s.Id, Title = s.Name, Query = s.Query, SmartSetId = s.Id, BuiltIn = s.BuiltIn,
                Glyph = s.Name switch { "Active fonts" => "", "Favorites" => "", "Recently added" => "", "Duplicates" => "", "Problem fonts" => "", "Corrected fonts" => "", _ => "" },
            });
        roots.Add(smart);
        if (SimilarSearchesNode() is { } similar) roots.Add(similar);

        var local = new NavNode { Key = "h:libraries", Title = "Libraries", Kind = NavKind.Header, AddTip = "New library" };
        var sets = _db.GetSets().ToLookup(s => (s.LibraryId, s.ParentId));
        foreach (var lib in libraries.Where(l => l.Kind == LibraryKind.Local))
        {
            var node = new NavNode
            {
                Key = "lib:" + lib.Id, Title = lib.Name, Glyph = "", LibraryId = lib.Id, LibraryKind = lib.Kind,
                Query = new FaceQuery { LibraryId = lib.Id, IncludeLinks = true }, CountText = lib.FaceCount.ToString("N0"), IsExpanded = false,
                AddTip = $"New set inside {lib.Name}", AddOnHover = true,
            };
            AddSets(node, sets, null, lib.Id);
            local.Children.Add(node);
        }
        roots.Add(local);

        var services = new NavNode { Key = "h:services", Title = "Font services", Kind = NavKind.Header };
        var google = libraries.FirstOrDefault(l => l.Kind == LibraryKind.Google);
        var googleNode = new NavNode
        {
            Key = "google", Title = "Google Fonts", Glyph = "", LibraryId = google?.Id, LibraryKind = LibraryKind.Google,
            Query = new FaceQuery { LibraryKind = LibraryKind.Google }, CountText = (google?.FaceCount ?? 0).ToString("N0"),
        };
        googleNode.Children.Add(new NavNode { Key = "google:catalogue", Title = "Browse all families", Glyph = "", Kind = NavKind.GoogleCatalogue,
            CountText = _db.GoogleCatalogueCount() is > 0 and var n ? n.ToString("N0") : "" });
        services.Children.Add(googleNode);

        var adobe = libraries.FirstOrDefault(l => l.Kind == LibraryKind.Adobe);
        var adobeNode = new NavNode
        {
            Key = "adobe", Title = "Adobe Fonts", Glyph = "", LibraryKind = LibraryKind.Adobe,
            Query = new FaceQuery { LibraryKind = LibraryKind.Adobe }, CountText = (adobe?.FaceCount ?? 0).ToString("N0"),
        };
        adobeNode.Children.Add(new NavNode { Key = "adobe:active", Title = "Active on this PC", Glyph = "", LibraryKind = LibraryKind.Adobe,
            Query = new FaceQuery { LibraryKind = LibraryKind.Adobe, Active = true } });
        adobeNode.Children.Add(new NavNode { Key = "adobe:apps", Title = "Adobe apps only", Glyph = "", LibraryKind = LibraryKind.Adobe,
            Query = new FaceQuery { LibraryKind = LibraryKind.Adobe, Active = false } });
        services.Children.Add(adobeNode);

        var system = libraries.FirstOrDefault(l => l.Kind == LibraryKind.System);
        services.Children.Add(new NavNode
        {
            Key = "system", Title = "Windows Fonts", Glyph = "", LibraryKind = LibraryKind.System,
            Query = new FaceQuery { LibraryKind = LibraryKind.System }, CountText = (system?.FaceCount ?? 0).ToString("N0"),
        });
        roots.Add(services);

        void Restore(IEnumerable<NavNode> nodes) { foreach (var n in nodes) { if (wasExpanded.TryGetValue(n.Key, out bool open)) n.IsExpanded = open; Restore(n.Children); } }
        Restore(roots);
        WatchNav(roots);
        // A TreeView with the keyboard focus selects its first row when its rows are replaced, which would jump to
        // All fonts; that selection is ignored here and the row that was showing is selected again.
        _rebuildingNav = true;
        try { Nav.ItemsSource = roots; }
        finally { _rebuildingNav = false; }
        // Rows are opened to reveal the selected one only when it is new (a set just made); one the user folded away stays folded.
        var target = Find(roots, selectedKey, expandTo: !first && selectedKey is not null && !wasExpanded.ContainsKey(selectedKey)) ?? roots[0];
        if (!ReferenceEquals(target, roots[0])) roots[0].IsSelected = false;
        target.IsSelected = true;
        _node = target;
    }
    private bool _rebuildingNav;

    private static void AddSets(NavNode parent, ILookup<(long, long?), FontSet> sets, long? parentId, long libraryId)
    {
        foreach (var set in sets[(libraryId, parentId)])
        {
            var node = new NavNode
            {
                Key = "set:" + set.Id, Title = set.Name, Glyph = "", LibraryId = libraryId, SetId = set.Id, LibraryKind = Core.Data.LibraryKind.Local,
                Query = new FaceQuery { SetId = set.Id }, CountText = set.FaceCount.ToString("N0"), IsExpanded = false,
                AddTip = $"New set inside {set.Name}", AddOnHover = true,
            };
            AddSets(node, sets, set.Id, libraryId);
            parent.Children.Add(node);
        }
    }

    /// <summary>The row with <paramref name="key"/>; with <paramref name="expandTo"/>, the rows above it are opened so it shows.</summary>
    private static NavNode? Find(IEnumerable<NavNode> nodes, string? key, bool expandTo = true)
    {
        if (key is null) return null;
        foreach (var n in nodes)
        {
            if (n.Key == key) return n;
            if (Find(n.Children, key, expandTo) is { } child) { if (expandTo) n.IsExpanded = true; return child; }
        }
        return null;
    }

    private void OnNavChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_rebuildingNav) return; // the sidebar's rows are being replaced; BuildNavigation selects the right one
        if (e.NewValue is not NavNode node || node.Kind == NavKind.Header || ReferenceEquals(node, _node) && _loadVersion > 0) return;
        _node = node;
        SaveSelectedNav(node);
        PruneSimilarSearches(); // one that ran out while it was being looked at goes once you leave it
        ApplySearchField(); // the search hint names what is being searched
        HideFamilyPage(); // choosing another library or set leaves the family page
        ReloadCurrent();
    }

    private void OnNavRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TreeViewItem { DataContext: NavNode node } item) return;
        // The event tunnels through every ancestor item; act only for the item actually clicked.
        // (ContainerFromElement would name the top-level heading holding the row, so find the nearest row instead.)
        if (e.OriginalSource is DependencyObject source && !ReferenceEquals(FindAncestorItem(source), item)) return;
        var menu = new ContextMenu();
        void Add(string header, Action action) { var mi = new MenuItem { Header = header }; mi.Click += (_, _) => action(); menu.Items.Add(mi); }
        if (node.SetId is long setId)
        {
            Add("New set inside…", () => NewSet(node.LibraryId!.Value, setId));
            Add("Rename", () => RenameNode(node));
            menu.Items.Add(MoveSetMenu(node));
            menu.Items.Add(new Separator());
            Add("Activate set temporarily", () => ActivateIds(_db.GetFaces(node.Query).Select(f => f.Id).ToList(), ActivationMode.Temporary));
            Add("Activate set permanently", () => ActivateIds(_db.GetFaces(node.Query).Select(f => f.Id).ToList(), ActivationMode.Permanent));
            Add("Deactivate set", () => DeactivateIds(_db.GetFaces(node.Query).Select(f => f.Id).ToList()));
            menu.Items.Add(new Separator());
            Add("Delete set…", () => DeleteNode(node));
        }
        else if (node.LibraryId is long libraryId && node.LibraryKind == LibraryKind.Local)
        {
            Add("New set…", () => NewSet(libraryId, null));
            Add("Add fonts to this library…", () => AddFontsInto(libraryId));
            Add("Relink to a folder…", () => RelinkFaces(_db.GetFaces(new FaceQuery { LibraryId = libraryId }), node.Title));
            menu.Items.Add(new Separator());
            Add("Rename", () => RenameNode(node));
            Add("Delete library…", () => DeleteNode(node));
        }
        else if (node.SmartSetId is long && !node.BuiltIn)
        {
            Add("Rename", () => RenameNode(node));
            Add("Delete smart set", () => DeleteNode(node));
        }
        else if (node.Key == "h:libraries")
        {
            Add("New library…", () => OnNewLibrary(this, new RoutedEventArgs()));
        }
        else if (node.Key == "h:smart") Add("Save the current search as a smart set…", () => OnSaveSmartSet(this, new RoutedEventArgs()));
        else if (node.SimilarTo is not null) Add("Remove", () => RemoveSimilarSearch(node));
        else if (node.Key == SimilarHeaderKey) Add("Clear all", () => { _similarSearches.Clear(); if (_node?.SimilarTo is not null) SelectNav("all"); else BuildNavigation(); });
        if (menu.Items.Count == 0) return;
        if (!node.IsHeader) node.IsSelected = true;
        item.ContextMenu = menu;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static TreeViewItem? FindAncestorItem(DependencyObject source)
    {
        DependencyObject? current = source;
        while (current is not null and not TreeViewItem)
            current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        return current as TreeViewItem;
    }

    // ---- font list ----------------------------------------------------------

    private void ReloadCurrent()
    {
        if (_node is null) return;
        _searchTimer.Stop();
        if (_node.Kind == NavKind.GoogleCatalogue) LoadGoogleCatalogue(); else LoadFaces();
    }

    /// <summary>
    /// Names where each duplicate's other copies are (every source, whatever the Show filter hides), with a tooltip
    /// listing each copy, so a font whose twin is in Adobe Fonts or Windows doesn't look like it has none.
    /// </summary>
    private void NoteDuplicates(List<FaceItem> items, IReadOnlyDictionary<long, string> names)
    {
        var copies = _db.GetFaces(new FaceQuery { DuplicatesOnly = true })
            .GroupBy(f => f.PostScriptName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (!copies.TryGetValue(item.PostScriptName, out var all)) continue;
            var others = all.Where(f => f.Id != item.Id).ToList();
            if (others.Count == 0) continue;
            string Where(FaceRow f) => names.GetValueOrDefault(f.LibraryId, "another library");
            item.DuplicateLibraries = others.GroupBy(Where, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Count() > 1 ? $"{g.Key} ({g.Count():N0})" : g.Key).ToList();
            item.DuplicateTip = $"Fonts with the same PostScript name, {item.PostScriptName}, clash: only one of them can be active at a time.\n\n" +
                string.Join("\n", others.Select(f => $"• {Where(f)}: {f.DisplayName}" + (f.Version.Length > 0 ? $", version {f.Version}" : "") +
                    (f.Storage == StorageKind.Adobe ? " (synced by Creative Cloud)" : $"\n   {f.FilePath}")));
        }
    }

    private async void LoadFaces()
    {
        var node = _node;
        if (node is null) return;
        GoogleList.Visibility = Visibility.Collapsed;
        GoogleBar.Visibility = Visibility.Collapsed;
        ActionBar.Visibility = ColumnHeader.Visibility = Visibility.Visible;
        SetActionBarMode(google: false);
        ApplyListMode(_specimens);
        FaceList.Visibility = Visibility.Visible;
        int version = ++_loadVersion;
        string text = SearchBox.Text.Trim();
        var selected = FaceList.SelectedItems.Cast<FaceItem>().Select(f => f.Id).ToHashSet();
        // A smart set saved from a search keeps its own words; a search typed while it is open narrows it further.
        var query = node.Query;
        string? narrow = null;
        if (text.Length > 0)
        {
            if (string.IsNullOrWhiteSpace(query.Text)) query = query with { Text = text, SearchIn = _searchIn };
            else narrow = text;
        }
        // A search in "All fonts" also counts Google Fonts families that are not downloaded yet (they are found by name only).
        bool searchEverything = node.Key == "all" && text.Length > 0;
        bool searchGoogle = searchEverything && _searchIn is SearchField.All or SearchField.Name or SearchField.Family;
        var names = _libraryNames;
        // In one of your libraries or its sets, Windows, Adobe and Google fonts are there by a link.
        var local = _localLibraryIds;
        bool linkView = node is { LibraryId: not null, LibraryKind: LibraryKind.Local };
        long? viewLibrary = node.LibraryId;
        FaceItem Item(FaceRow f) => new(f, names.GetValueOrDefault(f.LibraryId, "")) { IsLink = linkView && f.LibraryId != viewLibrary };
        List<FaceItem> items;
        var similarTo = node.SimilarTo;
        var searchIn = _searchIn;
        int googleToDownload = 0;
        try
        {
            items = await Task.Run(() =>
            {
                // Google Fonts families that match but are not downloaded yet live only in the catalogue.
                if (searchGoogle && similarTo is null) googleToDownload = _db.CountAvailableGoogleFamilies(text);
                if (similarTo is null)
                {
                    var list = _db.GetFaces(query, narrow, searchIn).Select(Item).ToList();
                    if (query.DuplicatesOnly) NoteDuplicates(list, names);
                    return list;
                }
                // Closest first; the font being compared leads the list.
                var ranked = _similarity.Similar(similarTo.Id, 200) ?? Array.Empty<(long FaceId, double Distance)>();
                var rows = _db.GetFacesByIds(ranked.Select(r => r.FaceId).Append(similarTo.Id).ToList()).ToDictionary(f => f.Id);
                // A search typed here narrows the matches; the font they're compared with stays at the top.
                var match = text.Length > 0 ? _db.GetFaces(new FaceQuery { Text = text, SearchIn = searchIn }).Select(f => f.Id).ToHashSet() : null;
                return ranked.Select(r => r.FaceId).Where(id => match is null || match.Contains(id)).Prepend(similarTo.Id).Where(rows.ContainsKey)
                    .Select(id => new FaceItem(rows[id], names.GetValueOrDefault(rows[id].LibraryId, ""))).ToList();
            });
        }
        catch (ObjectDisposedException) { return; }
        // The library database was closed (another one opened) while the list was being read.
        catch (Exception ex) when (_exiting && ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { return; }
        if (_exiting || version != _loadVersion) return; // closing, or a newer search has replaced this one

        // A ranked "similar fonts" list keeps its order, so it is never grouped.
        int unfilteredCount = items.Count;
        bool grouped = _groupByFamily && similarTo is null;
        if (similarTo is null)
        {
            items = ApplySourceFilter(node, items);
            items = ApplySort(items, grouped);
        }
        else SourceFilterBar.Visibility = Visibility.Collapsed;
        ViewModeBar.Visibility = Visibility.Visible;
        ViewFamilies.IsEnabled = similarTo is null; // a ranked list keeps its order, but can still be shown as specimens
        foreach (var g in _groups) if (g.IsExpanded) _expandedFamilies.Add(g.Name); else _expandedFamilies.Remove(g.Name);
        SaveFamiliesOpen();
        _groups = grouped ? BuildFamilyGroups(items) : new List<FamilyGroup>();

        _bulkSelecting = true;
        try
        {
            FaceList.ItemsSource = items;
            FaceList.Items.GroupDescriptions.Clear();
            if (grouped) FaceList.Items.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FaceItem.Group)));
            if (selected.Count > 0)
                foreach (var item in items.Where(i => selected.Contains(i.Id))) FaceList.SelectedItems.Add(item);
        }
        finally { _bulkSelecting = false; }
        // A list that replaces another one (another sidebar row, or a new Find similar) starts at the top.
        if (!string.Equals(node.Key, _loadedNodeKey, StringComparison.Ordinal)) { _loadedNodeKey = node.Key; ScrollFaceListToTop(); }
        UpdateFamilySelection();
        ListTitle.Text = similarTo is null ? node.Title : $"Similar to {similarTo.DisplayName}";
        int families = grouped ? _groups.Count : items.Select(i => i.Family).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        string familyCount = families == 1 ? "1 family" : $"{families:N0} families";
        string fontCount = items.Count == 1 ? "1 font" : $"{items.Count:N0} fonts";
        ListSubtitle.Text = similarTo is not null
            ? (text.Length > 0 ? $"{items.Count - 1:N0} of the closest matches match “{text}”, most alike first"
               : items.Count > 1 ? $"The {items.Count - 1:N0} closest matches across every library, most alike first" : "This font has no letters to compare")
            : (items.Count == 0 ? "" : (grouped ? $"{familyCount}, {fontCount}" : $"{fontCount} in {familyCount}")
                                         + (text.Length > 0 ? $" matching \u201c{text}\u201d" + (_searchIn == SearchField.All ? "" : " in " + SearchFields.First(x => x.Field == _searchIn).Label.ToLowerInvariant()) : ""))
              + (googleToDownload > 0 ? (items.Count > 0 ? " · " : "") + GoogleMoreText(googleToDownload) : "");
        ShowEmptyState(items.Count == 0, node, text);
        if (items.Count == 0 && unfilteredCount > 0)
        {
            EmptyTitle.Text = unfilteredCount == 1 ? "1 font hidden by source filters" : $"{unfilteredCount:N0} fonts hidden by source filters";
            EmptyBody.Text = "Turn on a source above to see its fonts.";
        }
        else if (items.Count == 0 && googleToDownload > 0)
        {
            ListSubtitle.Text = "";
            EmptyTitle.Text = googleToDownload == 1 ? "1 match on Google Fonts" : $"{googleToDownload:N0} matches on Google Fonts";
            EmptyBody.Text = "Preview matching families before downloading them.";
            BrowseMatches.Visibility = Visibility.Visible;
        }
        RestoreRecentSelection(items);
        RefreshPins();
        UpdateDetails();
        UpdateButtons();
        if (FamilyPage.IsVisible) RefreshFamilyPage(); // shows activation and favourite changes made from the page
    }

    // ---- families view ------------------------------------------------------

    /// <summary>Gives each row its family heading. Rows arrive sorted by family, so each family's styles are already together.</summary>
    private List<FamilyGroup> BuildFamilyGroups(List<FaceItem> items)
    {
        var groups = new List<FamilyGroup>();
        foreach (var faces in items.GroupBy(i => i.Family, StringComparer.OrdinalIgnoreCase))
        {
            var list = faces.ToList();
            var group = new FamilyGroup(list[0].Family, list) { IsExpanded = _expandedFamilies.Contains(faces.Key) };
            foreach (var f in list) f.Group = group;
            groups.Add(group);
        }
        return groups;
    }

    private bool _detailsShown = true;
    private double _detailsWidth = 330;
    private const double DetailsMinWidth = 230;

    /// <summary>Shows or hides the details panel on the right, giving its room to the font list while hidden.</summary>
    private void ShowDetailsPanel(bool show, bool remember)
    {
        if (!show && _detailsShown && DetailsColumn.ActualWidth > 0) _detailsWidth = DetailsColumn.ActualWidth;
        _detailsShown = show;
        DetailsPanel.Visibility = DetailsSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DetailsColumn.MinWidth = show ? DetailsMinWidth : 0;
        DetailsColumn.Width = new GridLength(show ? _detailsWidth : 0);
        DetailsGapColumn.Width = new GridLength(show ? 12 : 0);
        ShowDetailsMenu.IsChecked = show;
        DetailsToggle.Foreground = (Brush)FindResource(show ? "AccentInkBrush" : "MutedBrush");
        DetailsToggle.Background = show ? (Brush)FindResource("ControlBrush") : Brushes.Transparent;
        string tip = show ? "Hide the details panel" : "Show the details panel";
        DetailsToggle.ToolTip = tip + " (Ctrl+I)";
        System.Windows.Automation.AutomationProperties.SetName(DetailsToggle, tip);
        if (!remember) return;
        // The Specimens view remembers its own choice: the panel starts folded away there, to give the samples the room.
        _db.SetSetting(_specimenList ? "ui.specimenDetailsHidden" : "ui.detailsHidden", show ? "0" : "1");
        _db.SetSetting("ui.detailsWidth", _detailsWidth.ToString(CultureInfo.InvariantCulture));
    }

    private void OnViewModeChanged(object sender, RoutedEventArgs e)
    {
        if (ViewFamilies is null || ViewSpecimens is null || !IsLoaded) return; // the buttons are set up while the window is built
        bool families = ViewFamilies.IsChecked == true, specimens = ViewSpecimens.IsChecked == true;
        if (families == _groupByFamily && specimens == _specimens) return;
        _groupByFamily = families;
        _specimens = specimens;
        _db.SetSetting("ui.groupByFamily", families ? "1" : "0");
        _db.SetSetting("ui.viewMode", specimens ? "specimens" : families ? "families" : "fonts");
        LoadFaces();
    }

    private const double SpecimenMinSize = 16, SpecimenMaxSize = 144;

    /// <summary>
    /// Sets the font list up as a table (Fonts and Families) or as specimens. Specimens hide the column headings, wrap
    /// the sample instead of scrolling sideways, have their own size range, and fold the details panel away unless it
    /// was opened in this view before. Called with false when the Google Fonts catalogue takes the list's place.
    /// </summary>
    private void ApplyListMode(bool specimens)
    {
        bool changed = specimens != _specimenList;
        _specimenList = specimens;
        var template = specimens ? (DataTemplate)FindResource("SpecimenRowTemplate") : _tableRowTemplate;
        if (!ReferenceEquals(FaceList.ItemTemplate, template)) FaceList.ItemTemplate = template;
        ScrollViewer.SetHorizontalScrollBarVisibility(FaceList, specimens ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        if (specimens) ColumnHeader.Visibility = Visibility.Collapsed;

        _settingSlider = true;
        try
        {
            SizeSlider.Minimum = specimens ? SpecimenMinSize : 12;
            SizeSlider.Maximum = specimens ? SpecimenMaxSize : 72;
            double size = specimens ? _specimenSize : _listSize;
            SizeSlider.Value = size;
            PreviewSize = size;
            SizeText.Text = $"{size:0} px";
        }
        finally { _settingSlider = false; }

        if (!changed && IsLoaded) return; // the details panel keeps whatever was chosen while in this view
        bool showDetails = specimens ? _db.GetSetting("ui.specimenDetailsHidden") == "0" : _db.GetSetting("ui.detailsHidden") != "1";
        if (showDetails != _detailsShown) ShowDetailsPanel(showDetails, remember: false);
    }

    // The activation choices on a specimen row act on that font only, whatever else is selected.
    private void OnSpecimenTemporary(object sender, RoutedEventArgs e) => SetSpecimenState(sender, e, ActivationMode.Temporary);
    private void OnSpecimenPermanent(object sender, RoutedEventArgs e) => SetSpecimenState(sender, e, ActivationMode.Permanent);
    private void OnSpecimenDeactivate(object sender, RoutedEventArgs e) => SetSpecimenState(sender, e, null);

    private void SetSpecimenState(object sender, RoutedEventArgs e, ActivationMode? mode)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: FaceItem face } || !face.CanToggle) return;
        var ids = new List<long> { face.Id };
        if (mode is { } m) { if (face.Row.Activation != m) ActivateIds(ids, m); }
        else if (face.Row.IsActive) DeactivateIds(ids);
    }

    /// <summary>
    /// Clicking a family heading selects all of its styles (Ctrl adds them to the selection, or removes them if already
    /// selected); double-clicking opens the family page at the Info tab. The arrow beside it opens or closes the heading.
    /// </summary>
    private void OnFamilyHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FamilyGroup group }) return;
        e.Handled = true;
        if (e.ClickCount == 2) { OpenFamily(group.Faces, null, TabInfo); return; }
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && SelectRangeTo(null, group)) { FaceList.Focus(); return; }
        SetAnchor(null, group);
        // Pressing a family that is already selected may be the start of a drag of the whole selection.
        if (group.IsSelected && (ctrl || FaceList.SelectedItems.Count > group.Faces.Count))
            _pendingSelection = () => SelectFamily(group, !ctrl, keepOthers: ctrl);
        else
            SelectFamily(group, ctrl ? !group.IsSelected : true, keepOthers: ctrl);
        FaceList.Focus();
    }

    private void OnFamilyHeaderRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FamilyGroup group }) return;
        // Right-clicking a family outside the selection selects it, so the font menu (which opens as usual) acts on the whole family.
        if (!group.IsSelected) SelectFamily(group, true, keepOthers: false);
        e.Handled = true;
    }

    private void SelectFamily(FamilyGroup group, bool select, bool keepOthers)
    {
        _bulkSelecting = true;
        try
        {
            if (!keepOthers) FaceList.SelectedItems.Clear();
            foreach (var face in group.Faces)
                if (select) { if (!FaceList.SelectedItems.Contains(face)) FaceList.SelectedItems.Add(face); }
                else FaceList.SelectedItems.Remove(face);
        }
        finally { _bulkSelecting = false; }
        UpdateFamilySelection();
        UpdateDetails();
        UpdateButtons();
    }

    private void UpdateFamilySelection()
    {
        if (_groups.Count == 0) return;
        var selected = FaceList.SelectedItems.Cast<FaceItem>().ToHashSet();
        foreach (var g in _groups) g.IsSelected = selected.Count > 0 && g.Faces.All(selected.Contains);
    }

    private static string GoogleMoreText(int count) =>
        $"{count:N0} more Google Fonts {(count == 1 ? "family" : "families")} to download in Browse all families";

    private void OnBrowseMatches(object sender, RoutedEventArgs e)
    {
        GoogleInstalledOnly.IsChecked = false;
        if (GoogleCategory.Items.Count > 0) GoogleCategory.SelectedIndex = 0;
        SelectNav("google:catalogue");
    }

    private void ShowEmptyState(bool empty, NavNode node, string search)
    {
        BrowseMatches.Visibility = Visibility.Collapsed;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (!empty) return;
        if (search.Length > 0) { EmptyTitle.Text = "No fonts match your search"; EmptyBody.Text = node.Key == "all" ? "Try fewer words." : "Try fewer words, or choose All fonts to search everything."; }
        else if (node.LibraryKind == LibraryKind.Adobe)
        {
            EmptyTitle.Text = _engine.AdobeFonts.IsAvailable ? "No Adobe Fonts here" : "Adobe Fonts were not found";
            EmptyBody.Text = _engine.AdobeFonts.IsAvailable ? "Fonts you activate in Creative Cloud appear here automatically."
                : "Fonts synced by Adobe Creative Cloud appear here once Creative Cloud is installed and signed in.";
        }
        else if (node.LibraryKind == LibraryKind.Google)
        {
            EmptyTitle.Text = "No Google Fonts downloaded yet";
            EmptyBody.Text = "Preview families and choose which ones to download.";
            BrowseMatches.Visibility = Visibility.Visible;
        }
        else if (node.SetId is not null) { EmptyTitle.Text = "This set is empty"; EmptyBody.Text = "Drag fonts onto the set, or right-click fonts and choose Add to set."; }
        else if (node.SmartSetId is not null) { EmptyTitle.Text = "Nothing here right now"; EmptyBody.Text = ""; }
        else { EmptyTitle.Text = "No fonts yet"; EmptyBody.Text = "Drop font files or folders onto this window, or choose Add fonts."; }
    }

    private List<FaceItem> Selected => FaceList.SelectedItems.Cast<FaceItem>().ToList();
    private List<long> SelectedIds => Selected.Select(f => f.Id).ToList();

    // ---- search field ---------------------------------------------------------

    private SearchField _searchIn;

    /// <summary>The fields a search can be limited to: menu label, the short name shown in the box, and an example.</summary>
    private static readonly (SearchField Field, string Label, string Short, string Hint)[] SearchFields =
    {
        (SearchField.All, "All fields", "All", ""),
        (SearchField.Name, "Name", "Name", ""),
        (SearchField.PostScriptName, "PostScript name", "PostScript", ""),
        (SearchField.Family, "Family", "Family", ""),
        (SearchField.Style, "Style", "Style", "Bold, Italic…"),
        (SearchField.Foundry, "Foundry", "Foundry", ""),
        (SearchField.Classification, "Classification", "Classification", "Serif, Script…"),
        (SearchField.Type, "Type", "Type", "OpenType, TrueType…"),
        (SearchField.Tags, "Tags", "Tags", ""),
        (SearchField.Notes, "Notes", "Notes", ""),
    };

    private void ApplySearchField()
    {
        var f = SearchFields.First(x => x.Field == _searchIn);
        SearchScopeText.Text = f.Short;
        // Search narrows whatever is chosen on the left, so the hint names it.
        string where = _node is null || _node.Key == "all" ? "Search all fonts" : $"Search in {_node.Title}";
        SearchHint.Text = _node?.Kind == NavKind.GoogleCatalogue ? "Search Google Fonts"
            : f.Field == SearchField.All ? where : $"{where} by {f.Label.ToLowerInvariant()}";
        System.Windows.Automation.AutomationProperties.SetName(SearchScopeButton, "Search in: " + f.Label);
    }

    private void OnSearchScopeClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SearchScopeButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, VerticalOffset = 4 };
        menu.Items.Add(new MenuItem { Header = "Search in", IsEnabled = false });
        foreach (var f in SearchFields)
        {
            var item = new MenuItem { Header = f.Label, IsCheckable = true, IsChecked = f.Field == _searchIn, InputGestureText = f.Hint };
            var field = f.Field;
            item.Click += (_, _) =>
            {
                if (field == _searchIn) return;
                _searchIn = field;
                _db.SetSetting("ui.searchIn", field.ToString());
                ApplySearchField();
                if (SearchBox.Text.Trim().Length > 0) { RememberSearch(); ReloadCurrent(); }
                SearchBox.Focus();
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OnSearchClear(object sender, RoutedEventArgs e)
    {
        RememberSearch();
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || SearchBox.Text.Length == 0) return;
        RememberSearch();
        SearchBox.Clear();
        e.Handled = true;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchKeyHint.Visibility = SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchClear.Visibility = SearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _searchTimer.Stop();
        _searchTimer.Start();
        _historyTimer.Stop();
        if (SearchBox.Text.Length > 0) _historyTimer.Start();
    }

    private void QueuePreviewSetting(string key, string value)
    {
        _pendingPreviewSettings[key] = value;
        _previewSaveTimer.Stop();
        _previewSaveTimer.Start();
    }

    private void SavePreviewSettings()
    {
        _previewSaveTimer.Stop();
        foreach (var (key, value) in _pendingPreviewSettings) _db.SetSetting(key, value);
        _pendingPreviewSettings.Clear();
    }

    private void OnPreviewTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        PreviewText = PreviewTextBox.Text.Length > 0 ? PreviewTextBox.Text : DefaultPreviewText;
        if (IsLoaded) QueuePreviewSetting("ui.previewText", PreviewTextBox.Text);
        DetailPreview.Text = PreviewText;
        _googleTextTimer.Stop();
        _googleTextTimer.Start(); // new Google samples once typing pauses
    }

    private void OnSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || _settingSlider) return;
        PreviewSize = Math.Round(e.NewValue);
        SizeText.Text = $"{PreviewSize:0} px";
        if (_specimenList) _specimenSize = PreviewSize; else _listSize = PreviewSize;
        QueuePreviewSetting(_specimenList ? "ui.specimenSize" : "ui.previewSize", PreviewSize.ToString(CultureInfo.InvariantCulture));
    }

    private void OnFaceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_bulkSelecting) return; // the code selecting many rows at once updates everything when it is done
        if (FaceList.SelectedItems.Count == 1 && FaceList.SelectedItem is FaceItem viewed) RememberFace(viewed);
        UpdateFamilySelection();
        UpdateDetails();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var sel = Selected;
        SelectionText.Text = sel.Count == 0 ? "Nothing selected" : $"{sel.Count:N0} selected";
        MoreButton.IsEnabled = sel.Count > 0;
        bool anyManaged = sel.Any(f => !f.Row.IsReadOnly);
        ActivateButton.IsEnabled = anyManaged && sel.Any(f => !f.Row.IsReadOnly && f.Row.Activation != ActivationMode.Temporary);
        ActivatePermanentButton.IsEnabled = anyManaged && sel.Any(f => !f.Row.IsReadOnly && f.Row.Activation != ActivationMode.Permanent);
        // A downloaded Google font can be deactivated, and so deleted, even when it isn't active.
        bool anyGoogle = sel.Any(f => _libraryKinds.GetValueOrDefault(f.Row.LibraryId) == LibraryKind.Google);
        bool anyAdobe = sel.Any(f => f.Row.Storage == StorageKind.Adobe);
        DeactivateButton.IsEnabled = anyGoogle || anyAdobe || sel.Any(f => !f.Row.IsReadOnly && f.Row.IsActive);
        DeactivateButton.ToolTip = (anyGoogle ? "Deactivate, and delete the downloaded Google Fonts files" : "Deactivate")
            + (anyAdobe ? ". Adobe fonts open on fonts.adobe.com, where you deactivate them" : "") + " (Ctrl+K)";
    }

    private void OnFaceDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Only a double-click on a font's row; a family heading handles its own.
        if (e.OriginalSource is not DependencyObject source || ItemsControl.ContainerFromElement(FaceList, source) is not ListViewItem) return;
        // Double-clicking a font opens its family page at the Info tab; activating is the state dot's and the buttons' job.
        if (FaceList.SelectedItem is not FaceItem item) return;
        OpenFamily(FamilyFacesInList(item), item, TabInfo);
    }

    private void OnFaceListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.Shift) { OnDeleteFontFiles(sender, e); e.Handled = true; }
        else if (e.Key == Key.Delete) { if (_node?.SetId is not null) OnRemoveFromSet(sender, e); else OnRemoveFaces(sender, e); e.Handled = true; }
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) { FaceList.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None && FaceList.SelectedItems.Count > 0) { OnCorrectFonts(sender, e); e.Handled = true; }
    }

    // ---- details ------------------------------------------------------------

    /// <summary>
    /// Fills the details panel for what is selected: one font, every style of one family, or a mix.
    /// </summary>
    private void UpdateDetails()
    {
        if (GoogleList.Visibility == Visibility.Visible) { ShowGoogleDetails(); return; }
        GoogleDetails.Visibility = Visibility.Collapsed;
        var sel = Selected;
        _loadingDetails = true;
        try
        {
            NewTagBox.Visibility = Visibility.Collapsed;
            if (sel.Count == 0)
            {
                DetailKind.Visibility = Visibility.Collapsed;
                DetailTitle.Text = "Nothing selected";
                DetailStatus.Text = "Select a font or a family to see its details.";
                DetailBody.Visibility = Visibility.Collapsed;
                return;
            }
            DetailKind.Visibility = Visibility.Visible;
            DetailBody.Visibility = Visibility.Visible;
            var families = sel.Select(f => f.Family).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            bool wholeFamily = sel.Count > 1 && families.Count == 1 && FamilyFacesInList(sel[0]).Count == sel.Count;
            int active = sel.Count(f => f.Row.IsActive);
            string Libraries(IEnumerable<FaceItem> faces) => string.Join(", ", faces.Select(f => f.Library).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));

            // The sample: the selected font, or the family's most regular style.
            var sample = sel.Count == 1 ? sel[0] : wholeFamily ? new FamilyGroup(families[0], sel).Representative : null;
            DetailSample.Visibility = sample is null ? Visibility.Collapsed : Visibility.Visible;
            if (sample is not null)
            {
                foreach (var preview in new[] { DetailGlyphs, DetailPreview })
                {
                    preview.FilePath = sample.FilePath;
                    preview.FaceIndex = sample.FaceIndex;
                    preview.FallbackText = sample.PreviewFallback;
                    preview.GdiSource = sample.GdiSource;
                    preview.GdiFamily = sample.GdiFamily;
                    preview.GdiWeight = sample.GdiWeight;
                    preview.GdiItalic = sample.GdiItalic;
                }
                DetailPreview.Text = PreviewText;
            }

            DetailActiveColumn.Width = new GridLength(active, GridUnitType.Star);
            DetailInactiveColumn.Width = new GridLength(sel.Count - active, GridUnitType.Star);
            DetailActiveText.Text = sel.Count == 1 ? (active == 1 ? " Active" : " Not active") : $" {active:N0} active";

            UpdatePinButton(sel);
            int controlled = sel.Count(f => f.Row.IsReadOnly);
            DetailControlNote.Visibility = controlled > 0 ? Visibility.Visible : Visibility.Collapsed;
            DetailControlNote.Text = sel.All(f => f.Row.Storage == StorageKind.Adobe) ? "Adobe Creative Cloud controls these fonts. Deactivate (Ctrl+K) opens them on fonts.adobe.com, where you switch them off."
                : sel.All(f => f.Row.Storage == StorageKind.System) ? "Windows controls these fonts. Use \u201cTurn off in Windows\u201d in the \u2026 menu to switch them off."
                : controlled > 0 ? $"{controlled:N0} of these are Windows or Adobe fonts, which WBFonts does not switch on or off." : "";
            DetailFamilyLink.Visibility = families.Count == 1 ? Visibility.Visible : Visibility.Collapsed;

            var facts = new List<KeyValuePair<string, string>>();
            if (sel.Count == 1)
            {
                var item = sel[0];
                var f = item.Row;
                DetailKind.Text = "FONT";
                DetailTitle.Text = item.Name;
                DetailStatus.Text = item.StatusText;
                DetailInactiveText.Text = $"{f.Family} family";
                facts.AddRange(new KeyValuePair<string, string>[]
                {
                    new("Family", f.Family), new("Style", f.Style), new("PostScript name", f.PostScriptName), new("Type", item.Format),
                    new("Version", f.Version), new("Foundry", f.Foundry), new("Designer", f.Designer), new("Classification", f.Classification),
                    new("Weight / width", $"{f.Weight} / {f.Width}"), new("Glyphs", f.GlyphCount > 0 ? f.GlyphCount.ToString("N0") : ""),
                    new("Library", item.Library), new("Stored", f.Storage switch
                    {
                        StorageKind.Vault => "In the WBFonts vault", StorageKind.InPlace => "Left in place",
                        StorageKind.Adobe => "Managed by Adobe Creative Cloud", _ => "Installed in Windows",
                    }),
                    new("Added", f.DateAdded.ToLocalTime().ToString("d")), new("File", f.FilePath), new("Copyright", f.Copyright),
                });
                CommentBox.Text = f.Comment;
                CommentBox.Tag = f.Id;
                NotesSection.Visibility = Visibility.Visible;
            }
            else
            {
                DetailKind.Text = wholeFamily ? "FAMILY" : "SELECTION";
                DetailTitle.Text = wholeFamily ? families[0] : $"{sel.Count:N0} fonts";
                string libraries = Libraries(sel);
                DetailStatus.Text = wholeFamily ? $"{sel.Count:N0} styles" + (libraries.Length > 0 ? " · " + libraries : "")
                    : $"From {families.Count:N0} {(families.Count == 1 ? "family" : "families")}";
                DetailInactiveText.Text = $"{sel.Count - active:N0} not active";
                string Joined(Func<FaceItem, string> pick) => string.Join(", ", sel.Select(pick).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
                if (wholeFamily)
                {
                    var styles = sel.Select(f => f.Style).ToList();
                    facts.Add(new("Foundry", Joined(f => f.Foundry)));
                    facts.Add(new("Designer", Joined(f => f.Row.Designer)));
                    facts.Add(new("Type", Joined(f => f.Format)));
                    facts.Add(new("Classification", Joined(f => f.Classification)));
                    facts.Add(new("Libraries", libraries));
                    facts.Add(new("Styles", string.Join(", ", styles.Take(6)) + (styles.Count > 6 ? $", and {styles.Count - 6:N0} more" : "")));
                }
                else
                {
                    facts.Add(new("Families", families.Count <= 4 ? string.Join(", ", families) : $"{string.Join(", ", families.Take(4))}, and {families.Count - 4:N0} more"));
                    facts.Add(new("Libraries", libraries));
                    facts.Add(new("Types", Joined(f => f.Format)));
                }
                NotesSection.Visibility = Visibility.Collapsed;
                CommentBox.Tag = null;
            }
            DetailFacts.ItemsSource = facts.Where(k => !string.IsNullOrWhiteSpace(k.Value)).ToList();
            // Tags every selected font has; removing one removes it from all of them.
            DetailTags.ItemsSource = _db.GetCommonTags(sel.Select(f => f.Id).ToArray());
        }
        finally { _loadingDetails = false; }
    }

    private void OnShowNewTag(object sender, RoutedEventArgs e)
    {
        NewTagBox.Visibility = Visibility.Visible;
        NewTagBox.Focus();
    }

    private void OnNewTagLostFocus(object sender, RoutedEventArgs e)
    {
        if (NewTagBox.Text.Trim().Length == 0) NewTagBox.Visibility = Visibility.Collapsed;
    }

    /// <summary>The "…" button in the action bar opens the same menu as right-clicking the selection.</summary>
    private void OnMoreActions(object sender, RoutedEventArgs e)
    {
        if (FaceList.ContextMenu is not { } menu) return;
        menu.PlacementTarget = MoreButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.VerticalOffset = 4;
        menu.IsOpen = true;
        menu.Closed += Reset;
        void Reset(object? s, RoutedEventArgs a)
        {
            menu.Closed -= Reset;
            menu.ClearValue(ContextMenu.PlacementTargetProperty);
            menu.ClearValue(ContextMenu.PlacementProperty);
            menu.ClearValue(ContextMenu.VerticalOffsetProperty);
        }
    }

    /// <summary>
    /// The state dot: a menu of Permanent, Temporary and Disabled for that font, or for every style of a family heading,
    /// with a tick on the state they are all in now.
    /// </summary>
    private void OnStateDotClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement dot) return;
        var faces = dot.DataContext switch { FaceItem f => new List<FaceItem> { f }, FamilyGroup g => g.Faces.ToList(), _ => new List<FaceItem>() };
        var managed = faces.Where(f => !f.Row.IsReadOnly && !f.Row.Missing).ToList();
        var adobe = faces.Where(f => f.Row.Storage == StorageKind.Adobe).Select(f => f.Row).ToList();
        if (managed.Count == 0 && adobe.Count > 0)
        {
            // Creative Cloud controls Adobe fonts; the way to switch them off is the user's Adobe Fonts account.
            var adobeMenu = new ContextMenu { PlacementTarget = dot, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            var item = new MenuItem { Header = "Deactivate in Adobe Fonts…", ToolTip = "Open the family on fonts.adobe.com to deactivate it; Creative Cloud then removes it from this PC" };
            item.Click += (_, _) => OpenAdobeFontsPages(adobe);
            adobeMenu.Items.Add(item);
            adobeMenu.IsOpen = true;
            return;
        }
        if (managed.Count == 0)
        {
            ShowStatus(faces.Any(f => f.Row.Missing) ? "The font file is missing, so it cannot be activated. Relink it or check Problem fonts."
                : faces.All(f => f.Row.Storage == StorageKind.Adobe) ? "Adobe Creative Cloud controls this font; switch it on or off in Creative Cloud."
                : "Windows controls this font; use “Turn off in Windows” to switch it off.");
            return;
        }
        var ids = managed.Select(f => f.Id).ToList();
        var menu = new ContextMenu { PlacementTarget = dot, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Choice(string header, string tip, ActivationMode? mode)
        {
            var item = new MenuItem { Header = header, ToolTip = tip, IsChecked = managed.All(f => f.Row.Activation == (mode ?? ActivationMode.Inactive)) };
            item.Click += (_, _) => { if (mode is { } m) ActivateIds(ids, m); else DeactivateIds(ids); };
            menu.Items.Add(item);
        }
        Choice("Permanent", "Active now, and again after you restart", ActivationMode.Permanent);
        Choice("Temporary", "Active until you sign out or restart", ActivationMode.Temporary);
        var google = GoogleLibraryIds();
        Choice("Disabled", managed.Any(f => google.Contains(f.Row.LibraryId))
            ? "Not active. Google fonts are deleted; download them again from Browse all families" : "Not active", null);
        menu.IsOpen = true;
    }

    /// <summary>The arrow at the end of a font row opens its family page.</summary>
    private void OnRowOpenFamily(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FaceItem face }) OpenFamily(FamilyFacesInList(face), face);
        e.Handled = true;
    }

    private void OnNewTagKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || NewTagBox.Text.Trim().Length == 0) return;
        RememberUsage($"tagging {FontCount(SelectedIds.Count)} \"{NewTagBox.Text.Trim()}\"", SelectedIds);
        _db.AddTag(SelectedIds, NewTagBox.Text);
        NewTagBox.Clear();
        NewTagBox.Visibility = Visibility.Collapsed;
        UpdateDetails();
    }

    private void OnRemoveTag(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag }) { RememberUsage($"removing the tag \"{tag}\"", SelectedIds); _db.RemoveTag(SelectedIds, tag); UpdateDetails(); }
    }

    private void OnAddTag(object sender, RoutedEventArgs e)
    {
        if (SelectedIds is { Count: > 0 } ids && Dialogs.Ask(this, "Add tag", $"Tag for {ids.Count} font(s)") is { } tag) { RememberUsage($"tagging {FontCount(ids.Count)} \"{tag.Trim()}\"", ids); _db.AddTag(ids, tag); UpdateDetails(); }
    }

    private void OnCommentLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loadingDetails || CommentBox.Tag is not long id) return;
        if (_db.GetFace(id) is not { } face || face.Comment == CommentBox.Text) return;
        RememberUsage("the note", new[] { id });
        _db.SetComment(id, CommentBox.Text);
    }

    // ---- activation ---------------------------------------------------------

    private void OnActivateTemporary(object sender, RoutedEventArgs e) => Activate(ActivationMode.Temporary);
    private void OnActivatePermanent(object sender, RoutedEventArgs e) => Activate(ActivationMode.Permanent);
    private void OnDeactivate(object sender, RoutedEventArgs e) => Deactivate();
    private void OnDeactivateAll(object sender, RoutedEventArgs e) => DeactivateAll();

    private void Activate(ActivationMode mode) => ActivateIds(Selected.Where(f => !f.Row.IsReadOnly).Select(f => f.Id).ToList(), mode);
    private void Deactivate()
    {
        var sel = Selected;
        DeactivateIds(sel.Where(f => !f.Row.IsReadOnly).Select(f => f.Id).ToList());
        // Adobe fonts are switched off in the user's Adobe Fonts account; Creative Cloud then syncs the change here.
        var adobe = sel.Where(f => f.Row.Storage == StorageKind.Adobe).Select(f => f.Row).ToList();
        if (adobe.Count > 0) OpenAdobeFontsPages(adobe);
    }

    private void OnDeactivateInAdobe(object sender, RoutedEventArgs e) =>
        OpenAdobeFontsPages(Selected.Where(f => f.Row.Storage == StorageKind.Adobe).Select(f => f.Row).ToList());

    /// <summary>
    /// Opens the families' pages on fonts.adobe.com, where Adobe lets you deactivate them; WBFonts can't switch Adobe fonts
    /// off itself. More than a few families open the My Adobe Fonts page instead of a tab for each. The list follows by itself
    /// once Creative Cloud has synced the change.
    /// </summary>
    private void OpenAdobeFontsPages(IReadOnlyList<FaceRow> faces)
    {
        if (faces.Count == 0) return;
        var pages = _engine.AdobeFonts.FamilyPages(faces);
        const int MaxTabs = 4;
        var open = pages.Count > MaxTabs ? new[] { ("", Core.Sources.AdobeFontsSource.MyFontsPage) } : pages.ToArray();
        foreach (var (_, url) in open)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Msg.Show(this, $"WBFonts couldn't open your browser:\n\n{url}", "Deactivate in Adobe Fonts", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        var named = open.Select(p => p.Item1).Where(n => n.Length > 0).ToList();
        string where = named.Count == 0 ? "your fonts on fonts.adobe.com"
            : named.Count == 1 ? $"{named[0]} on fonts.adobe.com" : $"{string.Join(", ", named)} on fonts.adobe.com";
        ShowStatus($"Opened {where}. Deactivate there; Creative Cloud then removes the fonts from this PC and WBFonts updates by itself.");
    }

    private async void ActivateIds(List<long> ids, ActivationMode mode)
    {
        if (ids.Count == 0 || _busy) return;
        var before = ActivationOf(ids);
        var result = await Run(() => _engine.Activation.Activate(ids, mode), "Activating…");
        if (result is null) return;
        var conflicts = result.Issues.Where(i => i.Problem == ActivationProblem.ConflictsWithActiveFont).ToList();
        int changed = result.FilesChanged;
        if (conflicts.Count > 0)
        {
            string sample = string.Join("\n", conflicts.Take(6).Select(c => "• " + c.Describe())) + (conflicts.Count > 6 ? $"\n…and {conflicts.Count - 6} more" : "");
            int choice = Dialogs.Choose(this, "Font conflict",
                $"{conflicts.Count} font(s) have the same name as a font that is already active:\n\n{sample}\n\nActivate these and deactivate the ones they clash with?",
                "Replace active fonts", "Keep what is active");
            if (choice == 0)
            {
                var retry = await Run(() => _engine.Activation.Activate(conflicts.Select(c => c.Face.Id).ToList(), mode, replaceConflicts: true), "Activating…");
                if (retry is not null) { changed += retry.FilesChanged; result = new ActivationResult(changed, result.Issues.Except(conflicts).Concat(retry.Issues).ToList()); }
            }
            else result = new ActivationResult(changed, result.Issues.Except(conflicts).ToList());
        }
        if (changed > 0) RememberActivation("activating " + FontCount(ids.Count), before);
        Report(result, changed, "activated");
        AfterChange(); // the list shows the new state before any question about starting at sign-in
        if (mode == ActivationMode.Permanent && changed > 0) OfferAutoStart();
    }

    private async void DeactivateIds(List<long> ids)
    {
        if (ids.Count == 0 || _busy) return;
        // Google fonts are deleted when deactivated; they download again in one click from Browse all families.
        var before = ActivationOf(ids);
        var (result, deleted) = await Run(() => _engine.Deactivate(ids), "Deactivating…");
        if (result is null) return;
        if (result.FilesChanged > 0) RememberActivation("deactivating " + FontCount(ids.Count), before);
        Report(result, result.FilesChanged, "deactivated");
        if (deleted > 0 && result.Issues.Count == 0)
            ShowStatus((result.FilesChanged > 0 ? $"{result.FilesChanged:N0} font file(s) deactivated. " : "") +
                       $"Deleted {deleted:N0} Google Fonts file(s); download them again from Google Fonts › Browse all families.");
        if (deleted > 0) BuildNavigation();
        AfterChange();
    }

    /// <summary>The Google Fonts libraries' ids: their fonts are deleted, not just switched off, when deactivated.</summary>
    private HashSet<long> GoogleLibraryIds() => _db.GetLibraries().Where(l => l.Kind == LibraryKind.Google).Select(l => l.Id).ToHashSet();

    public async void DeactivateAll()
    {
        var before = ActivationOf(_db.GetFaces(new FaceQuery { Active = true }).Where(f => !f.IsReadOnly).Select(f => f.Id).ToList());
        var result = await Run(() => _engine.Activation.DeactivateAll(), "Deactivating…");
        if (result is null) return;
        if (result.FilesChanged > 0) RememberActivation("deactivating all fonts", before);
        Report(result, result.FilesChanged, "deactivated");
        AfterChange();
    }

    private void Report(ActivationResult result, int changed, string verb)
    {
        ShowStatus(changed == 0 && result.Issues.Count == 0 ? "Nothing to change." : $"{changed:N0} font file(s) {verb}." + (result.Issues.Count > 0 ? $" {result.Issues.Count:N0} could not be changed." : ""));
        if (result.Issues.Count == 0) return;
        string text = string.Join("\n", result.Issues.Take(10).Select(i => "• " + i.Describe())) + (result.Issues.Count > 10 ? $"\n…and {result.Issues.Count - 10} more" : "");
        Msg.Show(this, text, "Some fonts were not changed", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Permanent activation depends on WBFonts running at sign-in, so offer that once when it is first needed.</summary>
    private void OfferAutoStart()
    {
        if (Shell.StartsAtSignIn || _db.GetSetting("autostart.asked") == "true") return;
        _db.SetSetting("autostart.asked", "true");
        int choice = Dialogs.Choose(this, "Keep fonts active after restart",
            "Windows forgets activated fonts when you sign out. WBFonts turns the ones you keep active back on when it starts.\n\nStart WBFonts automatically when you sign in?",
            "Start at sign-in", "Not now");
        if (choice == 0) Shell.StartsAtSignIn = true;
    }

    private void AfterChange()
    {
        BuildNavigation();
        LoadFaces();
        StudyNewFonts();
    }

    /// <summary>Works out the shapes of fonts not studied yet, in the background, so Find similar doesn't have to wait.</summary>
    private void StudyNewFonts()
    {
        if (_exiting) return;
        try { _similarity.StudyInBackground(_lifetime.Token); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or Microsoft.Data.Sqlite.SqliteException) { }
        _studyTimer.Start();
    }

    // While fonts are being studied, the status bar says how far it has got (for more than a handful); every minute the
    // study is checked again, which also gets past a font that made it hang.
    private readonly DispatcherTimer _studyTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int _studyTicks, _studyShownTotal;

    private void OnStudyTick(object? sender, EventArgs e)
    {
        if (_exiting) { _studyTimer.Stop(); return; }
        if (++_studyTicks % 60 == 0) { StudyNewFonts(); PruneSimilarSearches(); }
        if (_similarity.IsStudying)
        {
            int total = _similarity.Total;
            if (total >= 10)
            {
                StudyText.Text = $"Studying fonts for Find similar: {_similarity.Done:N0} of {total:N0}";
                StudyText.Visibility = Visibility.Visible;
                _studyShownTotal = total;
                _studyReadyTicks = 0;
            }
        }
        else if (_studyShownTotal > 0)
        {
            StudyText.Text = $"Find similar is ready ({_studyShownTotal:N0} fonts studied)";
            _studyShownTotal = 0;
            _studyReadyTicks = 6; // shown for a few seconds
        }
        else if (_studyReadyTicks > 0 && --_studyReadyTicks == 0) StudyText.Visibility = Visibility.Collapsed;
    }
    private int _studyReadyTicks;

    private void UpdateCounts() => DisplayCounts(_db.GetCounts(managedOnly: false));

    private void DisplayCounts((int Faces, int Families, int Files, int Active) c)
    {
        CountsText.Text = $"{c.Faces:N0} fonts · {c.Families:N0} families · ";
        ActiveCountText.Text = $"{c.Active:N0} active";
    }

    /// <summary>Runs engine work off the UI thread with the progress bar showing; returns default on failure after telling the user.</summary>
    private async Task<T?> Run<T>(Func<T> work, string status, IProgress<ImportProgress>? _ = null)
    {
        if (_busy) return default;
        _busy = true;
        ShowStatus(status);
        Progress.IsIndeterminate = true;
        Progress.Visibility = Visibility.Visible;
        try { return await Task.Run(work); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or ArgumentException or System.Net.Http.HttpRequestException or TaskCanceledException or Microsoft.Data.Sqlite.SqliteException)
        {
            ShowStatus("");
            Msg.Show(this, ex.Message, "WBFonts", MessageBoxButton.OK, MessageBoxImage.Warning);
            return default;
        }
        finally { _busy = false; Progress.Visibility = Visibility.Collapsed; Progress.IsIndeterminate = false; }
    }

    private IProgress<ImportProgress> ProgressReporter(string verb) => new Progress<ImportProgress>(p =>
    {
        if (p.Total <= 0) return;
        Progress.IsIndeterminate = false;
        Progress.Maximum = p.Total;
        Progress.Value = p.Done;
        if (p.CurrentFile.Length > 0) ShowStatus($"{verb} {p.Done:N0} of {p.Total:N0} — {Path.GetFileName(p.CurrentFile)}");
    });

    // ---- adding and removing fonts -----------------------------------------

    private long TargetLibraryId() =>
        _node is { LibraryId: long id, LibraryKind: LibraryKind.Local } ? id : _engine.EnsureDefaultLibrary().Id;

    private void OnAddFonts(object sender, RoutedEventArgs e) => AddFontsInto(TargetLibraryId());

    private void AddFontsInto(long libraryId)
    {
        var dialog = new OpenFileDialog { Title = "Add fonts", Multiselect = true, Filter = "Fonts|*.ttf;*.otf;*.ttc;*.otc;*.pfb|All files|*.*" };
        if (dialog.ShowDialog(this) == true) ImportPaths(libraryId, dialog.FileNames);
    }

    private FolderSearchWindow? _folderSearch;

    private void OnSearchFolder(object sender, RoutedEventArgs e)
    {
        if (_folderSearch is { IsLoaded: true })
        {
            if (_folderSearch.WindowState == WindowState.Minimized) _folderSearch.WindowState = WindowState.Normal;
            _folderSearch.Activate();
            return;
        }
        _folderSearch = new FolderSearchWindow(_db, TargetLibraryId(), (library, files, set) => ImportPathsAsync(library, files, set),
            _engine.VaultFolder, _engine.Library.DeletedRoot) { Owner = this };
        _folderSearch.Closed += (_, _) => _folderSearch = null;
        _folderSearch.Show();
    }

    private void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Add a folder of fonts", Multiselect = true };
        if (dialog.ShowDialog(this) == true) ImportPaths(TargetLibraryId(), dialog.FolderNames);
    }

    /// <summary>
    /// Adds font files and folders to a library, and to a set when one is given. With <paramref name="foldersAsSets"/>
    /// (a drop on a library or set), each folder becomes a set of its own, named after the folder, inside the set or
    /// library it was dropped on; a set of that name already there is used instead of making another.
    /// </summary>
    private async void ImportPaths(long libraryId, IEnumerable<string> paths, long? setId = null, bool foldersAsSets = false) =>
        await ImportPathsAsync(libraryId, paths, setId, foldersAsSets);

    /// <summary>As <see cref="ImportPaths"/>; false when nothing ran because WBFonts was busy or the import failed.</summary>
    private async Task<bool> ImportPathsAsync(long libraryId, IEnumerable<string> paths, long? setId = null, bool foldersAsSets = false)
    {
        var list = paths.ToList();
        var folders = foldersAsSets ? list.Where(Directory.Exists).ToList() : new List<string>();
        var loose = list.Except(folders).ToList();
        bool copy = SettingsWindow.CopiesToVault(_db);
        var progress = ProgressReporter("Adding");
        var results = await Run(() =>
        {
            var done = new List<(string? Folder, ImportResult Result)>();
            if (loose.Count > 0) done.Add((null, _engine.Library.Import(libraryId, loose, copy, progress)));
            foreach (string folder in folders) done.Add((folder, _engine.Library.Import(libraryId, new[] { folder }, copy, progress)));
            return done;
        }, "Adding fonts…");
        if (results is null) return false;

        var sets = new List<string>();
        foreach (var (folder, r) in results)
        {
            var ids = r.FaceIds.Concat(r.ExistingFaceIds).Distinct().ToList();
            long? target = setId;
            if (folder is not null && ids.Count > 0)
            {
                string name = FolderSetName(folder);
                var set = _db.GetSets(libraryId).FirstOrDefault(s => s.ParentId == setId && string.Equals(s.Name, name, StringComparison.CurrentCultureIgnoreCase))
                          ?? _db.CreateSet(libraryId, name, setId);
                target = set.Id;
                sets.Add(set.Name);
            }
            if (target is long t && ids.Count > 0) _db.AddFacesToSet(t, folder is null ? r.FaceIds.ToList() : ids);
        }

        int faces = results.Sum(x => x.Result.FacesAdded), files = results.Sum(x => x.Result.FilesAdded), present = results.Sum(x => x.Result.AlreadyPresent);
        var skipped = results.SelectMany(x => x.Result.Skipped).ToList();
        ShowStatus($"Added {faces:N0} fonts from {files:N0} files to {_libraryNames.GetValueOrDefault(libraryId, "the library")}." +
                   (present > 0 ? $" {present:N0} were already there." : "") +
                   (sets.Count == 1 ? $" They are in the set “{sets[0]}”." : sets.Count > 1 ? $" They are in {sets.Count:N0} sets named after their folders." : "") +
                   (skipped.Count > 0 ? $" {skipped.Count:N0} could not be read." : ""));
        AfterChange();
        return true;
    }

    /// <summary>A folder's name for the set made from it ("D" for the root of drive D:).</summary>
    private static string FolderSetName(string folder)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        return name.Length > 0 ? name : folder.TrimEnd('\\', '/', ':');
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : e.Data.GetDataPresent(FaceDragFormat) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        e.Handled = true;
        // Adobe documents dropped on the window get their fonts activated; font files are added as before.
        var documents = files.Where(f => File.Exists(f) && WBFonts.Core.Fonts.DocumentFonts.IsDocument(f)).ToList();
        foreach (string document in documents) ActivateForDocument(document);
        var rest = files.Except(documents).ToList();
        if (rest.Count == 0) return;
        // Dropped on the list of a library or set, folders become sets there, as when dropped on its name.
        if (_node is { LibraryId: long library, LibraryKind: LibraryKind.Local }) ImportPaths(library, rest, _node.SetId, foldersAsSets: true);
        else ImportPaths(TargetLibraryId(), rest);
    }

    // ---- fonts for a document ---------------------------------------------------------

    private void OnActivateForDocument(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Activate the fonts a document uses",
            Filter = "Adobe documents|*.indd;*.idml;*.ai;*.psd;*.psb;*.pdf;*.eps|All files|*.*",
        };
        if (dialog.ShowDialog(this) == true) ActivateForDocument(dialog.FileName);
    }

    /// <summary>
    /// Reads the fonts a document uses, activates (Temporary) the ones in your libraries, and says what was found. Done
    /// before the document is opened, the app finds its fonts ready and shows no Missing Fonts dialog.
    /// </summary>
    private async void ActivateForDocument(string path)
    {
        string name = Path.GetFileName(path);
        IReadOnlyList<WBFonts.Core.Fonts.DocumentFont> fonts;
        try { fonts = await Task.Run(() => WBFonts.Core.Fonts.DocumentFonts.Read(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Msg.Show(this, $"WBFonts could not read the fonts in {name}:\n\n{ex.Message}", "Activate fonts for document", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (fonts.Count == 0)
        {
            Msg.Show(this, $"{name} does not list any fonts WBFonts can read. Photoshop files without text layers use no fonts; for other files, " +
                           "save them again in a current version of the app.", "Activate fonts for document", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var result = await Run(() => _engine.Finder.ActivateFor(fonts), $"Finding the fonts for {name}…");
        if (result is null) return;
        AfterChange();
        if (result.Activated > 0) OfferAutoStart(); // they were activated Permanent

        string List(IEnumerable<string> names)
        {
            var all = names.ToList();
            return string.Join("\n", all.Take(8).Select(n => "    " + n)) + (all.Count > 8 ? $"\n    …and {all.Count - 8:N0} more" : "");
        }
        var found = result.Matches.Where(m => m.Status == WBFonts.Core.Library.FindStatus.Found).ToList();
        var activated = found.Where(m => !result.WasAdded(m)).ToList();
        var added = found.Where(result.WasAdded).ToList();
        var missing = result.Matches.Where(m => m.Status == WBFonts.Core.Library.FindStatus.NotFound).ToList();
        var other = result.Matches.Where(m => m.Status is WBFonts.Core.Library.FindStatus.TurnedOffInWindows or WBFonts.Core.Library.FindStatus.FileMissing).ToList();
        var type1 = result.Matches.Where(m => m.IsType1 && m.Status is WBFonts.Core.Library.FindStatus.Found or WBFonts.Core.Library.FindStatus.Available).ToList();
        var text = new System.Text.StringBuilder($"{name} uses {fonts.Count:N0} font(s).\n\n");
        if (activated.Count > 0) text.Append($"Activated from your libraries ({activated.Count:N0}):\n").Append(List(activated.Select(m => m.Face!.FullName))).Append("\n\n");
        if (added.Count > 0)
            text.Append($"Found in the font folder, added to the set “{result.AddedFromFontFolder!.SetName}” and activated ({added.Count:N0}):\n")
                .Append(List(added.Select(m => m.Face!.FullName))).Append("\n\n");
        int available = result.Count(WBFonts.Core.Library.FindStatus.Available);
        if (available > 0) text.Append($"Already available ({available:N0}): active, installed in Windows, or synced by Adobe Fonts.\n\n");
        if (other.Count > 0)
            text.Append($"Found but not usable ({other.Count:N0}):\n").Append(List(other.Select(m => m.Wanted.Display + (m.Status == WBFonts.Core.Library.FindStatus.FileMissing
                ? " (file missing)" : " (turned off in Windows)")))).Append("\n\n");
        if (missing.Count > 0) text.Append(_engine.Finder.FontFolder is { Enabled: true } ? $"Not in WBFonts or the font folder ({missing.Count:N0}):\n" : $"Not in WBFonts ({missing.Count:N0}):\n").Append(List(missing.Select(m => m.Wanted.Display))).Append("\n\n");
        if (type1.Count > 0) text.Append($"{type1.Count:N0} of these are PostScript Type 1 fonts, which Adobe apps no longer load. Clean up PostScript fonts can convert them.\n\n");
        if (result.Problems.Count > 0) text.Append(string.Join("\n", result.Problems.Take(5))).Append("\n\n");
        ShowStatus($"{name}: {found.Count:N0} font(s) activated, {available:N0} already available, {missing.Count:N0} not in WBFonts." +
                   (added.Count > 0 ? $" {added.Count:N0} came from the font folder and are in the set “{result.AddedFromFontFolder!.SetName}”." : ""));
        if (Dialogs.Choose(this, "Activate fonts for document", text.ToString().TrimEnd(), withCancel: false, "Open document", "Close") == 0)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception ex) { ShowStatus($"Could not open {name}: {ex.Message}"); }
        }
    }

    private bool _dropped;

    private void OnNavDrop(object sender, DragEventArgs e)
    {
        if (sender is not TreeViewItem { DataContext: NavNode node }) return;
        ClearDropTarget();
        if (DropSet(e, node)) return;
        if (e.Data.GetData(FaceDragFormat) is long[] ids)
        {
            e.Handled = true;
            if (DropFaces(ids, node, CopyHeld(e)) is { } message) { _dropped = true; ShowStatus(message); AfterChange(); }
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] files && node is { LibraryId: long libraryId, LibraryKind: LibraryKind.Local })
        {
            e.Handled = true;
            ImportPaths(libraryId, files, node.SetId, foldersAsSets: true);
        }
    }

    // What a drop on each row would do, worked out once per row (and Ctrl state) for the drag in progress.
    private readonly Dictionary<string, DragDropEffects> _dropPreview = new();
    private long? _dragFromSet; // the set being viewed when the drag started: a plain drop into another set moves fonts out of it

    private static bool CopyHeld(DragEventArgs e) => (e.KeyStates & DragDropKeyStates.ControlKey) != 0;

    /// <summary>What dropping these fonts on a sidebar row does, or None when it would change nothing.</summary>
    private DragDropEffects FaceDropEffect(long[] ids, NavNode node, bool copy)
    {
        if (node is not { LibraryId: long library, LibraryKind: LibraryKind.Local }) return DragDropEffects.None;
        string key = node.Key + (copy ? "+copy" : "");
        if (_dropPreview.TryGetValue(key, out var known)) return known;
        var faces = _db.GetFacesByIds(ids);
        var linked = _db.GetLinkedFaces(library, faces.Select(f => f.Id).ToList());
        bool inLibrary(FaceRow f) => f.LibraryId == library || linked.Contains(f.Id);
        bool changesLibrary = faces.Any(f => !inLibrary(f));
        bool joins = node.SetId is long set
                     && faces.Count > _db.GetFaces(new FaceQuery { SetId = set, IncludeChildSets = false }).Count(f => ids.Contains(f.Id));
        bool leavesSource = !copy && node.SetId is long target && _dragFromSet is long from && from != target;
        var effect = !changesLibrary && !joins && !leavesSource ? DragDropEffects.None
            : copy ? DragDropEffects.Copy
            : faces.Any(f => _localLibraryIds.Contains(f.LibraryId) && f.LibraryId != library) || leavesSource ? DragDropEffects.Move
            : DragDropEffects.Link;
        _dropPreview[key] = effect;
        return effect;
    }

    /// <summary>
    /// Drops fonts on a library or set (see <see cref="LibraryService.Place"/>). Dragged from one set to another, they
    /// move out of the first set; with Ctrl held they are copied and stay in both. Returns what happened, or null.
    /// </summary>
    private string? DropFaces(long[] ids, NavNode node, bool copy)
    {
        if (node is not { LibraryId: long library, LibraryKind: LibraryKind.Local }) return null;
        var before = _db.SnapshotUsage(ids);
        var result = _engine.Library.Place(ids, library, node.SetId, copy);
        int leftSource = 0;
        if (!copy && node.SetId is long target && _dragFromSet is long from && from != target)
        {
            leftSource = ids.Length;
            _db.RemoveFacesFromSet(from, ids);
        }
        string text = PlacedText(result, node.Title, node.SetId is not null, copy);
        if (leftSource > 0) text += " They were taken out of the set they were dragged from.";
        if (result.Changed || leftSource > 0) Remember($"putting {FontCount(ids.Length)} in {node.Title}", () => _db.Restore(before));
        return result.Changed || leftSource > 0 ? text : null;
    }

    private static string PlacedText(PlaceResult r, string target, bool isSet, bool copy = false)
    {
        var parts = new List<string>();
        if (isSet && r.AddedToSet > 0) parts.Add($"{(copy ? "Copied" : "Added")} {r.AddedToSet:N0} font(s) to {target}.");
        if (r.Moved > 0) parts.Add(isSet ? $"{r.Moved:N0} moved from another library into this set's library." : $"Moved {r.Moved:N0} font(s) to {target}.");
        if (r.Linked > 0) parts.Add($"{r.Linked:N0} font(s) from other libraries or from Windows, Adobe or Google linked{(isSet ? "" : " into " + target)}; they stay where they are.");
        return parts.Count > 0 ? string.Join(" ", parts) : $"Those fonts are already in {target}.";
    }

    // ---- drop target highlight and opening rows while dragging -------------------

    private NavNode? _dropTarget, _dragHover;
    private DispatcherTimer? _expandTimer;

    private void ShowDropTarget(NavNode? node)
    {
        if (ReferenceEquals(node, _dropTarget)) return;
        if (_dropTarget is not null) _dropTarget.IsDropTarget = false;
        _dropTarget = node;
        if (node is not null) node.IsDropTarget = true;
    }

    private void ClearDropTarget()
    {
        ShowDropTarget(null);
        _dragHover = null;
        _expandTimer?.Stop();
    }

    /// <summary>Hovering over a closed library or set while dragging opens it, so its sets can be reached.</summary>
    private void HoverWhileDragging(NavNode node)
    {
        if (ReferenceEquals(node, _dragHover)) return;
        _dragHover = node;
        _expandTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        _expandTimer.Stop();
        _expandTimer.Tick -= OnExpandTimer;
        _expandTimer.Tick += OnExpandTimer;
        if (node.Children.Count > 0 && !node.IsExpanded) _expandTimer.Start();
    }

    private void OnExpandTimer(object? sender, EventArgs e)
    {
        _expandTimer?.Stop();
        if (_dragHover is { IsExpanded: false } node) node.IsExpanded = true;
    }

    private void OnNavDragLeave(object sender, DragEventArgs e)
    {
        // Moving between rows also raises this; the next DragOver puts the outline back at once.
        ShowDropTarget(null);
    }

    // A press on a selected row or family would change the selection at once (to just that row, or, with Ctrl, without
    // it), leaving the wrong fonts to drag. The change waits for the release instead, and is dropped if a drag starts.
    private Action? _pendingSelection;

    private void OnFaceListMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _pendingSelection = null;
        var source = (DependencyObject)e.OriginalSource;
        // Buttons in a row (the family arrow, the expander) keep their clicks.
        _dragArmed = FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(source) is null
                     && (ItemsControl.ContainerFromElement(FaceList, source) is ListViewItem || FindFamilyGroup(source) is not null);
        bool shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (_dragArmed && ItemsControl.ContainerFromElement(FaceList, source) is ListViewItem { DataContext: FaceItem clicked })
        {
            if (shiftHeld)
            {
                if (SelectRangeTo(clicked, null)) { FaceList.Focus(); _dragArmed = false; e.Handled = true; }
                return;
            }
            SetAnchor(clicked, null);
        }
        if (!_dragArmed || ItemsControl.ContainerFromElement(FaceList, source) is not ListViewItem { IsSelected: true, DataContext: FaceItem pressed }) return;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = shiftHeld;
        if (shift) return;
        if (ctrl) _pendingSelection = () => FaceList.SelectedItems.Remove(pressed);
        else if (FaceList.SelectedItems.Count > 1) _pendingSelection = () => { FaceList.SelectedItems.Clear(); FaceList.SelectedItem = pressed; };
        else return;
        FaceList.Focus();
        e.Handled = true;
    }

    private void OnFaceListMouseUp(object sender, MouseButtonEventArgs e)
    {
        var pending = _pendingSelection;
        _pendingSelection = null;
        _dragArmed = false;
        pending?.Invoke();
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        for (; d is not null && d is not ListView; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is T found) return found;
        return null;
    }

    private static FamilyGroup? FindFamilyGroup(DependencyObject? d)
    {
        for (; d is not null && d is not ListViewItem && d is not ListView; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is FrameworkElement { DataContext: FamilyGroup group }) return group;
        return null;
    }

    private void OnFaceListMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragArmed || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(null) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragArmed = false;
        _pendingSelection = null; // dragging keeps the selection as it is
        var sel = Selected;
        var ids = sel.Select(f => f.Id).ToArray();
        if (ids.Length == 0) return;
        string before = StatusText.Text;
        ShowStatus($"Drop {ids.Length:N0} font(s) on a library or set to move them there; hold Ctrl to copy instead. Windows, Adobe and Google fonts are always linked and stay where they are.");
        _dropped = false;
        _dropPreview.Clear();
        _dragFromSet = _node?.SetId;
        try { DragDrop.DoDragDrop(FaceList, new DataObject(FaceDragFormat, ids), DragDropEffects.Move | DragDropEffects.Copy | DragDropEffects.Link); }
        finally
        {
            ClearDropTarget();
            if (!_dropped) ShowStatus(before);
        }
    }

    /// <summary>
    /// Removes the selected fonts from WBFonts (Del): they are switched off and leave the catalogue, but no file is
    /// touched, so nothing needs confirming and Ctrl+Z puts them back. Windows, Adobe and Google fonts linked into a
    /// library are unlinked from it. Deleting files is Delete font files (Shift+Del).
    /// </summary>
    private async void OnRemoveFaces(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var chosen = Selected;
        var links = _node is { LibraryId: long } ? chosen.Where(f => f.IsLink).Select(f => f.Id).ToList() : new List<long>();
        var ids = chosen.Where(f => !f.Row.IsReadOnly && !f.IsLink).Select(f => f.Id).ToList();
        if (links.Count == 0 && ids.Count == 0)
        {
            if (chosen.Count > 0) ShowStatus("Windows and Adobe fonts can't be removed from WBFonts; turn them off in Windows, or deactivate them in Adobe Fonts.");
            return;
        }
        var linkUsage = links.Count > 0 ? _db.SnapshotUsage(links) : null;
        var snapshot = _db.SnapshotFacesFiles(ids);
        int unlinked = links.Count > 0 && _node is { LibraryId: long linkLibrary } ? _db.UnlinkFaces(links, linkLibrary) : 0;
        int? removed = ids.Count == 0 ? 0 : await Run<int?>(() => _engine.Library.Remove(ids), "Removing…");
        RememberRemoval("removing " + FontCount(ids.Count + unlinked), removed is null ? new CatalogueSnapshot() : snapshot, linkUsage);
        if (removed is null) { AfterChange(); return; }
        var parts = new List<string>();
        if (ids.Count > 0) parts.Add($"Removed {FontCount(ids.Count)} from WBFonts; their files are where they were.");
        if (unlinked > 0) parts.Add($"Unlinked {FontCount(unlinked)} from {_node?.Title ?? "the library"}; they are still in Windows, Adobe or Google Fonts.");
        ShowStatus(string.Join(" ", parts) + " Ctrl+Z puts them back.");
        AfterChange();
    }

    private void OnToggleFavorite(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        bool favourite = !sel.All(f => f.Row.Favorite);
        RememberUsage((favourite ? "making " : "unmaking ") + FontCount(sel.Count) + " favorite", sel.Select(f => f.Id).ToList());
        _db.SetFavorite(sel.Select(f => f.Id).ToList(), favourite);
        LoadFaces();
    }

    /// <summary>"Add to set" and "Move to library": the same rules as dragging the selection there.</summary>
    private void PlaceSelection(long libraryId, long? setId, string name)
    {
        RememberUsage($"putting {FontCount(SelectedIds.Count)} in {name}", SelectedIds);
        ShowStatus(PlacedText(_engine.Library.Place(SelectedIds, libraryId, setId), name, setId is not null));
        AfterChange();
    }

    private void OnFaceMenuOpened(object sender, RoutedEventArgs e)
    {
        var ids = SelectedIds;
        PinMenu.IsEnabled = ids.Count > 0;
        AddToSetMenu.Items.Clear();
        foreach (var set in _db.GetSets())
        {
            var mi = new MenuItem { Header = $"{_libraryNames.GetValueOrDefault(set.LibraryId, "")} › {set.Name}" };
            mi.Click += (_, _) => PlaceSelection(set.LibraryId, set.Id, set.Name);
            AddToSetMenu.Items.Add(mi);
        }
        AddToSetMenu.IsEnabled = AddToSetMenu.Items.Count > 0;
        RemoveFromSetItem.Visibility = _node?.SetId is null ? Visibility.Collapsed : Visibility.Visible;
        RemoveFacesItem.InputGestureText = _node?.SetId is null ? "Del" : ""; // in a set, Del takes fonts out of the set
        CleanUpPostScriptItem.Visibility = Selected.Any(f => f.Row.Format == WBFonts.Core.Fonts.FontFormat.PostScriptType1 && !f.Row.IsReadOnly)
            ? Visibility.Visible : Visibility.Collapsed;
        var windowsFonts = Selected.Where(f => f.Row.Storage == StorageKind.System).ToList();
        WindowsOffItem.Visibility = windowsFonts.Any(f => f.Row.IsActive) ? Visibility.Visible : Visibility.Collapsed;
        WindowsOnItem.Visibility = windowsFonts.Any(f => !f.Row.IsActive) ? Visibility.Visible : Visibility.Collapsed;
        AdobeOffItem.Visibility = Selected.Any(f => f.Row.Storage == StorageKind.Adobe) ? Visibility.Visible : Visibility.Collapsed;
        var google = _db.GetLibraries().Where(l => l.Kind == LibraryKind.Google).Select(l => l.Id).ToHashSet();
        DeleteFilesItem.IsEnabled = Selected.Any(f => LibraryService.CanDelete(f.Row, google));

        MoveToLibraryMenu.Items.Clear();
        foreach (var lib in _db.GetLibraries().Where(l => l.Kind == LibraryKind.Local))
        {
            var mi = new MenuItem { Header = lib.Name };
            mi.Click += (_, _) => PlaceSelection(lib.Id, null, lib.Name);
            MoveToLibraryMenu.Items.Add(mi);
        }
        ClassifyMenu.Items.Clear();
        foreach (string c in Classifier.All.Union(_db.GetClassifications()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var mi = new MenuItem { Header = c };
            mi.Click += (_, _) => { RememberUsage($"classifying {FontCount(ids.Count)} as {c}", ids); _db.SetClassification(ids, c); LoadFaces(); };
            ClassifyMenu.Items.Add(mi);
        }
        FillMoveToFamilyMenu();
    }

    private void OnRemoveFromSet(object sender, RoutedEventArgs e)
    {
        if (_node?.SetId is not long setId) return;
        var ids = SelectedIds;
        if (ids.Count == 0) return;
        RememberUsage($"taking {FontCount(ids.Count)} out of {_node.Title}", ids);
        _db.RemoveFacesFromSet(setId, ids);
        ShowStatus($"Took {ids.Count:N0} font(s) out of {_node.Title}. They are still in the library. Ctrl+Z puts them back.");
        AfterChange();
    }

    private void OnReveal(object sender, RoutedEventArgs e)
    {
        if (FaceList.SelectedItem is FaceItem item) Shell.RevealInExplorer(item.FilePath);
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        var ids = SelectedIds;
        if (ids.Count == 0) return;
        var dialog = new OpenFolderDialog { Title = "Export font files to a folder" };
        if (dialog.ShowDialog(this) != true) return;
        string folder = dialog.FolderName;
        int? copied = await Run<int?>(() => _engine.Library.Export(ids, folder), "Exporting…");
        if (copied is null) return;
        int adobe = Selected.Count(f => f.Row.Storage == StorageKind.Adobe);
        ShowStatus($"Exported {copied:N0} file(s) to {folder}." + (adobe > 0 ? $" {adobe:N0} Adobe font(s) were left out; Adobe's license keeps them inside Creative Cloud." : ""));
    }

    // ---- libraries, sets, tools --------------------------------------------

    private void OnSettings(object sender, RoutedEventArgs e) =>
        new SettingsWindow(_db, _engine.VaultFolder, MoveFontFolderAsync, _engine.GooglePreviews, OnClearGooglePreviews,
            _engine.Sharing, SetSharing, SyncNowAsync) { Owner = this }.ShowDialog();

    private void OnAbout(object sender, RoutedEventArgs e)
    {
        string version = WBFonts.Core.Updates.UpdateService.CurrentVersion;
        Msg.Show(this, $"WBFonts {version}\nWarm Butter Design\n\nA font manager for Windows: libraries and sets, activation on demand, " +
                       "Google Fonts and the fonts Adobe Creative Cloud has synced.\n\n" +
                       $"Copyright (c) 2026 Warm Butter Design. Free and open source under the MIT License.\n\n{HelpLinks.WarmButter}\n{HelpLinks.Repository}", "About WBFonts");
    }

    private void OnNewLibrary(object sender, RoutedEventArgs e)
    {
        if (Dialogs.Ask(this, "New library", "Library name") is not { } name) return;
        var lib = _db.CreateLibrary(name);
        _node = new NavNode { Key = "lib:" + lib.Id, Title = name };
        BuildNavigation();
        ReloadCurrent();
    }

    private void OnNewSet(object sender, RoutedEventArgs e) => NewSet(TargetLibraryId(), _node?.SetId);

    private void NewSet(long libraryId, long? parentId)
    {
        string where = parentId is long pid ? _db.GetSets(libraryId).FirstOrDefault(x => x.Id == pid)?.Name ?? ""
            : _libraryNames.GetValueOrDefault(libraryId, "");
        if (Dialogs.Ask(this, where.Length > 0 ? $"New set in {where}" : "New set", "Set name") is not { } name) return;
        var set = _db.CreateSet(libraryId, name, parentId);
        var ids = SelectedIds;
        var before = _db.SnapshotUsage(ids);
        if (ids.Count > 0 && Dialogs.Choose(this, "New set", $"Add the {ids.Count:N0} selected font(s) to \"{name}\"?", "Add them", "Leave it empty") == 0)
            _engine.Library.Place(ids, libraryId, set.Id);
        Remember($"making the set \"{name}\"", () => { _db.Restore(before); _db.DeleteSet(set.Id); });
        _node = new NavNode { Key = "set:" + set.Id, Title = name };
        BuildNavigation();
        ReloadCurrent();
    }

    private void OnSaveSmartSet(object sender, RoutedEventArgs e)
    {
        string text = SearchBox.Text.Trim();
        if (text.Length == 0) { Msg.Show(this, "Type a search first; the smart set will keep showing whatever matches it.", "Smart set", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        if (Dialogs.Ask(this, "Save search as smart set", "Name", text) is not { } name) return;
        var smart = _db.AddSmartSet(name, (_node?.Query ?? new FaceQuery()) with { Text = text, SearchIn = _searchIn });
        Remember($"saving the smart set \"{name}\"", () => _db.DeleteSmartSet(smart.Id));
        SearchBox.Clear();
        _node = new NavNode { Key = "smart:" + smart.Id, Title = name };
        BuildNavigation();
        ReloadCurrent();
    }

    private async void DeleteLibrary(long libraryId, string name)
    {
        int count = _db.GetFaces(new FaceQuery { LibraryId = libraryId }).Count;
        if (Msg.Show(this, $"Delete the library \"{name}\" and its {count:N0} font(s)?\n\nThe fonts leave WBFonts with its sets; their files stay where they are. Ctrl+Z puts it all back.",
                "Delete library", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var snapshot = _db.SnapshotLibrary(libraryId);
        if (await Run<object?>(() => { _engine.Library.DeleteLibrary(libraryId); return true; }, "Deleting library…") is null) return;
        RememberRemoval($"deleting the library \"{name}\"", snapshot);
        _node = null;
        _engine.EnsureDefaultLibrary();
        AfterChange();
    }

    // ---- PostScript clean-up ------------------------------------------------------

    /// <summary>
    /// Retires PostScript Type 1 fonts that have an OpenType or TrueType twin, and converts the others to OpenType in
    /// their own folders. Works on the selected fonts when the selection includes PostScript fonts, otherwise on all.
    /// </summary>
    private async void OnCleanUpPostScript(object sender, RoutedEventArgs e)
    {
        var selected = Selected.Where(f => f.Row.Format == WBFonts.Core.Fonts.FontFormat.PostScriptType1).Select(f => f.Id).ToList();
        var plan = _engine.PostScript.Plan(selected.Count > 0 ? selected : null);
        string scope = selected.Count > 0 ? "the selected fonts" : "your libraries";
        if (plan.Twins.Count == 0 && plan.ToConvert.Count == 0)
        {
            Msg.Show(this, $"There are no PostScript Type 1 fonts in {scope} to clean up." +
                           (plan.InstalledInWindows > 0 ? $"\n\n{plan.InstalledInWindows:N0} PostScript fonts are installed in Windows; WBFonts leaves those to Windows." : ""),
                "Clean up PostScript fonts", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string Examples(IEnumerable<string> names) =>
            string.Join("\n", names.Take(6).Select(n => "    " + n)) + (names.Count() > 6 ? $"\n    …and {names.Count() - 6:N0} more" : "");
        var text = new System.Text.StringBuilder($"PostScript Type 1 fonts in {scope}:\n\n");
        if (plan.Twins.Count > 0)
            text.Append($"{plan.Twins.Count:N0} have an OpenType or TrueType copy. They will be retired, and the copy takes their place in your sets:\n")
                .Append(Examples(plan.Twins.Select(t => $"{t.PostScript.FullName}  →  {t.Twin.FullName} ({t.Twin.Format switch { WBFonts.Core.Fonts.FontFormat.OpenTypePS => "OpenType", WBFonts.Core.Fonts.FontFormat.OpenTypeTT => "OpenType", _ => "TrueType" }})"))).Append("\n\n");
        if (plan.ToConvert.Count > 0)
            text.Append($"{plan.ToConvert.Count:N0} have no modern copy. They can be converted to OpenType (.otf), written into the folder they are in now:\n")
                .Append(Examples(plan.ToConvert.Select(f => f.FullName))).Append("\n\n");
        text.Append("Nothing is deleted: the PostScript files move to a dated folder you can open from the Library menu. " +
                    "Converted fonts keep their outlines, widths, kerning and names, but not their screen hinting.");
        if (plan.ToConvert.Count > 0) text.Append(" Some font licenses do not allow converting fonts to another format; check yours.");
        if (plan.InstalledInWindows > 0) text.Append($"\n\n{plan.InstalledInWindows:N0} PostScript fonts installed in Windows are left as they are.");

        var choices = new List<string>();
        if (plan.ToConvert.Count > 0) choices.Add(plan.Twins.Count > 0 ? "Retire and convert" : "Convert to OpenType");
        if (plan.Twins.Count > 0) choices.Add(plan.ToConvert.Count > 0 ? "Retire copies only" : "Retire PostScript copies");
        int choice = Dialogs.Choose(this, "Clean up PostScript fonts", text.ToString(), choices.ToArray());
        if (choice < 0) return;
        bool convert = plan.ToConvert.Count > 0 && choice == 0;
        var progress = ProgressReporter(convert ? "Converting" : "Retiring");
        var result = await Run(() => _engine.PostScript.Run(plan, convert, progress), convert ? "Converting PostScript fonts…" : "Retiring PostScript fonts…");
        if (result is null) return;
        var parts = new List<string>();
        if (result.Retired > 0) parts.Add($"Retired {result.Retired:N0} PostScript font(s) that had a modern copy.");
        if (result.Converted > 0) parts.Add($"Converted {result.Converted:N0} to OpenType.");
        if (result.Failed.Count > 0) parts.Add($"{result.Failed.Count:N0} could not be changed.");
        ShowStatus(parts.Count > 0 ? string.Join(" ", parts) : "Nothing was changed.");
        AfterChange(); // before the dialog, so the converted fonts start being studied while it is open
        if (result.Failed.Count > 0)
            Msg.Show(this, string.Join("\n", result.Failed.Take(12).Select(f => $"• {f.Font}: {f.Reason}")) +
                           (result.Failed.Count > 12 ? $"\n…and {result.Failed.Count - 12:N0} more" : "") +
                           "\n\nThese fonts were left exactly as they were.", "Some PostScript fonts were not changed", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnOpenFontFolder(object sender, RoutedEventArgs e) => OpenFolder(_engine.VaultFolder);

    private void OnOpenDeletedFolder(object sender, RoutedEventArgs e)
    {
        string folder = _engine.Library.DeletedRoot;
        if (!Directory.Exists(folder))
        {
            Msg.Show(this, "Nothing has been deleted yet. Fonts you delete, retired PostScript fonts and the originals of corrected fonts go here:\n\n" + folder,
                "Deleted folder", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        OpenFolder(folder);
    }

    private static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
    }

    /// <summary>
    /// Deletes the selected fonts' files: they move to the Deleted folder in the font folder and leave the library,
    /// after a warning that says so. Windows, Adobe and Google fonts are left out.
    /// </summary>
    private async void OnDeleteFontFiles(object sender, RoutedEventArgs e)
    {
        var google = _db.GetLibraries().Where(l => l.Kind == LibraryKind.Google).Select(l => l.Id).ToHashSet();
        var chosen = Selected;
        var sel = chosen.Where(f => LibraryService.CanDelete(f.Row, google)).ToList();
        int skipped = chosen.Count - sel.Count;
        if (sel.Count == 0)
        {
            if (chosen.Count > 0)
                Msg.Show(this, "Only your own fonts can be deleted here. Windows fonts can be turned off, Adobe fonts belong to Creative Cloud, and Google Fonts are removed in Google Fonts › Browse all families.",
                    "Delete font files", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        // A collection file holds several fonts and goes as a whole.
        var fileIds = sel.Select(f => f.Row.FileId).ToHashSet();
        int fonts = fileIds.Sum(id => _db.GetFacesByFile(id).Count);
        int outside = sel.Where(f => !_engine.Library.IsInFontFolder(f.Row.FilePath)).Select(f => f.Row.FileId).Distinct().Count();
        var text = new System.Text.StringBuilder();
        text.Append($"Delete {fileIds.Count:N0} font file(s)? ");
        text.Append(fonts > sel.Count ? $"They hold {fonts:N0} fonts, including some you didn't select: a collection file goes as a whole. " : "");
        text.Append("\n\nThe fonts leave WBFonts: they are switched off and taken out of every library and set, with their tags, favorites and notes. ");
        text.Append("Their files move to the Deleted folder in your font folder, so you can still get them back from there:\n\n");
        text.Append(_engine.Library.DeletedFontsRoot);
        if (outside > 0) text.Append($"\n\n{outside:N0} of the files are outside the font folder, and are moved out of their folders too.");
        if (skipped > 0) text.Append($"\n\n{skipped:N0} Windows, Adobe or Google font(s) in the selection are left alone.");
        if (Dialogs.Choose(this, "Delete font files", text.ToString(), "Delete") != 0) return;

        var ids = sel.Select(f => f.Id).ToList();
        var snapshot = _db.SnapshotFacesFiles(ids);
        var progress = ProgressReporter("Deleting");
        var result = await Run(() => _engine.Library.DeleteFiles(ids, progress), "Deleting font files…");
        if (result is null) return;
        if (result.Files > 0)
            Remember($"deleting {result.Files:N0} font file(s)", async () =>
                await Run<int?>(() => _engine.Library.UndoDelete(result, snapshot), "Putting font files back…") is not null);
        ShowStatus(result.Files == 0 ? "No font files were deleted." : $"Deleted {result.Files:N0} font file(s) ({result.Fonts:N0} fonts). They are in the Deleted folder; Ctrl+Z puts them back.");
        AfterChange();
        if (result.Failed.Count > 0)
            Msg.Show(this, string.Join("\n", result.Failed.Take(12).Select(f => $"• {f.Font}: {f.Reason}")) +
                           (result.Failed.Count > 12 ? $"\n…and {result.Failed.Count - 12:N0} more" : "") +
                           "\n\nThese fonts were left as they were.", "Some fonts were not deleted", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Moves the font folder for Settings, after saying what will happen. Returns the font folder afterwards, or null if it didn't move.</summary>
    private async Task<string?> MoveFontFolderAsync(string folder)
    {
        string current = _engine.VaultFolder;
        if (Path.GetFullPath(folder).TrimEnd('\\').Equals(Path.GetFullPath(current).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return null;
        int files = Directory.Exists(current) ? Directory.EnumerateFiles(current, "*", SearchOption.AllDirectories).Count() : 0;
        bool occupied = Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any();
        string text = $"Make this the font folder?\n\n{folder}\n\n" +
                      (files > 0 ? $"The {files:N0} file(s) in the current font folder move there: the fonts copied into WBFonts and the Deleted folder. " +
                                   "Active fonts among them are switched off while they move, then back on." : "Nothing needs to move: the current font folder is empty.") +
                      (occupied ? "\n\nThe folder already has files in it. They stay as they are, beside WBFonts' folders; add them with Search folder for fonts if you want them in a library." : "") +
                      "\n\nFonts you added without copying stay where they are.";
        if (Dialogs.Choose(this, "Font folder", text, files > 0 ? "Move fonts" : "Use this folder") != 0) return null;
        var progress = ProgressReporter("Moving");
        int? moved = await Run<int?>(() => _engine.MoveFontFolder(folder, progress), "Moving the font folder…");
        if (moved is null) return null;
        ShowStatus($"The font folder is now {_engine.VaultFolder}" + (moved > 0 ? $"; {moved:N0} file(s) moved." : "."));
        AfterChange();
        // The new folder may hold a library another computer shares; and a shared library is watched where it now is.
        OfferSharing();
        _engine.StartSharing();
        return _engine.VaultFolder;
    }

    private void OnOpenDataFolder(object sender, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_engine.DataFolder) { UseShellExecute = true });

    private void OnExit(object sender, RoutedEventArgs e) => ((App)Application.Current).ExitApplication();

    private void OnRefreshSources(object sender, RoutedEventArgs e) => RefreshSources();

    private async void RefreshSources()
    {
        var result = await Run(() => (object)_engine.RefreshExternalSources(), "Reading Windows and Adobe fonts…");
        if (result is null) return;
        var (system, adobe) = ((Core.Sources.SourceRefresh, Core.Sources.SourceRefresh))result;
        ShowStatus($"Windows fonts: {system.Total:N0} files ({system.Added:N0} new). Adobe Fonts: {adobe.Total:N0} synced ({adobe.Added:N0} new, {adobe.Removed:N0} gone).");
        AfterChange();
    }

    private VerifyWindow? _verify;

    private void OnVerify(object sender, RoutedEventArgs e) => OpenVerify(fontFolder: false);

    private void OnVerifyFontFolder(object sender, RoutedEventArgs e) => OpenVerify(fontFolder: true);

    /// <summary>Opens Verify on the check asked for and starts it; fonts it finds outside any library are added to the one in view.</summary>
    private void OpenVerify(bool fontFolder)
    {
        _verify?.Close();
        long library = TargetLibraryId();
        _verify = new VerifyWindow(_engine, fontFolder, _libraryNames.GetValueOrDefault(library, "the library"),
            async paths => await ImportPathsAsync(library, paths), AfterChange) { Owner = this };
        _verify.Closed += (_, _) => _verify = null;
        _verify.Show();
        _verify.Start();
    }

    private async void OnImportMonotype(object sender, RoutedEventArgs e)
    {
        string? vault = MonotypeVaultImporter.FindVault();
        if (vault is null)
        {
            var dialog = new OpenFolderDialog { Title = "Choose the Monotype Connect / Suitcase Fusion vault folder (*.fontvault)" };
            if (dialog.ShowDialog(this) != true) return;
            vault = dialog.FolderName;
        }
        int choice = Dialogs.Choose(this, "Import from Monotype Connect",
            $"Import the libraries, sets and favorites from:\n{vault}\n\n" +
            "Copy the fonts: WBFonts gets its own copies and no longer depends on the Monotype vault (uses more disk space).\n\n" +
            "Reference the fonts: nothing is copied, but the fonts stop working here if the Monotype vault is removed.\n\n" +
            "Either way the Monotype vault itself is not changed.",
            "Copy the fonts", "Reference the fonts");
        if (choice < 0) return;
        var progress = ProgressReporter("Importing");
        string folder = vault;
        var r = await Run(() => _engine.MonotypeImporter.Import(folder, choice == 0, progress), "Importing from Monotype Connect…");
        if (r is null) return;
        ShowStatus($"Imported {r.Faces:N0} fonts into {r.Libraries:N0} libraries with {r.Sets:N0} sets and {r.Favorites:N0} favorites." +
                   (r.MissingFiles + r.Unreadable > 0 ? $" {r.MissingFiles + r.Unreadable:N0} files could not be imported." : ""));
        AfterChange();
    }

    // ---- Google Fonts catalogue --------------------------------------------

    private async void LoadGoogleCatalogue()
    {
        int version = ++_loadVersion;
        RefreshPins();
        FaceList.Visibility = Visibility.Collapsed;
        EmptyState.Visibility = Visibility.Collapsed;
        ViewModeBar.Visibility = Visibility.Collapsed;
        HideFamilyPage();
        GoogleList.Visibility = Visibility.Visible;
        GoogleBar.Visibility = Visibility.Visible;
        ApplyListMode(false); // the catalogue is always a table, at the list's own preview size
        ColumnHeader.Visibility = SourceFilterBar.Visibility = Visibility.Collapsed;
        ActionBar.Visibility = Visibility.Visible;
        SetActionBarMode(google: true);
        ListTitle.Text = "Google Fonts";
        if (_db.GoogleCatalogueCount() == 0)
        {
            ListSubtitle.Text = "Fetching the list of families from Google…";
            int? count = await Run<int?>(() => _engine.GoogleFonts.RefreshCatalogueAsync().GetAwaiter().GetResult(), "Fetching the Google Fonts catalog…");
            if (_exiting || version != _loadVersion) return;
            if (count is null) { ListSubtitle.Text = "The catalog could not be fetched. Check your connection and press the refresh button."; return; }
            BuildNavigation();
        }
        if (GoogleCategory.Items.Count == 0)
        {
            GoogleCategory.Items.Add("All categories");
            foreach (string c in _db.GetGoogleCategories()) GoogleCategory.Items.Add(c);
            GoogleCategory.SelectedIndex = 0;
            return; // SelectionChanged loads the first page.
        }
        string? category = GoogleCategory.SelectedIndex > 0 ? GoogleCategory.SelectedItem as string : null;
        var families = _db.GetGoogleCatalogue(SearchBox.Text, category, GoogleInstalledOnly.IsChecked == true);
        ShowGoogleItems(families.Select(f => new GoogleItem(f)).ToList());
        if (families.Count == 0)
        {
            BrowseMatches.Visibility = Visibility.Collapsed;
            EmptyState.Visibility = Visibility.Visible;
            EmptyTitle.Text = "No matching Google Fonts";
            EmptyBody.Text = category is not null || GoogleInstalledOnly.IsChecked == true
                ? "Try All categories or turn off Downloaded only."
                : "Try a shorter family name or clear the search.";
        }
        ShowGoogleDetails();
        UpdateGoogleButtons();
    }

    private void OnGoogleFilterChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && _node?.Kind == NavKind.GoogleCatalogue && GoogleCategory.Items.Count > 0) LoadGoogleCatalogue();
    }

    private void OnGoogleDownload(object sender, RoutedEventArgs e) => DownloadGoogle(false);
    private void OnGoogleDownloadActivate(object sender, RoutedEventArgs e) => DownloadGoogle(true);

    private async void DownloadGoogle(bool activate)
    {
        var families = GoogleList.SelectedItems.Cast<GoogleItem>().Select(g => g.FamilyName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (families.Count == 0 || _busy) return;
        if (families.Count > 25 && Msg.Show(this, $"Download {families.Count:N0} families from Google Fonts?", "Google Fonts", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var progress = ProgressReporter("Downloading");
        var failures = new List<string>();
        var result = await Run(() =>
        {
            var ids = new List<long>();
            int faces = 0;
            long libraryId = _db.GetOrCreateServiceLibrary(LibraryKind.Google, Core.Sources.GoogleFontsSource.LibraryName).Id;
            for (int i = 0; i < families.Count; i++)
            {
                ((IProgress<ImportProgress>)progress).Report(new ImportProgress(i, families.Count, families[i]));
                try
                {
                    faces += _engine.GoogleFonts.InstallFamilyAsync(families[i]).GetAwaiter().GetResult().FacesAdded;
                    ids.AddRange(_db.GetFaceIdsBySource(libraryId, families[i]));
                }
                catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidDataException or IOException or System.Text.Json.JsonException)
                {
                    failures.Add($"{families[i]} — {ex.Message}");
                }
            }
            return (Faces: faces, Ids: ids);
        }, "Downloading from Google Fonts…");
        if (result.Ids is null) return;
        ShowStatus($"Downloaded {families.Count - failures.Count:N0} families ({result.Faces:N0} new fonts) into Google Fonts.");
        if (failures.Count > 0) Msg.Show(this, string.Join("\n", failures.Take(10)), "Some families could not be downloaded", MessageBoxButton.OK, MessageBoxImage.Information);
        BuildNavigation();
        LoadGoogleCatalogue();
        if (activate && result.Ids.Count > 0) ActivateIds(result.Ids, ActivationMode.Temporary);
    }

    private async void OnGoogleRemove(object sender, RoutedEventArgs e)
    {
        var families = GoogleList.SelectedItems.Cast<GoogleItem>().Where(g => g.Family.Installed).Select(g => g.FamilyName)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (families.Count == 0) return;
        if (Msg.Show(this, $"Remove {families.Count:N0} downloaded Google Fonts families? They are deactivated and their files deleted; you can download them again at any time.",
                "Google Fonts", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await Run<object?>(() => { foreach (string f in families) _engine.GoogleFonts.UninstallFamily(f); return null; }, "Removing…");
        ShowStatus($"Removed {families.Count:N0} Google Fonts families.");
        BuildNavigation();
        LoadGoogleCatalogue();
    }

    private async void OnGoogleRefresh(object sender, RoutedEventArgs e)
    {
        int? count = await Run<int?>(() => _engine.GoogleFonts.RefreshCatalogueAsync().GetAwaiter().GetResult(), "Fetching the Google Fonts catalog…");
        if (count is null) return;
        ShowStatus($"Google Fonts catalog updated: {count:N0} families.");
        BuildNavigation();
        LoadGoogleCatalogue();
    }

    // ---- relink -------------------------------------------------------------

    private void OnRelink(object sender, RoutedEventArgs e)
    {
        // Relink what is being looked at: a library or set, or every managed font from anywhere else.
        bool scoped = _node is { LibraryKind: LibraryKind.Local } or { LibraryKind: LibraryKind.Google };
        var faces = scoped ? _db.GetFaces(_node!.Query) : _db.GetFaces(new FaceQuery { ManagedOnly = true });
        RelinkFaces(faces, scoped ? _node!.Title : "all libraries");
    }

    private async void RelinkFaces(IReadOnlyList<FaceRow> faces, string scope)
    {
        faces = faces.Where(f => !f.IsReadOnly).ToList();
        if (faces.Count == 0) { Msg.Show(this, "There are no fonts here to relink.", "Relink fonts"); return; }
        var dialog = new OpenFolderDialog { Title = $"Choose the folder that holds your copies of the fonts in {scope}" };
        if (dialog.ShowDialog(this) != true) return;
        string folder = dialog.FolderName;
        var progress = ProgressReporter("Reading");
        var plan = await Run(() => _engine.Relink.Plan(faces, folder, progress), "Looking for the fonts…");
        if (plan is null) return;
        int files = faces.Select(f => f.FileId).Distinct().Count();
        string summary = $"Looked through {plan.FilesScanned:N0} font files in {folder} and its subfolders, for the {files:N0} font files in {scope}.\n\n" +
                         $"• {plan.Exact.Count:N0} found — identical fonts\n" +
                         (plan.SameNameAndVersion.Count > 0 ? $"• {plan.SameNameAndVersion.Count:N0} found with the same name and version, but not byte-for-byte the same file\n" : "") +
                         (plan.AlreadyThere > 0 ? $"• {plan.AlreadyThere:N0} already point there\n" : "") +
                         $"• {plan.NotFound.Count:N0} not found; these stay as they are";
        if (plan.Exact.Count + plan.SameNameAndVersion.Count == 0) { Msg.Show(this, summary, "Relink fonts"); return; }
        summary += "\n\nRelinked fonts keep their libraries, sets, favorites, tags and notes. Copies in the WBFonts vault are deleted once the font points at your folder; " +
                   "files that were only referenced, such as those in a Suitcase or Monotype vault, are not touched.";
        var choices = new List<string>();
        if (plan.Exact.Count > 0) choices.Add($"Relink {plan.Exact.Count:N0} identical");
        if (plan.SameNameAndVersion.Count > 0) choices.Add($"Relink all {plan.Exact.Count + plan.SameNameAndVersion.Count:N0}");
        int choice = Dialogs.Choose(this, "Relink fonts", summary, choices.ToArray());
        if (choice < 0) return;
        bool loose = choices[choice].StartsWith("Relink all", StringComparison.Ordinal);
        var result = await Run(() => _engine.Relink.Apply(plan, loose), "Relinking…");
        if (result is null) return;
        ShowStatus($"Relinked {result.Relinked:N0} font files to {folder}." + (result.VaultCopiesDeleted > 0 ? $" {result.VaultCopiesDeleted:N0} vault copies removed." : "") +
                   (plan.NotFound.Count > 0 ? $" {plan.NotFound.Count:N0} were not found there." : ""));
        AfterChange();
        if (result.Skipped.Count > 0)
            Msg.Show(this, string.Join("\n", result.Skipped.Take(10).Select(k => $"• {k.Name} — {k.Reason}")) +
                           (result.Skipped.Count > 10 ? $"\n…and {result.Skipped.Count - 10} more" : ""), "Some fonts were not relinked");
    }

    // ---- similar fonts, glyphs ---------------------------------------------

    private void OnShowGlyphs(object sender, RoutedEventArgs e)
    {
        if (FaceList.SelectedItem is not FaceItem item) { ShowStatus("Select a font to see its glyphs."); return; }
        if (item.Row.Missing) { Msg.Show(this, "The font file is missing, so its glyphs cannot be shown.", "Glyphs"); return; }
        new GlyphWindow(item) { Owner = this }.Show();
    }

    // ---- collect for output, archives --------------------------------------

    private async void OnCollect(object sender, RoutedEventArgs e)
    {
        var faces = Selected.Count > 0 ? Selected : FaceList.Items.Cast<FaceItem>().ToList();
        if (faces.Count == 0) { ShowStatus("There are no fonts to collect."); return; }
        string what = Selected.Count > 0 ? $"the {faces.Count:N0} selected fonts" : $"all {faces.Count:N0} fonts in this list";
        if (Dialogs.Ask(this, "Collect for output", $"Name for the collection of {what}", _node?.SetId is not null ? _node.Title : "Fonts") is not { } name) return;
        var dialog = new OpenFolderDialog { Title = "Choose where to put the collected fonts" };
        if (dialog.ShowDialog(this) != true) return;
        int form = Dialogs.Choose(this, "Collect for output", "Collect the font files into a folder, or into a single zip file ready to send?", "Folder", "Zip file");
        if (form < 0) return;
        var ids = faces.Select(f => f.Id).ToList();
        string parent = dialog.FolderName;
        var result = await Run(() => _engine.Library.Collect(ids, parent, name, form == 1), "Collecting fonts…");
        if (result is null) return;
        ShowStatus($"Collected {result.FontsListed:N0} fonts ({result.FilesCopied:N0} files) into {result.Location}." +
                   (result.AdobeLeftOut > 0 ? $" {result.AdobeLeftOut:N0} Adobe fonts are listed in the report but not copied." : "") +
                   (result.Missing > 0 ? $" {result.Missing:N0} were missing." : ""));
        if (form == 1) Shell.RevealInExplorer(result.Location);
        else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(result.Location) { UseShellExecute = true });
    }

    private async void OnArchiveCreate(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "Create vault archive", Filter = "WBFonts archive|*.wbfonts", FileName = $"WBFonts {DateTime.Now:yyyy-MM-dd}.wbfonts", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != true) return;
        if (File.Exists(dialog.FileName)) { Msg.Show(this, "A file with that name already exists. Choose another name; archives are never overwritten.", "Create vault archive"); return; }
        int choice = Dialogs.Choose(this, "Create vault archive",
            "The archive holds your libraries, sets, tags, favorites and notes, and the font files in the WBFonts vault.\n\n" +
            "Fonts that were left in place live outside the vault. Include copies of them, so the archive is complete on its own?",
            "Include them", "Vault fonts only");
        if (choice < 0) return;
        string path = dialog.FileName;
        var progress = ProgressReporter("Archiving");
        var result = await Run(() => ArchiveService.Create(_db, _engine.VaultFolder, path, choice == 0, progress), "Creating the archive…");
        if (result is null) return;
        ShowStatus($"Archived the catalog and {result.FontFiles:N0} files to {result.Path} ({result.Bytes / 1048576.0:N1} MB).");
    }

    private void OnArchiveRestore(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Restore from archive", Filter = "WBFonts archive|*.wbfonts|All files|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        ArchiveManifest manifest;
        try { manifest = ArchiveService.ReadManifest(dialog.FileName); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or System.Text.Json.JsonException)
        {
            Msg.Show(this, "That file cannot be restored:\n\n" + ex.Message, "Restore from archive");
            return;
        }
        var counts = _db.GetCounts();
        int choice = Dialogs.Choose(this, "Restore from archive",
            $"This archive holds {manifest.Faces:N0} fonts, saved {DateTime.Parse(manifest.Created, null, System.Globalization.DateTimeStyles.RoundtripKind).ToLocalTime():f}.\n\n" +
            $"Restoring replaces what WBFonts has now ({counts.Faces:N0} fonts). The current catalog and vault are not deleted; they are moved to a Backup folder inside the WBFonts data folder.\n\n" +
            "All fonts are deactivated first, and WBFonts restarts to finish.", "Restore and restart");
        if (choice != 0) return;
        _engine.Activation.DeactivateAll();
        ArchiveService.SchedulePendingRestore(_engine.DataFolder, dialog.FileName);
        ((App)Application.Current).Restart();
    }

    // ---- turning Windows' own fonts off and on ------------------------------

    private void OnWindowsFontsOff(object sender, RoutedEventArgs e)
    {
        var fonts = Selected.Where(f => f.Row.Storage == StorageKind.System && f.Row.IsActive).ToList();
        if (fonts.Count == 0) { ShowStatus("Select fonts in Windows Fonts to turn off."); return; }
        int choice = Dialogs.Choose(this, "Turn off Windows fonts",
            $"Turn off {fonts.Select(f => f.FilePath).Distinct().Count():N0} font file(s) installed in Windows?\n\n" +
            "They disappear from every application's font menu. The files are not moved or deleted, and you can turn them back on here at any time. " +
            "Fonts that Windows itself relies on are left on. Fonts installed for all users need an administrator's approval.", "Turn off");
        if (choice == 0) SwitchWindowsFonts(fonts.Select(f => f.FilePath).Distinct().ToList(), off: true);
    }

    private void OnWindowsFontsOn(object sender, RoutedEventArgs e)
    {
        var fonts = Selected.Where(f => f.Row.Storage == StorageKind.System && !f.Row.IsActive).ToList();
        if (fonts.Count == 0) { ShowStatus("Select turned-off fonts in Windows Fonts to turn back on."); return; }
        SwitchWindowsFonts(fonts.Select(f => f.FilePath).Distinct().ToList(), off: false);
    }

    private void OnWindowsFontsRestore(object sender, RoutedEventArgs e)
    {
        var all = _engine.SystemSwitch.TurnedOff().Select(t => t.Path).Distinct().ToList();
        if (all.Count == 0) { ShowStatus("No Windows fonts are turned off."); return; }
        SwitchWindowsFonts(all, off: false);
    }

    private async void SwitchWindowsFonts(List<string> paths, bool off)
    {
        var result = await Run(() => off ? _engine.SystemSwitch.TurnOff(paths) : _engine.SystemSwitch.TurnOn(paths), off ? "Turning fonts off…" : "Turning fonts on…");
        if (result is null) return;
        int changed = result.Changed;
        bool cancelled = false;
        if (result.NeedElevation.Count > 0)
        {
            // Fonts installed for all users are listed in a part of the registry only an administrator may change.
            string list = Path.Combine(Path.GetTempPath(), $"wbfonts-switch-{Guid.NewGuid():N}.txt");
            File.WriteAllLines(list, result.NeedElevation);
            try
            {
                using var helper = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!,
                    $"{App.SystemFontsArgument} {(off ? "off" : "on")} \"{list}\"") { UseShellExecute = true, Verb = "runas" });
                if (helper is not null) { await helper.WaitForExitAsync(); if (helper.ExitCode == 0) changed += result.NeedElevation.Count; }
            }
            catch (System.ComponentModel.Win32Exception) { cancelled = true; } // the administrator prompt was declined
            finally { try { File.Delete(list); } catch (IOException) { } }
        }
        await Run(() => (object)_engine.SystemFonts.Refresh(), "Reading Windows fonts…");
        ShowStatus($"{changed:N0} Windows font file(s) turned {(off ? "off" : "back on")}." +
                   (cancelled ? $" {result.NeedElevation.Count:N0} need an administrator's approval, which was not given." : ""));
        AfterChange();
        if (result.Protected.Count > 0)
            Msg.Show(this, "These are fonts Windows relies on, so they were left on:\n\n" +
                           string.Join("\n", result.Protected.Take(12).Select(p => "• " + Path.GetFileName(p))) +
                           (result.Protected.Count > 12 ? $"\n…and {result.Protected.Count - 12} more" : ""), "Windows fonts");
    }
}
