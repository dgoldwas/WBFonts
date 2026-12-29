using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using WBFonts.Core;
using WBFonts.Core.Data;

namespace WBFonts.App;

// Managing libraries, sets (which nest to any depth) and smart sets from the sidebar, and the File
// menu's library database commands: new, open, open recent, save, save as and close.
public partial class MainWindow
{
    private const string SetDragFormat = "WBFonts.SetId";
    private Point _navDragStart;
    private NavNode? _navDragNode;

    // ---- rename and delete --------------------------------------------------

    private void OnRenameNode(object sender, RoutedEventArgs e) { if (_node is { } n) RenameNode(n); }
    private void OnDeleteNode(object sender, RoutedEventArgs e) { if (_node is { } n) DeleteNode(n); }

    private static string? RenameKind(NavNode node) => node switch
    {
        { SetId: not null } => "set",
        { LibraryId: not null, LibraryKind: LibraryKind.Local, SetId: null } => "library",
        { SmartSetId: not null, BuiltIn: false } => "smart set",
        _ => null,
    };

    /// <summary>Starts renaming a library, set or smart set in place, in its sidebar row.</summary>
    private void RenameNode(NavNode node)
    {
        if (RenameKind(node) is null) { ShowNews($"\"{node.Title}\" cannot be renamed."); return; }
        node.EditText = node.Title;
        _renameStarted = Environment.TickCount64;
        node.IsEditing = true;
    }

    private long _renameStarted;

