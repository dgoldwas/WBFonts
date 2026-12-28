using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WBFonts.Core.Data;

namespace WBFonts.App;

// Find similar fonts: each search becomes an entry under "Similar fonts" in the sidebar, so the results can be come back
// to, and is cleared 30 minutes after it was made.
public partial class MainWindow
{
    private sealed record SimilarSearch(string Key, FaceRow Font, DateTime Made);

    private readonly List<SimilarSearch> _similarSearches = new();
    private int _similarCounter;
    private string? _loadedNodeKey; // the sidebar row whose list is showing, so a new one can start at the top
    private static readonly TimeSpan SimilarLifetime = TimeSpan.FromMinutes(30);
    private const int MaxSimilarSearches = 10;
    private const string SimilarHeaderKey = "h:similar";

    /// <summary>The "Similar fonts" heading with a row per search, newest first; null when there are none.</summary>
    private NavNode? SimilarSearchesNode()
    {
        if (_similarSearches.Count == 0) return null;
        var header = new NavNode { Key = SimilarHeaderKey, Title = "Similar fonts", Kind = NavKind.Header };
        foreach (var s in _similarSearches)
            header.Children.Add(new NavNode { Key = s.Key, Title = "Like " + s.Font.DisplayName, Glyph = "", SimilarTo = s.Font });
        return header;
    }

    private async void OnFindSimilar(object sender, RoutedEventArgs e)
    {
        if (FaceList.SelectedItem is not FaceItem item || _busy) { if (!_busy) ShowNews("Select one font to find others like it."); return; }
        int pending = _similarity.Pending;
        if (pending > 0)
        {
            // The first search draws a few letters of every font once; later searches reuse that.
            _busy = true;
            Progress.Visibility = Visibility.Visible;
            ShowProgress($"Studying the shapes of {pending:N0} fonts (new fonts are studied in the background)…");
            try { await _similarity.EnsureAsync(ProgressReporter("Studying")); }
            catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or Microsoft.Data.Sqlite.SqliteException or OperationCanceledException)
            {
                Msg.Show(this, "The fonts could not be compared:\n\n" + ex.Message, "Find similar fonts");
                return;
            }
            finally { _busy = false; Progress.Visibility = Visibility.Collapsed; EndProgress(); }
        }

        // A font searched again moves to the top with a fresh 30 minutes; the oldest searches go past ten.
        _similarSearches.RemoveAll(s => s.Font.Id == item.Row.Id);
        var search = new SimilarSearch("similar:" + ++_similarCounter, item.Row, DateTime.Now);
        _similarSearches.Insert(0, search);
        if (_similarSearches.Count > MaxSimilarSearches) _similarSearches.RemoveRange(MaxSimilarSearches, _similarSearches.Count - MaxSimilarSearches);

        HideFamilyPage();
        _searchTimer.Stop();
        SearchBox.Clear(); // the new list starts unfiltered
        _searchTimer.Stop();
        FaceList.SelectedItems.Clear();
        SelectNav(search.Key);
        ShowNews($"Fonts that look most like {item.Name}. They stay under Similar fonts in the sidebar for 30 minutes.");
    }

    /// <summary>Rebuilds the sidebar and selects the row with <paramref name="key"/>, which loads its list.</summary>
    private void SelectNav(string key)
    {
        BuildNavigation();
        if (Nav.ItemsSource is IEnumerable<NavNode> roots && Find(roots, key) is { } node)
        {
            if (_node is not null) _node.IsSelected = false;
            node.IsSelected = true; // OnNavChanged loads it
            if (!ReferenceEquals(_node, node)) { _node = node; ApplySearchField(); ReloadCurrent(); }
        }
    }

    /// <summary>Clears searches older than 30 minutes. The one being looked at stays until you leave it.</summary>
    private void PruneSimilarSearches()
    {
        var cutoff = DateTime.Now - SimilarLifetime;
        int removed = _similarSearches.RemoveAll(s => s.Made < cutoff && s.Key != _node?.Key);
        if (removed > 0) Dispatcher.BeginInvoke(BuildNavigation); // not while the sidebar is changing its selection
    }

    private void RemoveSimilarSearch(NavNode node)
    {
        _similarSearches.RemoveAll(s => s.Key == node.Key);
        if (ReferenceEquals(node, _node)) SelectNav("all");
        else BuildNavigation();
    }

    /// <summary>Back to the top of the list, for a list that replaces another.</summary>
    private void ScrollFaceListToTop()
    {
        if (FindDescendant<ScrollViewer>(FaceList) is { } viewer) { viewer.ScrollToTop(); viewer.ScrollToLeftEnd(); }
    }

    private static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            if (FindDescendant<T>(child) is { } found) return found;
        }
        return null;
    }
}
