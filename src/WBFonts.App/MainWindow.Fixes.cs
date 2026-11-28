using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;

namespace WBFonts.App;

// Correcting fonts: names, family, weight, width, slope, foundry and classification written into the font files, which then
// move to match. The originals are kept, so "Put back the original font" undoes it.
public partial class MainWindow
{
    private void OnCorrectFonts(object sender, RoutedEventArgs e) => CorrectFonts(Selected.Select(f => f.Row).ToList());

    private void OnFamilyCorrectFonts(object sender, RoutedEventArgs e)
    {
        if (CurrentStyle is { } face) CorrectFonts(new List<FaceRow> { face.Row });
    }

    private void CorrectFonts(IReadOnlyList<FaceRow> faces)
    {
        if (faces.Count == 0) return;
        var listed = FaceList.ItemsSource is IEnumerable<FaceItem> items ? items.Select(i => i.Row).ToList() : new List<FaceRow>();
        var answer = Dialogs.CorrectFonts(this, faces,
            listed.Select(f => f.Family).Concat(faces.Select(f => f.Family)),
            Classifier.All.Concat(_db.GetClassifications()),
            listed.Select(f => f.Foundry).Concat(faces.Select(f => f.Foundry)));
        if (answer is not { } a) return;
        ApplyCorrection(faces.Select(f => f.Id).ToList(), a.Edit, a.Options);
    }

