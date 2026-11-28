using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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
/// Tools › Search folder for fonts: reads every font file under a folder (a font archive, say) without cataloguing
/// anything, shows which ones WBFonts already has, lets you search and preview them, and adds the ones you pick.
/// </summary>
public partial class FolderSearchWindow : Window
{
    private const string LastFolderKey = "folderSearch.lastFolder";

    /// <summary>Adds files to a library (and optionally a set) and says whether the import ran.</summary>
    public delegate Task<bool> ImportHandler(long libraryId, IReadOnlyList<string> files, long? setId);


    private readonly Database _db;
    private readonly ImportHandler _import;
    private ObservableCollection<FoundFont> _found = new();
    private ICollectionView _view;
    private readonly ConcurrentQueue<FoundFont> _incoming = new();
    private readonly DispatcherTimer _drain, _filterDelay;
    private CancellationTokenSource? _scan;
    private string[] _terms = Array.Empty<string>();
    private int _total, _read, _unreadable;
    private string _root = "";

    // What the catalogue holds: exact content by fingerprint, then the same PostScript name in another version.
    private Dictionary<string, string> _byFingerprint = new(StringComparer.Ordinal);
    private Dictionary<string, string> _byPostScript = new(StringComparer.OrdinalIgnoreCase);

    public FolderSearchWindow(Database db, long defaultLibraryId, ImportHandler import)
    {
        _db = db;
        _import = import;
        InitializeComponent();
        WindowFrame.Attach(this, Root, null, MaximizeButton, CloseButton, 52);
        _view = CollectionViewSource.GetDefaultView(_found);
        _view.Filter = Matches;
        Results.ItemsSource = _view;
        _drain = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => Drain(), Dispatcher) { IsEnabled = false };
        _filterDelay = new DispatcherTimer(TimeSpan.FromMilliseconds(180), DispatcherPriority.Input, (_, _) => { _filterDelay!.Stop(); ApplyFilter(); }, Dispatcher) { IsEnabled = false };

        var libraries = db.GetLibraries().Where(l => l.Kind == LibraryKind.Local).ToList();
        foreach (var l in libraries) LibraryPicker.Items.Add(new ComboBoxItem { Content = l.Name, Tag = l });
        LibraryPicker.SelectedIndex = Math.Max(0, libraries.FindIndex(l => l.Id == defaultLibraryId));

        string? last = db.GetSetting(LastFolderKey);
        if (!string.IsNullOrEmpty(last) && Directory.Exists(last)) FolderBox.Text = last;
        FolderBox.TextChanged += (_, _) => FolderHint.Visibility = FolderBox.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        FolderHint.Visibility = FolderBox.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;

        CommandBindings.Add(new CommandBinding(ApplicationCommands.SelectAll, (_, _) => Results.SelectAll()));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Find, Key.F, ModifierKeys.Control));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, _) => { FilterBox.Focus(); FilterBox.SelectAll(); }));
        Results.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && AddButton.IsEnabled) { OnAdd(this, e); e.Handled = true; } };
        Closed += (_, _) => _scan?.Cancel();
        Loaded += (_, _) => (FolderBox.Text.Length > 0 ? FilterBox : FolderBox).Focus();
        LoadCatalogue();
        UpdateCounts();
    }

    // ---- choosing and scanning a folder --------------------------------------------

    private void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Search a folder for fonts" };
        if (Directory.Exists(FolderBox.Text)) dialog.InitialDirectory = FolderBox.Text;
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
        _view = CollectionViewSource.GetDefaultView(_found);
        _view.Filter = Matches;
        Results.ItemsSource = _view;
        while (_incoming.TryDequeue(out _)) { }
        _total = _read = _unreadable = 0;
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
                StatusText.Text = (cancel.IsCancellationRequested ? $"Stopped after {_read:N0} of {_total:N0} files. " : $"Read {_total:N0} font files. ")
                                  + (_unreadable > 0 ? $"{_unreadable:N0} could not be read. " : "")
                                  + "Select fonts and press Add selected.";
                _scan = null;
            }
        }
    }

    /// <summary>Reads the font files under a folder, a few at a time, queueing each face for the list.</summary>
    private void Scan(string folder, CancellationToken cancel)
    {
        var files = LibraryService.CollectFontFiles(new[] { folder });
        _total = files.Count;
        Dispatcher.BeginInvoke(() => { Progress.IsIndeterminate = false; Progress.Maximum = Math.Max(1, _total); });
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancel }, file =>
        {
            try
            {
                foreach (var face in FontReader.ReadFile(file)) _incoming.Enqueue(new FoundFont(face, folder));
            }
            catch (Exception ex) when (ex is FontParseException or IOException or UnauthorizedAccessException)
            {
                Interlocked.Increment(ref _unreadable);
            }
            Interlocked.Increment(ref _read);
        });
    }

    /// <summary>Moves faces read in the background into the list, a batch at a time so the window stays responsive.</summary>
    private void Drain()
    {
        int n = 0;
        while (n < 2000 && _incoming.TryDequeue(out var font))
        {
            MarkKnown(font);
            _found.Add(font);
            n++;
        }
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
        _view = CollectionViewSource.GetDefaultView(_found);
        _view.Filter = Matches;
        Results.ItemsSource = _view;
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
        if (o is not FoundFont f) return false;
        if (HideKnownBox.IsChecked == true && f.Known == KnownState.InCatalogue) return false;
        foreach (string term in _terms) if (!f.SearchText.Contains(term, StringComparison.Ordinal)) return false;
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
        CountText.Text = total == 0 ? "" : $"{total:N0} fonts found · {fresh:N0} not in WBFonts" + (shown != total ? $" · {shown:N0} shown" : "");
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

    private List<FoundFont> Selected() => Results.SelectedItems.Cast<FoundFont>().ToList();

    private void UpdateAddButton()
    {
        var selected = Selected();
        AddButton.IsEnabled = selected.Count > 0 && SelectedLibrary is not null && !_adding;
        AddButton.Content = selected.Count switch { 0 => "Add selected", 1 => "Add 1 font", int n => $"Add {n:N0} fonts" };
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
        int added = selected.Count(f => f.Known == KnownState.InCatalogue);
        StatusText.Text = $"Added {added:N0} of {selected.Count:N0} selected fonts to {library.Name}" +
                          (setId is not null ? $", set “{SelectedSetName}”." : ".");
        ApplyFilter();
    }

    // ---- other row actions -----------------------------------------------------------

    private void OnSelectAll(object sender, RoutedEventArgs e) => Results.SelectAll();

    private void OnShowInExplorer(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is FoundFont f) Shell.RevealInExplorer(f.FilePath);
    }

    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { DataContext: FoundFont f }) Shell.RevealInExplorer(f.FilePath);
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