    private void OnRenameBoxShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox box || e.NewValue is not true) return;
        // Focus once the box is laid out, so the whole name is selected and typing replaces it.
        Dispatcher.BeginInvoke(() => { box.Focus(); Keyboard.Focus(box); box.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnRenameKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: NavNode node }) return;
        if (e.Key == Key.Enter) { CommitRename(node); e.Handled = true; }
        else if (e.Key == Key.Escape) { node.IsEditing = false; Nav.Focus(); e.Handled = true; }
    }

    private void OnRenameLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox { DataContext: NavNode node } box || !node.IsEditing) return;
        // A menu that has just closed hands focus back to where it was (the sidebar row). That is not the user leaving
        // the box, so take focus back; after the first moments, leaving the box keeps the new name.
        if (Environment.TickCount64 - _renameStarted < 600)
        {
            Dispatcher.BeginInvoke(() => { if (node.IsEditing) { box.Focus(); Keyboard.Focus(box); box.SelectAll(); } },
                System.Windows.Threading.DispatcherPriority.Input);
            return;
        }
        CommitRename(node);
    }

    private void CommitRename(NavNode node)
    {
        if (!node.IsEditing) return; // Enter and the loss of focus that follows both arrive here
        node.IsEditing = false;
        string name = node.EditText.Trim();
        if (name.Length == 0 || name == node.Title) return;
        string old = node.Title;
        try
        {
            if (node.SetId is long setId) { _db.RenameSet(setId, name); Remember($"renaming \"{old}\"", () => _db.RenameSet(setId, old)); }
            else if (node.SmartSetId is long smartId) { _db.RenameSmartSet(smartId, name); Remember($"renaming \"{old}\"", () => _db.RenameSmartSet(smartId, old)); }
            else { long lib = node.LibraryId!.Value; _db.RenameLibrary(lib, name); Remember($"renaming \"{old}\"", () => _db.RenameLibrary(lib, old)); }
        }
        catch (ArgumentException ex) { ShowNews(ex.Message); return; }
        ShowNews($"Renamed \"{node.Title}\" to \"{name}\".");
        bool current = ReferenceEquals(_node, node) || _node?.Key == node.Key;
        BuildNavigation();
        if (current) ListTitle.Text = name;
        Nav.Focus();
    }

    /// <summary>Rename and Delete in the Library menu name what they act on, and are off when the sidebar selection cannot be renamed.</summary>
    private void OnLibraryMenuOpened(object sender, RoutedEventArgs e)
    {
        string? kind = _node is null ? null : RenameKind(_node);
        RenameMenu.IsEnabled = kind is not null;
        RenameMenu.Header = kind is null ? "Re_name" : $"Re_name {kind}";
        UpdateSharingMenu();
    }

    private void DeleteNode(NavNode node)
    {
        if (node.SimilarTo is not null) { RemoveSimilarSearch(node); return; }
        if (node.SetId is long setId)
        {
            DeleteSet(node, setId);
            return;
        }
        else if (node is { LibraryId: long libraryId, LibraryKind: LibraryKind.Local })
        {
            if (_db.GetLibraries().Count(l => l.Kind == LibraryKind.Local) == 1 && _db.GetFaces(new FaceQuery { LibraryId = libraryId }).Count == 0)
            { ShowNews("This is the only library and it is empty; there is nothing to delete."); return; }
            DeleteLibrary(libraryId, node.Title);
            return;
        }
        else if (node is { SmartSetId: long smartId, BuiltIn: false })
        {
            if (Msg.Show(this, $"Delete the smart set \"{node.Title}\"? No fonts are affected.", "Delete smart set", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            var snapshot = _db.SnapshotSmartSet(smartId);
            _db.DeleteSmartSet(smartId);
            Remember($"deleting the smart set \"{node.Title}\"", () => { _db.Restore(snapshot); });
        }
        else { ShowNews($"\"{node.Title}\" cannot be deleted."); return; }
        if (_node?.Key == node.Key) _node = null;
        BuildNavigation();
        ReloadCurrent();
    }

    /// <summary>
    /// Deletes a set and the sets inside it, asking whether its fonts stay in the library or leave WBFonts as well.
    /// Removing them takes them out of the catalogue and leaves every file where it is; Windows, Adobe
    /// and Google fonts linked into the library are only unlinked.
    /// </summary>
    private async void DeleteSet(NavNode node, long setId)
    {
        var inside = _db.GetSetDescendants(setId);
        string sets = inside.Count == 0 ? "" : $" and the {inside.Count:N0} set{(inside.Count == 1 ? "" : "s")} inside it";
        long libraryId = node.LibraryId!.Value;
        var faces = _db.GetFaces(new FaceQuery { SetId = setId, IncludeChildSets = true });
        string library = _libraryNames.GetValueOrDefault(libraryId, "the library");

        // A font that is also in a set that is not being deleted stays where it is, in the library and in that set;
        // only fonts that belong to no other set can leave.
        var deleted = inside.Append(setId).ToHashSet();
        // A collection file (.ttc) leaves as a whole, so a font is kept too when another face of its file is in such a set.
        var inOtherSets = _db.GetSets().Where(s => !deleted.Contains(s.Id)).SelectMany(s => _db.GetFaces(new FaceQuery { SetId = s.Id })).ToList();
        var keptFiles = inOtherSets.Select(f => f.FileId).ToHashSet();
        var keptIds = inOtherSets.Select(f => f.Id).ToHashSet();
        var kept = faces.Where(f => keptIds.Contains(f.Id) || (f.LibraryId == libraryId && keptFiles.Contains(f.FileId))).Select(f => f.Id).ToHashSet();
        var links = faces.Where(f => f.LibraryId != libraryId && !kept.Contains(f.Id)).Select(f => f.Id).ToList();
        var own = faces.Where(f => f.LibraryId == libraryId && !f.IsReadOnly && !kept.Contains(f.Id)).ToList();

        bool removeFonts = false;
        if (faces.Count == 0)
        {
            if (Msg.Show(this, $"Delete the empty set \"{node.Title}\"{sets}?", "Delete set", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        }
        else
        {
            int vault = own.Count(f => f.Storage == StorageKind.Vault);
            var text = new System.Text.StringBuilder($"Delete the set \"{node.Title}\"{sets}? It holds {faces.Count:N0} font(s).\n\n");
            text.Append($"Keep fonts: they stay in {library}; only the set is removed.\n\n");
            text.Append("Remove fonts: they leave WBFonts as well. ");
            if (kept.Count > 0) text.Append($"{kept.Count:N0} that are also in other sets are kept, in the library and in those sets. ");
            if (own.Count > 0) text.Append("Their files stay where they are. ");
            if (links.Count > 0) text.Append($"{links.Count:N0} Windows, Adobe or Google font(s) are only unlinked from {library}. ");
            int choice = Dialogs.Choose(this, "Delete set", text.ToString().TrimEnd(), "Keep fonts", "Remove fonts");
            if (choice < 0) return;
            removeFonts = choice == 1;
        }

        var setSnapshot = _db.SnapshotSets(new[] { setId });
        var linkUsage = removeFonts && links.Count > 0 ? _db.SnapshotUsage(links) : null;
        var fontSnapshot = removeFonts ? _db.SnapshotFacesFiles(own.Select(f => f.Id).ToList()) : new CatalogueSnapshot();
        _db.DeleteSet(setId);
        Remember($"deleting the set \"{node.Title}\"", async () =>
        {
            _db.Restore(setSnapshot);
            if (linkUsage is not null) _db.Restore(linkUsage);
            if (fontSnapshot.IsEmpty) return true;
            // The set is back first, so the fonts return to it as well as to the library.
            return await Run(() => _engine.Library.Restore(fontSnapshot), "Putting fonts back…") is not null;
        });
        if (removeFonts)
        {
            if (links.Count > 0) _db.UnlinkFaces(links, libraryId);
            var ids = own.Select(f => f.Id).ToList();
            int? removed = ids.Count == 0 ? 0 : await Run<int?>(() => _engine.Library.Remove(ids), "Removing…");
            ShowNews($"Deleted the set \"{node.Title}\" and removed {removed ?? 0:N0} font file(s) from WBFonts" +
                       (links.Count > 0 ? $"; unlinked {links.Count:N0} Windows, Adobe or Google font(s)" : "") +
                       (kept.Count > 0 ? $". Kept {kept.Count:N0} font(s) that are in other sets." : "."));
        }
        else ShowNews($"Deleted the set \"{node.Title}\". Its fonts are still in {library}.");
        if (_node?.Key == node.Key) _node = null;
        AfterChange();
    }

    private void OnNavKeyDown(object sender, KeyEventArgs e)
    {
        if (_node is null || _node.IsHeader || e.OriginalSource is TextBox) return;
        if (e.Key == Key.F2) { RenameNode(_node); e.Handled = true; }
        else if (e.Key == Key.Delete) { DeleteNode(_node); e.Handled = true; }
    }

    private void OnNavAdd(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: NavNode node }) return;
        if (node.Key == "h:libraries") OnNewLibrary(sender, e);
        else if (node.Key == "h:smart") OnSaveSmartSet(sender, e);
        // On a library or a set: a new set inside it.
        else if (node is { LibraryId: long libraryId, LibraryKind: LibraryKind.Local }) NewSet(libraryId, node.SetId);
    }

    // ---- moving sets ----------------------------------------------------------

    /// <summary>"Move to": the top of the set's library, or any other set in it except the set itself and the sets inside it.</summary>
    private MenuItem MoveSetMenu(NavNode node)
    {
        var menu = new MenuItem { Header = "Move to" };
        long setId = node.SetId!.Value, libraryId = node.LibraryId!.Value;
        var sets = _db.GetSets(libraryId);
        var blocked = _db.GetSetDescendants(setId).Append(setId).ToHashSet();
        long? parent = sets.FirstOrDefault(s => s.Id == setId)?.ParentId;
        var top = new MenuItem { Header = $"Top of {_libraryNames.GetValueOrDefault(libraryId, "the library")}", IsEnabled = parent is not null };
        top.Click += (_, _) => MoveSet(setId, null, node.Title);
        menu.Items.Add(top);
        var byId = sets.ToDictionary(s => s.Id);
        string PathOf(FontSet s) => s.ParentId is long p && byId.TryGetValue(p, out var ps) ? PathOf(ps) + " › " + s.Name : s.Name;
        var targets = sets.Where(s => !blocked.Contains(s.Id)).Select(s => (Set: s, Path: PathOf(s))).OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
        if (targets.Count > 0) menu.Items.Add(new Separator());
        foreach (var (target, path) in targets)
        {
            var item = new MenuItem { Header = path, IsEnabled = target.Id != parent };
            item.Click += (_, _) => MoveSet(setId, target.Id, node.Title);
            menu.Items.Add(item);
        }
        return menu;
    }

    private void MoveSet(long setId, long? parentId, string title)
    {
        var place = _db.GetSetPlace(setId);
        try { _db.MoveSet(setId, parentId); }
        catch (ArgumentException ex) { Msg.Show(this, ex.Message, "Move set"); return; }
        if (place is { } was) Remember($"moving \"{title}\"", () => _db.MoveSet(setId, was.ParentId));
        _node = new NavNode { Key = "set:" + setId, Title = title };
        BuildNavigation();
        ShowNews($"Moved \"{title}\".");
    }

    // Dragging a set onto another set of its library puts it inside; onto the library, at the top level.
    private void OnNavMouseDown(object sender, MouseButtonEventArgs e)
    {
        _navDragStart = e.GetPosition(null);
        _navDragNode = (e.OriginalSource as DependencyObject) is { } source && FindAncestor<TextBox>(source) is null
                       && FindAncestorItem(source) is { DataContext: NavNode { SetId: not null } n } ? n : null;
    }

    private void OnNavMouseMove(object sender, MouseEventArgs e)
    {
        if (_navDragNode is null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(null) - _navDragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var node = _navDragNode;
        _navDragNode = null;
        try { DragDrop.DoDragDrop(Nav, new DataObject(SetDragFormat, node.SetId!.Value), DragDropEffects.Move); }
        finally { ClearDropTarget(); }
    }

    private void OnNavDragOver(object sender, DragEventArgs e)
    {
        if (sender is not TreeViewItem { DataContext: NavNode node }) return;
        if (e.Data.GetData(SetDragFormat) is long setId)
            e.Effects = CanDropSet(setId, node) ? DragDropEffects.Move : DragDropEffects.None;
        else if (e.Data.GetData(FaceDragFormat) is long[] ids)
            e.Effects = FaceDropEffect(ids, node, CopyHeld(e));
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
            e.Effects = node is { LibraryId: not null, LibraryKind: LibraryKind.Local } ? DragDropEffects.Copy : DragDropEffects.None;
        else return;
        e.Handled = true;
        ShowDropTarget(e.Effects == DragDropEffects.None ? null : node);
        HoverWhileDragging(node);
    }

    private bool CanDropSet(long setId, NavNode target)
    {
        if (target.LibraryId is not long library || target.LibraryKind != LibraryKind.Local) return false;
        var set = _db.GetSets(library).FirstOrDefault(s => s.Id == setId);
        if (set is null) return false; // another library's set
        if (target.SetId is long into) return into != setId && into != set.ParentId && !_db.GetSetDescendants(setId).Contains(into);
        return set.ParentId is not null; // onto the library: only if it is not already at the top
    }

    /// <summary>Handles a set dropped on the sidebar; false when the drop is something else.</summary>
    private bool DropSet(DragEventArgs e, NavNode target)
    {
        if (e.Data.GetData(SetDragFormat) is not long setId) return false;
        e.Handled = true;
        if (!CanDropSet(setId, target)) return true;
        string title = _db.GetSets().FirstOrDefault(s => s.Id == setId)?.Name ?? "set";
        MoveSet(setId, target.SetId, title);
        return true;
    }

    // ---- the library database ---------------------------------------------------

    private void OnNewCatalogue(object sender, RoutedEventArgs e) => CatalogueCommands.New(this);
    private void OnOpenCatalogue(object sender, RoutedEventArgs e) => CatalogueCommands.Open(this);
    private void OnCloseCatalogue(object sender, RoutedEventArgs e) => CatalogueCommands.Close(this);

    private void OnFileMenuOpened(object sender, RoutedEventArgs e)
    {
        RecentMenu.Items.Clear();
        foreach (string path in CatalogueRegistry.Recent.Where(p => !p.Equals(_engine.CataloguePath, StringComparison.OrdinalIgnoreCase)))
        {
            var item = new MenuItem { Header = CatalogueRegistry.DisplayName(path).Replace("_", "__"), ToolTip = path };
            item.Click += (_, _) => CatalogueCommands.OpenPath(this, path);
            RecentMenu.Items.Add(item);
        }
        RecentMenu.IsEnabled = RecentMenu.Items.Count > 0;
    }

    private void SaveCatalogue()
    {
        // Changes are written as they are made; this folds the write-ahead log into the file so it is complete on its own.
        try { _db.Checkpoint(); ShowNews($"Saved {_engine.CatalogueName}. WBFonts also saves every change as you make it."); }
        catch (Microsoft.Data.Sqlite.SqliteException ex) { ShowNews("Could not save: " + ex.Message); }
    }

    private void OnSaveCatalogue(object sender, RoutedEventArgs e) => SaveCatalogue();

    private async void OnSaveCatalogueAs(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save library database as", Filter = "WBFonts library database (*.wbfonts)|*.wbfonts", DefaultExt = CatalogueRegistry.Extension,
            FileName = _engine.CatalogueName + " copy" + CatalogueRegistry.Extension, InitialDirectory = _engine.DataFolder, OverwritePrompt = true, AddExtension = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        string path = Path.GetFullPath(dialog.FileName);
        int vault = Directory.Exists(_engine.VaultFolder) ? Directory.EnumerateFiles(_engine.VaultFolder, "*", SearchOption.AllDirectories).Count() : 0;
        if (vault > 0 && Dialogs.Choose(this, "Save library database as",
                $"The copy gets its own copy of the {vault:N0} font file(s) in the vault, in \"{Path.GetFileName(Engine.VaultFolderFor(path))}\" beside it, so the two databases never share files.\n\n" +
                "WBFonts then switches to the copy. Fonts left in place are referred to where they are, not copied.", "Save and switch") != 0) return;
        var progress = ProgressReporter("Copying");
        int? copied = await Run<int?>(() => _engine.SaveCopyAs(path, progress), "Saving a copy of the library database…");
        if (copied is null) return;
        // Switching takes this database's fonts out of Windows and puts the copy's in.
        ((App)Application.Current).OpenCatalogue(path, owner: this);
    }

    private void ShowCatalogueName()
    {
        CatalogueText.Text = "— " + _engine.CatalogueName;
        AutomationProperties.SetName(CatalogueText, "Library database: " + _engine.CatalogueName);
        AutomationProperties.SetHelpText(CatalogueText, _engine.CataloguePath);
        Title = "WBFonts — " + _engine.CatalogueName;
    }
}