    /// <summary>Plans a correction, says what it will do, and on a yes rewrites the files.</summary>
    private async void ApplyCorrection(IReadOnlyCollection<long> ids, FontEdit edit, FixOptions options)
    {
        var plan = _engine.Fixes.Plan(ids, edit, options);
        if (plan.Files.Count == 0)
        {
            string why = plan.Refused.Count > 0
                ? "These fonts can't be corrected:\n" + RefusedList(plan.Refused)
                : "The fonts already have those details.";
            Msg.Show(this, why, "Nothing to correct", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var text = new StringBuilder();
        int files = plan.Files.Count;
        text.Append(files == 1 ? $"Change {(plan.Fonts == 1 ? plan.Files[0].Fixes[0].Face.DisplayName : "1 font file")}?" : $"Change {files:N0} font files ({plan.Fonts:N0} fonts)?");
        text.Append("\n\nThe font files themselves are rewritten");
        text.Append(options.MoveFiles ? ", and moved and renamed to match." : ".");
        text.Append(" WBFonts keeps each original, so you can put it back with Put back the original font.");
        if (plan.ActiveFiles > 0)
            text.Append($"\n\n{plan.ActiveFiles:N0} {(plan.ActiveFiles == 1 ? "is" : "are")} active: turned off, changed and turned back on. Close documents that use {(plan.ActiveFiles == 1 ? "it" : "them")} first; Adobe apps may need restarting to see the new names.");
        if (plan.InPlaceFolders.Count > 0)
            text.Append($"\n\nChanged where you keep {(plan.InPlaceFolders.Count == 1 ? "them" : "them")}: {string.Join(", ", plan.InPlaceFolders.Take(3))}{(plan.InPlaceFolders.Count > 3 ? "…" : "")}");
        foreach (string w in plan.Warnings.Take(4)) text.Append("\n\n").Append(w);
        if (plan.Warnings.Count > 4) text.Append($"\n\n…and {plan.Warnings.Count - 4:N0} more notes like these.");
        if (plan.Refused.Count > 0) text.Append("\n\nNot changed:\n").Append(RefusedList(plan.Refused));
        text.Append("\n\nCheck that each font's licence lets you modify it.");
        if (Dialogs.Choose(this, "Correct fonts", text.ToString(), "Change the font files") != 0) return;

        var before = _db.GetFacesByIds(plan.Files.SelectMany(f => f.Fixes).Select(f => f.Face.Id).ToList()).ToDictionary(f => f.Id, f => f.Family);
        var progress = ProgressReporter("Correcting");
        var result = await Run(() => _engine.Fixes.Run(plan, progress), "Correcting fonts…");
        if (result is null) return;
        AfterFix(before, result.FaceIds);
        ShowStatus(result.Corrected > 0
            ? $"Corrected {result.Corrected:N0} font(s)." + (result.Failed.Count > 0 ? $" {result.Failed.Count:N0} could not be changed." : "")
            : "Nothing was changed.");
        if (result.Failed.Count > 0)
            Msg.Show(this, string.Join("\n", result.Failed.Take(12).Select(f => $"• {f.Font}: {f.Reason}")) +
                           (result.Failed.Count > 12 ? $"\n…and {result.Failed.Count - 12:N0} more" : "") +
                           "\n\nThese fonts were left exactly as they were.", "Some fonts were not corrected", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static string RefusedList(IReadOnlyList<(FaceRow Face, string Reason)> refused) =>
        string.Join("\n", refused.Take(8).Select(r => $"• {r.Face.DisplayName}: {r.Reason}")) + (refused.Count > 8 ? $"\n…and {refused.Count - 8:N0} more" : "");

    private async void OnRestoreOriginals(object sender, RoutedEventArgs e)
    {
        var corrected = Selected.Where(f => f.Row.Corrected).ToList();
        if (corrected.Count == 0) return;
        int files = corrected.Select(f => f.Row.FileId).Distinct().Count();
        string what = files == 1 ? corrected[0].Name : $"{files:N0} font files";
        if (Dialogs.Choose(this, "Put back the original font",
                $"Put back {what} as {(files == 1 ? "it" : "they")} came, before {(files == 1 ? "it was" : "they were")} corrected in WBFonts? " +
                "The original file replaces the corrected one, with its original name and folder.", "Put back") != 0) return;
        var before = corrected.ToDictionary(f => f.Id, f => f.Family);
        var progress = ProgressReporter("Putting back");
        var result = await Run(() => _engine.Fixes.RestoreOriginals(corrected.Select(f => f.Id).ToList(), progress), "Putting back the original fonts…");
        if (result is null) return;
        AfterFix(before, result.FaceIds);
        ShowStatus(result.Corrected > 0 ? $"Put back {result.Corrected:N0} original font file(s)." : "Nothing was changed.");
        if (result.Failed.Count > 0)
            Msg.Show(this, string.Join("\n", result.Failed.Take(12).Select(f => $"• {f.Font}: {f.Reason}")), "Some fonts were not put back",
                MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Fills "Move to family" with a new family, renaming a whole family, and the families the selection could join.</summary>
    private void FillMoveToFamilyMenu()
    {
        var sel = Selected;
        MoveToFamilyMenu.Items.Clear();
        var own = sel.Where(f => !f.Row.IsReadOnly).ToList();
        MoveToFamilyMenu.IsEnabled = own.Count > 0;
        RestoreOriginalItem.Visibility = sel.Any(f => f.Row.Corrected) ? Visibility.Visible : Visibility.Collapsed;
        if (own.Count == 0) return;
        var ids = own.Select(f => f.Id).ToList();
        var families = own.Select(f => f.Family).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (families.Count == 1)
        {
            string old = families[0];
            var rename = new MenuItem { Header = $"Rename the {old} family…" };
            rename.Click += (_, _) =>
            {
                if (Dialogs.Ask(this, "Rename family", $"New name for the {old} family. Every style of it in your libraries is renamed.", old) is not { } name
                    || name == old) return;
                var all = _db.GetFaces(new FaceQuery { ManagedOnly = true, Text = old, SearchIn = SearchField.Family })
                    .Where(f => f.Family.Equals(old, StringComparison.OrdinalIgnoreCase)).Select(f => f.Id).ToList();
                ApplyCorrection(all, new FontEdit { Family = name }, new FixOptions { StylesFromOldFamily = false });
            };
            MoveToFamilyMenu.Items.Add(rename);
        }
        var newFamily = new MenuItem { Header = "New family…" };
        newFamily.Click += (_, _) =>
        {
            if (Dialogs.Ask(this, "Move to a new family", $"Family name for the {ids.Count:N0} selected font(s)", families.Count == 1 ? families[0] : "") is { } name)
                ApplyCorrection(ids, new FontEdit { Family = name }, new FixOptions());
        };
        MoveToFamilyMenu.Items.Add(newFamily);

        // Families to join: the selection's own (merging them), then families in the list that share a first word with it.
        var listed = FaceList.ItemsSource is IEnumerable<FaceItem> items
            ? items.Select(i => i.Family).Distinct(StringComparer.OrdinalIgnoreCase).ToList() : new List<string>();
        var firstWords = families.Select(FirstWord).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = (families.Count > 1 ? families : new List<string>())
            .Concat(listed.Where(f => firstWords.Contains(FirstWord(f)) && !families.Contains(f, StringComparer.OrdinalIgnoreCase)).OrderBy(f => f.Length).Take(12))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (targets.Count > 0) MoveToFamilyMenu.Items.Add(new Separator());
        foreach (string target in targets)
        {
            var mi = new MenuItem { Header = target };
            mi.Click += (_, _) => ApplyCorrection(ids.Where(id => !own.First(f => f.Id == id).Family.Equals(target, StringComparison.OrdinalIgnoreCase)).ToList(),
                new FontEdit { Family = target }, new FixOptions());
            MoveToFamilyMenu.Items.Add(mi);
        }
        static string FirstWord(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? s;
    }

    /// <summary>After fonts were corrected or put back: their family headings stay open, and an open family page follows its style.</summary>
    private void AfterFix(IReadOnlyDictionary<long, string> familiesBefore, IReadOnlyList<long> changed)
    {
        if (changed.Count > 0)
        {
            var now = _db.GetFacesByIds(changed);
            foreach (var f in now)
                if (familiesBefore.TryGetValue(f.Id, out var old) && _expandedFamilies.Contains(old)) _expandedFamilies.Add(f.Family);
            if (FamilyPage.IsVisible && now.FirstOrDefault(f => f.Id == _familyCurrentId) is { } lead && !lead.Family.Equals(_familyName, StringComparison.OrdinalIgnoreCase))
            {
                _familyName = lead.Family;
                _familyIds = _db.GetFaces(new FaceQuery { Text = lead.Family, SearchIn = SearchField.Family })
                    .Where(f => f.Family.Equals(lead.Family, StringComparison.OrdinalIgnoreCase)).Select(f => f.Id).ToList();
            }
        }
        AfterChange();
        if (FamilyPage.IsVisible) RefreshFamilyPage();
    }
}
