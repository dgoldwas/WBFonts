using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WBFonts.Core.Data;

namespace WBFonts.App;

// Undo (Ctrl+Z): each change to the library is remembered with what puts it back, newest last. Changes to font files
// themselves (corrections, PostScript clean-up) have their own way back, Put back the original font, and are not here.
public partial class MainWindow
{
    private sealed record UndoStep(string What, Func<Task<bool>> Undo);

    private readonly List<UndoStep> _undo = new();
    private const int UndoLimit = 50;
    public static readonly RoutedCommand UndoCommand = new();

    /// <summary>Remembers a change; <paramref name="undo"/> puts it back and returns false if it couldn't.</summary>
    private void Remember(string what, Func<Task<bool>> undo)
    {
        _undo.Add(new UndoStep(what, undo));
        if (_undo.Count > UndoLimit) _undo.RemoveAt(0);
    }

    private void Remember(string what, Action undo) => Remember(what, () => { undo(); return Task.FromResult(true); });

    /// <summary>Remembers what is set on these fonts (library, sets, links, tags, favourite, note, class), before changing it.</summary>
    private void RememberUsage(string what, IReadOnlyCollection<long> faceIds)
    {
        if (faceIds.Count == 0) return;
        var before = _db.SnapshotUsage(faceIds);
        Remember(what, () => _db.Restore(before));
    }

    /// <summary>Remembers fonts that are about to leave the catalogue, so undo puts them back as they were, switched on as they were.</summary>
    private void RememberRemoval(string what, CatalogueSnapshot snapshot, UsageSnapshot? alsoUsage = null) => Remember(what, async () =>
    {
        if (alsoUsage is not null) _db.Restore(alsoUsage);
        if (snapshot.IsEmpty) return true;
        return await Run(() => _engine.Library.Restore(snapshot), "Putting fonts back…") is not null;
    });

    private List<(long Id, ActivationMode Mode)> ActivationOf(IReadOnlyCollection<long> ids) =>
        _db.GetFacesByIds(ids).Where(f => !f.IsReadOnly).Select(f => (f.Id, f.Activation)).ToList();

    /// <summary>Remembers how fonts were active before switching them, so undo switches each back the way it was.</summary>
    private void RememberActivation(string what, List<(long Id, ActivationMode Mode)> before) => Remember(what, async () =>
    {
        static bool On(ActivationMode m) => m is ActivationMode.Temporary or ActivationMode.Permanent;
        bool ok = true;
        var off = before.Where(b => !On(b.Mode)).Select(b => b.Id).ToList();
        if (off.Count > 0) ok &= await Run(() => _engine.Activation.Deactivate(off), "Undoing…") is not null;
        foreach (var group in before.Where(b => On(b.Mode)).GroupBy(b => b.Mode))
        {
            var ids = group.Select(b => b.Id).ToList();
            ok &= await Run(() => _engine.Activation.Activate(ids, group.Key), "Undoing…") is not null;
        }
        return ok;
    });

    private static string FontCount(int n) => n == 1 ? "1 font" : $"{n:N0} fonts";

    private void OnEditMenuOpened(object sender, RoutedEventArgs e)
    {
        UndoMenu.IsEnabled = _undo.Count > 0;
        UndoMenu.Header = _undo.Count > 0 ? "_Undo " + _undo[^1].What : "_Undo";
    }

    // Ctrl+Z in a text box undoes typing there, not a change to the library.
    private void OnUndoKey(object sender, ExecutedRoutedEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;
        Undo();
    }

    private void OnUndoMenu(object sender, RoutedEventArgs e) => Undo();

    private async void Undo()
    {
        if (_busy) return;
        if (_undo.Count == 0) { ShowNews("Nothing to undo."); return; }
        var step = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        bool done, told = false;
        try { done = await step.Undo(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            Msg.Show(this, ex.Message, "Undo", MessageBoxButton.OK, MessageBoxImage.Warning);
            done = false;
            told = true; // the message box has just said so
        }
        AfterChange();
        if (done) ShowNews($"Undid {step.What}." + (_undo.Count > 0 ? $" Ctrl+Z again undoes {_undo[^1].What}." : ""));
        else if (!told) ShowNews($"Couldn't undo {step.What}.");
    }
}
