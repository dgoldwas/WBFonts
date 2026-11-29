using System.ComponentModel;
using System.Text.Json;
using System.Windows.Threading;

namespace WBFonts.App;

// What the window looked like, kept in the library database so it comes back the same after a restart: which sidebar
// rows are open, which row is selected, and which families are open in the list.
public partial class MainWindow
{
    private const string NavOpenKey = "ui.navExpanded", NavSelectedKey = "ui.navSelected", FamiliesOpenKey = "ui.familiesExpanded";
    private const int FamiliesKept = 2000;
    private DispatcherTimer? _saveNavTimer;
    private string _savedFamilies = "";

    /// <summary>The sidebar rows' open or closed state as last saved, by row key.</summary>
    private Dictionary<string, bool> SavedNavState()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, bool>>(_db.GetSetting(NavOpenKey) ?? "") ?? new(); }
        catch (JsonException) { return new(); }
    }

    /// <summary>Saves the open state whenever a row is opened or closed (shortly after, so a burst saves once).</summary>
    private void WatchNav(IEnumerable<NavNode> nodes)
    {
        foreach (var n in nodes)
        {
            n.PropertyChanged += OnNavNodeChanged;
            WatchNav(n.Children);
        }
    }

    private void OnNavNodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NavNode.IsExpanded) || _rebuildingNav || _exiting) return;
        if (_saveNavTimer is null)
        {
            _saveNavTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _saveNavTimer.Tick += (_, _) => SaveNavState();
        }
        _saveNavTimer.Stop();
        _saveNavTimer.Start();
    }

    private void SaveNavState()
    {
        _saveNavTimer?.Stop();
        if (Nav.ItemsSource is not IEnumerable<NavNode> roots) return;
        var state = new SortedDictionary<string, bool>(StringComparer.Ordinal);
        void Collect(IEnumerable<NavNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (n.SimilarTo is null && n.Children.Count > 0) state[n.Key] = n.IsExpanded; // Find similar rows last 30 minutes; not worth keeping
                Collect(n.Children);
            }
        }
        Collect(roots);
        if (_node is not null) SaveSelectedNav(_node);
        try { _db.SetSetting(NavOpenKey, JsonSerializer.Serialize(state)); }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { }
    }

    private void SaveSelectedNav(NavNode node)
    {
        if (node.SimilarTo is not null || node.IsHeader) return;
        try { _db.SetSetting(NavSelectedKey, node.Key); }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { }
    }

    private void LoadFamiliesOpen()
    {
        _savedFamilies = _db.GetSetting(FamiliesOpenKey) ?? "";
        foreach (string name in _savedFamilies.Split('\n', StringSplitOptions.RemoveEmptyEntries)) _expandedFamilies.Add(name);
    }

    /// <summary>Saves which families are open in the list, when that changed.</summary>
    private void SaveFamiliesOpen()
    {
        string now = string.Join('\n', _expandedFamilies.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(FamiliesKept));
        if (now == _savedFamilies) return;
        _savedFamilies = now;
        try { _db.SetSetting(FamiliesOpenKey, now); }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException) { }
    }
}
