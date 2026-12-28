using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;

namespace WBFonts.App;

/// <summary>Whether a font found in a folder is already catalogued.</summary>
public enum KnownState { New, OtherVersion, InCatalogue }

/// <summary>One face found in a font file while searching a folder; nothing about it is catalogued or activated.</summary>
public sealed class FoundFont(FontFaceInfo face, string root) : INotifyPropertyChanged
{
    private static Brush Themed(string key) => (Brush)Application.Current.Resources[key];

    public FontFaceInfo Face { get; } = face;
    public string FilePath => Face.FilePath;
    public int FaceIndex => Face.FaceIndex;
    public string Name { get; } = face.Family.Length > 0 ? $"{face.Family} {face.Style}".Trim() : face.FullName.Length > 0 ? face.FullName : face.PostScriptName;
    public string PreviewText => Name.Length > 0 ? Name : Path.GetFileNameWithoutExtension(FilePath);
    public string RelativePath { get; } = Path.GetRelativePath(root, face.FilePath);
    public string Format => Face.Format switch
    {
        FontFormat.TrueType => Face.IsCollection ? "TrueType collection" : "TrueType",
        FontFormat.OpenTypeTT => Face.IsVariable ? "OpenType variable" : "OpenType TT",
        FontFormat.OpenTypePS => Face.IsVariable ? "OpenType variable" : "OpenType PS",
        FontFormat.PostScriptType1 => "PostScript Type 1",
        _ => "",
    };
    public int Weight => Face.Weight;
    public bool IsItalic => Face.IsItalic;
    public string GdiSource => ActivationService.ActivationString(Face.FilePath, Face.CompanionPath);
    public string GdiFamily => string.Join('|', new[] { Face.GdiFamily, Face.Family, Face.FullName, Face.PostScriptName }.Where(n => n.Length > 0));

    /// <summary>Lower-cased text the search box matches against.</summary>
    public string SearchText { get; } = string.Join(' ', face.Family, face.Style, face.FullName, face.PostScriptName, face.Foundry, face.Designer, face.FilePath)
        .ToLowerInvariant();

    public KnownState Known { get; private set; }
    public string KnownText { get; private set; } = "";
    public Brush KnownBrush => Known switch
    {
        KnownState.InCatalogue => Themed("FaintBrush"),
        KnownState.OtherVersion => Themed("CautionBrush"),
        _ => Themed("GoodBrush"),
    };

    public void SetKnown(KnownState state, string text)
    {
        if (state == Known && text == KnownText) return;
        Known = state;
        KnownText = text;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Known)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(KnownText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(KnownBrush)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// The faces of one family found in one folder. The same family in two folders (an OTF and a TTF copy, say) is two
/// of these, so each copy can be seen and added on its own.
/// </summary>
public sealed class FoundFamily : INotifyPropertyChanged
{
    private static Brush Themed(string key) => (Brush)Application.Current.Resources[key];

    public FoundFamily(string family, string folder, string root)
    {
        Family = family;
        Folder = folder;
        string relative = Path.GetRelativePath(root, folder);
        RelativeFolder = relative == "." ? Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name ? name : folder : relative;
    }

    /// <summary>The key a face is grouped under: its family, case-insensitively, and the folder its file is in.</summary>
    public static (string Family, string Folder) KeyOf(FoundFont f) =>
        (FamilyOf(f).ToLowerInvariant(), (Path.GetDirectoryName(f.FilePath) ?? "").ToLowerInvariant());

    public static string FamilyOf(FoundFont f) => f.Face.Family.Length > 0 ? f.Face.Family : f.Name;

    public string Family { get; }
    public string Folder { get; }
    public string RelativeFolder { get; }
    public List<FoundFont> Faces { get; private set; } = new();
    public string SearchText { get; private set; } = "";

    /// <summary>The face that stands for the family in the preview: the one nearest Regular.</summary>
    public FoundFont Representative { get; private set; } = null!;
    public string FilePath => Representative.FilePath;
    public int FaceIndex => Representative.FaceIndex;
    public string GdiSource => Representative.GdiSource;
    public string GdiFamily => Representative.GdiFamily;
    public int Weight => Representative.Weight;
    public bool IsItalic => Representative.IsItalic;
    public string PreviewText => Family;

    public string Detail => (Faces.Count == 1 ? "1 style" : $"{Faces.Count:N0} styles") + " · " + RelativeFolder;
    public string Format { get; private set; } = "";
    public int NewCount { get; private set; }
    public bool AllKnown => NewCount == 0 && Faces.All(f => f.Known == KnownState.InCatalogue);
    public string KnownText { get; private set; } = "";
    public Brush KnownBrush => AllKnown ? Themed("FaintBrush") : NewCount == Faces.Count ? Themed("GoodBrush") : Themed("CautionBrush");

    private bool _expanded;
    public bool IsExpanded
    {
        get => _expanded;
        set { if (_expanded == value) return; _expanded = value; Changed(nameof(IsExpanded)); }
    }

    public void Add(FoundFont f) => Faces.Add(f);

    /// <summary>Recomputes everything shown for the family after faces were added or their catalogue state changed.</summary>
    public void Refresh()
    {
        Faces = Faces.OrderBy(f => f.Face.Width).ThenBy(f => f.Face.Weight).ThenBy(f => f.Face.IsItalic)
            .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(f => f.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
        Representative = Faces.OrderBy(f => Math.Abs(f.Face.Width - 5)).ThenBy(f => f.IsItalic).ThenBy(f => Math.Abs(f.Weight - 400)).First();
        SearchText = string.Join(' ', Faces.Select(f => f.SearchText).Distinct());
        Format = string.Join(", ", Faces.Select(f => f.Format).Where(s => s.Length > 0).Distinct());
        NewCount = Faces.Count(f => f.Known == KnownState.New);
        int inCatalogue = Faces.Count(f => f.Known == KnownState.InCatalogue);
        KnownText = inCatalogue == Faces.Count ? Faces[0].KnownText
            : NewCount == Faces.Count ? "Not in WBFonts"
            : NewCount > 0 ? $"{NewCount:N0} of {Faces.Count:N0} not in WBFonts"
            : inCatalogue == 0 ? "Another version in WBFonts"
            : $"{inCatalogue:N0} of {Faces.Count:N0} in WBFonts";
        foreach (string p in new[] { nameof(Faces), nameof(Representative), nameof(FilePath), nameof(FaceIndex), nameof(GdiSource), nameof(GdiFamily),
                     nameof(Weight), nameof(IsItalic), nameof(Detail), nameof(Format), nameof(KnownText), nameof(KnownBrush) })
            Changed(p);
    }

    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// Tools › Search folder for fonts: reads every font file under a folder (a font archive, say) without cataloguing
/// anything, shows which ones WBFonts already has, lets you search and preview them, and adds the ones you pick.
/// </summary>
public partial class FolderSearchWindow : Window
{
    private const string LastFolderKey = "folderSearch.lastFolder";
    private const string GroupKey = "folderSearch.groupByFamily";

    /// <summary>Adds files to a library (and optionally a set) and says whether the import ran.</summary>
    public delegate Task<bool> ImportHandler(long libraryId, IReadOnlyList<string> files, long? setId);


    private readonly Database _db;
    private readonly ImportHandler _import;
    private ObservableCollection<FoundFont> _found = new();
    private ObservableCollection<FoundFamily> _families = new();
    private Dictionary<(string Family, string Folder), FoundFamily> _familyByKey = new();
    private ICollectionView _view;
    private readonly ConcurrentQueue<FoundFont> _incoming = new();
    private readonly DispatcherTimer _drain, _filterDelay;
    private CancellationTokenSource? _scan;
    private string[] _terms = Array.Empty<string>();
    private int _total, _read, _unreadable, _reused;
    private string _root = "";
    private readonly string _skip;

    // What the catalogue holds: exact content by fingerprint, then the same PostScript name in another version.
    private Dictionary<string, string> _byFingerprint = new(StringComparer.Ordinal);
    private Dictionary<string, string> _byPostScript = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="fontFolder">Where the search starts.</param>
    /// <param name="skip">Never searched: the font folder's Deleted folder, whose fonts were taken out of the library.</param>
    /// <param name="scanFontFolderNow">Search the font folder straight away, rather than wait for the user to start it.</param>
    public FolderSearchWindow(Database db, long defaultLibraryId, ImportHandler import, string fontFolder, string skip, bool scanFontFolderNow = false)
    {
        _db = db;
        _import = import;
        _skip = skip;
        InitializeComponent();
        WindowFrame.Attach(this, Root, null, MaximizeButton, CloseButton, 52);
        WindowPlacement.Track(this, "FolderSearch");
        GroupBox.IsChecked = db.GetSetting(GroupKey) == "1";
        _view = MakeView();
        _drain = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => Drain(), Dispatcher) { IsEnabled = false };
        _filterDelay = new DispatcherTimer(TimeSpan.FromMilliseconds(180), DispatcherPriority.Input, (_, _) => { _filterDelay!.Stop(); ApplyFilter(); }, Dispatcher) { IsEnabled = false };

        var libraries = db.GetLibraries().Where(l => l.Kind == LibraryKind.Local).ToList();
        foreach (var l in libraries) LibraryPicker.Items.Add(new ComboBoxItem { Content = l.Name, Tag = l });
        LibraryPicker.SelectedIndex = Math.Max(0, libraries.FindIndex(l => l.Id == defaultLibraryId));

        // The search starts in the font folder; Browse starts where the last search was.
        FolderBox.Text = fontFolder;
        FolderBox.TextChanged += (_, _) => FolderHint.Visibility = FolderBox.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        FolderHint.Visibility = FolderBox.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;

        CommandBindings.Add(new CommandBinding(ApplicationCommands.SelectAll, (_, _) => Results.SelectAll()));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Find, Key.F, ModifierKeys.Control));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, _) => { FilterBox.Focus(); FilterBox.SelectAll(); }));
        Results.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && AddButton.IsEnabled) { OnAdd(this, e); e.Handled = true; }
            else if (e.Key is Key.Right or Key.Left && (e.OriginalSource as FrameworkElement)?.DataContext is FoundFamily family)
            {
                family.IsExpanded = e.Key == Key.Right;
                e.Handled = true;
            }
        };
        Closed += (_, _) => _scan?.Cancel();
        Loaded += (_, _) => (FolderBox.Text.Length > 0 ? FilterBox : FolderBox).Focus();
        // A folder searched before is quick to search again (its cache holds what was read), so it starts straight away.
        if (scanFontFolderNow || FolderScanCache.ExistsFor(fontFolder, CacheFolder)) Loaded += (_, _) => StartScan();
        LoadCatalogue();
        UpdateCounts();
    }

    // ---- choosing and scanning a folder --------------------------------------------

    /// <summary>Where a folder's cache goes when the folder itself can't be written to.</summary>
    private static string CacheFolder => WBFonts.Core.Engine.DefaultDataFolder;

    private void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Search a folder for fonts" };
        if (_db.GetSetting(LastFolderKey) is { Length: > 0 } last && Directory.Exists(last)) dialog.InitialDirectory = last;
        else if (Directory.Exists(FolderBox.Text)) dialog.InitialDirectory = FolderBox.Text;
        if (dialog.ShowDialog(this) != true) return;
        FolderBox.Text = dialog.FolderName;
        StartScan();
    }

    private void OnFolderKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        StartScan();
    }

    private void OnScan(object sender, RoutedEventArgs e)
    {
        if (_scan is { IsCancellationRequested: false } running && ScanButton.Content as string == "Stop") { running.Cancel(); return; }
        StartScan();
    }

    private async void StartScan()
    {
        string folder = FolderBox.Text.Trim().Trim('"');
        if (folder.Length == 0) { OnChooseFolder(this, new RoutedEventArgs()); return; }
        if (!Directory.Exists(folder))
        {
            StatusText.Text = "That folder doesn't exist.";
            return;
        }
        folder = Path.GetFullPath(folder);
        _db.SetSetting(LastFolderKey, folder);

        _scan?.Cancel();
        var cancel = _scan = new CancellationTokenSource();
        _root = folder;
        _found = new ObservableCollection<FoundFont>();
        _families = new ObservableCollection<FoundFamily>();
        _familyByKey = new Dictionary<(string Family, string Folder), FoundFamily>();
        _view = MakeView();
        while (_incoming.TryDequeue(out _)) { }
        _total = _read = _unreadable = _reused = 0;
        LoadCatalogue();

        ScanButton.Content = "Stop";
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        StatusText.Text = $"Looking for font files in {folder}…";
        _drain.Start();
        try
        {
            await Task.Run(() => Scan(folder, cancel.Token), cancel.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_scan == cancel)
            {
                _drain.Stop();
                Drain();
                SortResults();
                ScanButton.Content = "Scan";
                Progress.Visibility = Visibility.Collapsed;
                string fresh = _reused > 0 ? $" ({_read - _reused:N0} new or changed since the last search)" : "";
                StatusText.Text = (cancel.IsCancellationRequested ? $"Stopped after {_read:N0} of {_total:N0} files. " : $"Read {_total:N0} font files{fresh}. ")
                                  + (_unreadable > 0 ? $"{_unreadable:N0} could not be read. " : "")
                                  + "Select fonts and press Add selected.";
                _scan = null;
            }
        }
    }

    /// <summary>
    /// Reads the font files under a folder, a few at a time, queueing each face for the list. A file unchanged since the
    /// folder was last searched comes from the folder's cache instead of being read again.
    /// </summary>
    private void Scan(string folder, CancellationToken cancel)
    {
        var cache = FolderScanCache.Load(folder, CacheFolder);
        bool complete = false;
        try
        {
            var files = cache.CollectFontFiles(_skip);
            _total = files.Count;
            Dispatcher.BeginInvoke(() => { Progress.IsIndeterminate = false; Progress.Maximum = Math.Max(1, _total); });
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel }, file =>
            {
                if (cache.TryGet(file, out var faces)) Interlocked.Increment(ref _reused);
                else
                {
                    try { faces = FontReader.ReadFile(file.FullName); }
                    catch (Exception ex) when (ex is FontParseException or IOException or UnauthorizedAccessException) { faces = null; }
                    cache.Put(file, faces);
                }
                if (faces is null) Interlocked.Increment(ref _unreadable);
                else foreach (var face in faces) _incoming.Enqueue(new FoundFont(face, folder));
                Interlocked.Increment(ref _read);
            });
            complete = !cancel.IsCancellationRequested;
        }
        finally
        {
            cache.Save(complete);
        }
    }

    /// <summary>Moves faces read in the background into the list, a batch at a time so the window stays responsive.</summary>
    private void Drain()
    {
        int n = 0;
        var touched = new HashSet<FoundFamily>();
        while (n < 2000 && _incoming.TryDequeue(out var font))
        {
            MarkKnown(font);
            _found.Add(font);
            var key = FoundFamily.KeyOf(font);
            if (!_familyByKey.TryGetValue(key, out var family))
            {
                family = _familyByKey[key] = new FoundFamily(FoundFamily.FamilyOf(font), Path.GetDirectoryName(font.FilePath) ?? _root, _root);
                family.Add(font);
                family.Refresh();
                _families.Add(family);
            }
            else
            {
                family.Add(font);
                touched.Add(family);
            }
            n++;
        }
        foreach (var family in touched) family.Refresh();
        if (_scan is not null && _total > 0)
        {
            Progress.Value = _read;
            StatusText.Text = $"Reading {_read:N0} of {_total:N0} font files…";
        }
        if (n > 0) UpdateCounts();
    }

    private void SortResults()
    {
        var sorted = _found.OrderBy(f => f.Face.Family, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(f => f.Face.Weight).ThenBy(f => f.Face.IsItalic).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(f => f.FilePath, StringComparer.OrdinalIgnoreCase).ToList();
        _found = new ObservableCollection<FoundFont>(sorted);
        _families = new ObservableCollection<FoundFamily>(_families
            .OrderBy(f => f.Family, StringComparer.CurrentCultureIgnoreCase).ThenBy(f => f.Folder, StringComparer.CurrentCultureIgnoreCase));
        _view = MakeView();
        UpdateCounts();
    }

    private bool Grouped => GroupBox.IsChecked == true;

    /// <summary>Shows the faces, or the families when grouping, through a filtered view.</summary>
    private ICollectionView MakeView()
    {
        var view = CollectionViewSource.GetDefaultView(Grouped ? _families : _found);
        view.Filter = Matches;
        Results.ItemsSource = view;
        NameHeader.Text = Grouped ? "Family · folder" : "Font · file";
        return view;
    }

    private void OnGroupChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _db.SetSetting(GroupKey, Grouped ? "1" : "0");
        _view = MakeView();
        UpdateCounts();
    }

    // ---- what WBFonts already has --------------------------------------------------

    private void LoadCatalogue()
    {
        var names = _db.GetLibraries().ToDictionary(l => l.Id, l => l.Name);
        _byFingerprint = new Dictionary<string, string>(StringComparer.Ordinal);
        _byPostScript = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in _db.GetFaces(new FaceQuery()))
        {
            string library = names.GetValueOrDefault(f.LibraryId, "WBFonts");
            if (f.Fingerprint.Length > 0) _byFingerprint.TryAdd(f.Fingerprint, library);
            if (f.PostScriptName.Length > 0) _byPostScript.TryAdd(f.PostScriptName, library);
        }
    }

    private void MarkKnown(FoundFont font)
    {
        if (font.Face.Fingerprint.Length > 0 && _byFingerprint.TryGetValue(font.Face.Fingerprint, out string? library))
            font.SetKnown(KnownState.InCatalogue, "In " + library);
        else if (font.Face.PostScriptName.Length > 0 && _byPostScript.TryGetValue(font.Face.PostScriptName, out library))
            font.SetKnown(KnownState.OtherVersion, "Another version in " + library);
        else
            font.SetKnown(KnownState.New, "Not in WBFonts");
    }

    // ---- searching the results -----------------------------------------------------

    private bool Matches(object o)
    {
        bool hideKnown = HideKnownBox.IsChecked == true;
        string text;
        if (o is FoundFont f)
        {
            if (hideKnown && f.Known == KnownState.InCatalogue) return false;
            text = f.SearchText;
        }
        else if (o is FoundFamily family)
        {
            if (hideKnown && family.AllKnown) return false;
            text = family.SearchText;
        }
        else return false;
        foreach (string term in _terms) if (!text.Contains(term, StringComparison.Ordinal)) return false;
        return true;
    }

    private void OnFilterTextChanged(object sender, TextChangedEventArgs e)
    {
        bool any = FilterBox.Text.Length > 0;
        FilterHint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        FilterClear.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        _filterDelay.Stop();
        _filterDelay.Start();
    }

    private void OnFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && FilterBox.Text.Length > 0) { FilterBox.Clear(); e.Handled = true; }
        else if (e.Key == Key.Down && Results.Items.Count > 0)
        {
            Results.SelectedIndex = Math.Max(0, Results.SelectedIndex);
            (Results.ItemContainerGenerator.ContainerFromIndex(Results.SelectedIndex) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
    }

    private void OnFilterClear(object sender, RoutedEventArgs e) { FilterBox.Clear(); FilterBox.Focus(); }

    private void OnFilterChanged(object sender, RoutedEventArgs e) { if (IsLoaded) ApplyFilter(); }

    private void ApplyFilter()
    {
        _terms = FilterBox.Text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _view.Filter = Matches; // also refreshes
        UpdateCounts();
    }

    private void UpdateCounts()
    {
        int shown = _view.Cast<object>().Count();
        int total = _found.Count, fresh = _found.Count(f => f.Known != KnownState.InCatalogue);
        string families = Grouped && total > 0 ? $" in {_families.Count:N0} families" : "";
        int all = Grouped ? _families.Count : total;
        CountText.Text = total == 0 ? "" : $"{total:N0} fonts found{families} · {fresh:N0} not in WBFonts" + (shown != all ? $" · {shown:N0} shown" : "");
        EmptyText.Visibility = shown > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (total > 0 && shown == 0)
            EmptyText.Text = _terms.Length > 0 ? "No fonts found match that search." : "Every font in this folder is already in WBFonts.";
        UpdateAddButton();
    }

    // ---- adding ------------------------------------------------------------------------

    private void OnLibraryChanged(object sender, SelectionChangedEventArgs e)
    {
        SetPicker.Items.Clear();
        SetPicker.Items.Add(new ComboBoxItem { Content = "No set" });
        if (SelectedLibrary is { } library)
        {
            var all = _db.GetSets(library.Id);
            void Walk(long? parent, string prefix)
            {
                foreach (var s in all.Where(s => s.ParentId == parent).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    SetPicker.Items.Add(new ComboBoxItem { Content = prefix + s.Name, Tag = s.Id });
                    Walk(s.Id, prefix + s.Name + " › ");
                }
            }
            Walk(null, "");
        }
        SetPicker.SelectedIndex = 0;
    }

    private WBFonts.Core.Data.Library? SelectedLibrary => (LibraryPicker.SelectedItem as ComboBoxItem)?.Tag as WBFonts.Core.Data.Library;
    private long? SelectedSetId => (SetPicker.SelectedItem as ComboBoxItem)?.Tag as long?;
    private string SelectedSetName => (SetPicker.SelectedItem as ComboBoxItem)?.Content as string ?? "";

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateAddButton();

    /// <summary>The selected faces; a selected family stands for all of its faces.</summary>
    private List<FoundFont> Selected() => Results.SelectedItems.Cast<object>()
        .SelectMany(o => o switch { FoundFamily family => family.Faces, FoundFont f => new[] { f }, _ => Enumerable.Empty<FoundFont>() })
        .ToList();

    private void UpdateAddButton()
    {
        var selected = Selected();
        AddButton.IsEnabled = selected.Count > 0 && SelectedLibrary is not null && !_adding;
        int families = Grouped ? Results.SelectedItems.Count : 0;
        AddButton.Content = selected.Count == 0 ? "Add selected"
            : families > 0 ? (families == 1 ? "Add 1 family" : $"Add {families:N0} families")
            : selected.Count == 1 ? "Add 1 font" : $"Add {selected.Count:N0} fonts";
    }

    private bool _adding;

    private async void OnAdd(object sender, RoutedEventArgs e)
    {
        if (SelectedLibrary is not { } library || _adding) return;
        var selected = Selected();
        if (selected.Count == 0) return;
        var files = selected.Select(f => f.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        long? setId = SelectedSetId;
        _adding = true;
        UpdateAddButton();
        StatusText.Text = $"Adding {files.Count:N0} files to {library.Name}…";
        try
        {
            if (!await _import(library.Id, files, setId))
            {
                StatusText.Text = "WBFonts is busy with another task; try again in a moment.";
                return;
            }
        }
        finally { _adding = false; }

        LoadCatalogue();
        foreach (var f in _found) MarkKnown(f);
        foreach (var family in _families) family.Refresh();
        int added = selected.Count(f => f.Known == KnownState.InCatalogue);
        StatusText.Text = $"Added {added:N0} of {selected.Count:N0} selected fonts to {library.Name}" +
                          (setId is not null ? $", set “{SelectedSetName}”." : ".");
        ApplyFilter();
    }

    // ---- other row actions -----------------------------------------------------------

    private void OnSelectAll(object sender, RoutedEventArgs e) => Results.SelectAll();

    private void OnShowInExplorer(object sender, RoutedEventArgs e)
    {
        switch (Results.SelectedItem)
        {
            case FoundFont f: Shell.RevealInExplorer(f.FilePath); break;
            case FoundFamily family: Shell.RevealInExplorer(family.FilePath); break;
        }
    }

    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ToggleButton>(e.OriginalSource as DependencyObject) is not null) return;
        switch (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext)
        {
            case FoundFont f: Shell.RevealInExplorer(f.FilePath); break;
            case FoundFamily family: Shell.RevealInExplorer(family.FilePath); break;
        }
    }

    private void OnCopyPath(object sender, RoutedEventArgs e)
    {
        var paths = Selected().Select(f => f.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, paths)); StatusText.Text = paths.Count == 1 ? "Copied the file path." : $"Copied {paths.Count:N0} file paths."; }
        catch (System.Runtime.InteropServices.ExternalException) { StatusText.Text = "The clipboard is busy; try again."; }
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        for (; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is T t) return t;
        return null;
    }
}
