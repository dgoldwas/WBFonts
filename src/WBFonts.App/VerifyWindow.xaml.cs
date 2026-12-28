using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using WBFonts.Core;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;

namespace WBFonts.App;

/// <summary>One problem as the Verify window lists it.</summary>
public sealed class VerifyRow(VerifyIssue issue, string fontFolder)
{
    private static Brush Themed(string key) => (Brush)Application.Current.Resources[key];

    public VerifyIssue Issue { get; } = issue;
    public string Title => Issue.Problem switch
    {
        VerifyProblem.Missing => "Missing",
        VerifyProblem.Moved => "Moved",
        VerifyProblem.Changed => "Changed",
        VerifyProblem.Unreadable => "Can't be read",
        VerifyProblem.Damaged => Issue.Severity == CheckSeverity.Info ? "Minor flaw" : "Damaged",
        VerifyProblem.WindowsRejects => "Windows refuses it",
        VerifyProblem.MissingCompanion => "No .pfm file",
        VerifyProblem.OutsideFontFolder => "Outside the font folder",
        VerifyProblem.NotInLibrary => "Not in a library",
        VerifyProblem.Duplicate => "Duplicate",
        VerifyProblem.Junk => "Not a font",
        VerifyProblem.MissingOriginal => "Original gone",
        VerifyProblem.OrphanRecord => "Leftover record",
        VerifyProblem.DatabaseDamage => "Database damage",
        _ => Issue.Problem.ToString(),
    };
    public string Font => Issue.Font;
    // Paths inside the font folder read shorter without it, as in the file column.
    public string Detail { get; } = issue.Detail.Replace(Path.TrimEndingDirectorySeparator(fontFolder) + Path.DirectorySeparatorChar, "", StringComparison.OrdinalIgnoreCase);
    public string RelativePath { get; } = issue.Path.StartsWith(Path.TrimEndingDirectorySeparator(fontFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? Path.GetRelativePath(fontFolder, issue.Path) : issue.Path;
    public string FixText => Issue.CanFix ? "Fix: " + Issue.FixText : "";
    public Visibility FixVisibility => Issue.CanFix ? Visibility.Visible : Visibility.Collapsed;
    public Brush SeverityBrush => Issue.Severity switch
    {
        CheckSeverity.Error => Themed("CautionBrush"),
        CheckSeverity.Warning => Themed("WarnBrush"),
        _ => Themed("MutedBrush"),
    };
}

/// <summary>
/// Tools › Verify database and Verify font folder: runs one of the checks in <see cref="VerifyService"/>, lists what it
/// found, worst first, and fixes what can safely be fixed. Fonts found in the font folder but in no library are added
/// through the main window's usual import, so they land in the library the user is looking at.
/// </summary>
public partial class VerifyWindow : Window
{
    private readonly Engine _engine;
    private readonly Func<IReadOnlyList<string>, Task<bool>> _addToLibrary;
    private readonly Action _changed;
    private readonly string _libraryName;
    private VerifyReport? _report;
    private string _afterFix = "";
    private CancellationTokenSource? _running;

    /// <param name="addToLibrary">Adds font files to the library the user is looking at; false if nothing was added.</param>
    /// <param name="changed">Called after a fix changed the library, so the main window can show it.</param>
    public VerifyWindow(Engine engine, bool fontFolder, string libraryName, Func<IReadOnlyList<string>, Task<bool>> addToLibrary, Action changed)
    {
        _engine = engine;
        _addToLibrary = addToLibrary;
        _changed = changed;
        _libraryName = libraryName;
        InitializeComponent();
        WindowFrame.Attach(this, Root, null, MaximizeButton, CloseButton, 52);
        WindowPlacement.Track(this, "Verify");
        (fontFolder ? ModeFolder : ModeDatabase).IsChecked = true;
        ShowMode();
        Closed += (_, _) => _running?.Cancel();
    }

    private bool FolderMode => ModeFolder.IsChecked == true;

    private void ShowMode()
    {
        ModeText.Text = FolderMode
            ? "Reads every file in the font folder: that each font opens, isn't damaged inside, and that Windows will load it. Also finds duplicates, font files no library holds, and files that aren't fonts."
            : "Checks every font in your libraries against its file: missing, moved or changed files, and PostScript fonts without their .pfm. Only the fonts in your libraries are read.";
        EmptyText.Text = FolderMode ? "Press Verify to check every file in the font folder. Nothing is changed until you fix something."
            : "Press Verify to check your libraries against the font files. Nothing is changed until you fix something, except that missing fonts are marked missing.";
    }

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _running?.Cancel();
        _report = null;
        Results.ItemsSource = null;
        SummaryText.Text = StatusText.Text = "";
        EmptyText.Visibility = Visibility.Visible;
        ShowMode();
        UpdateButtons();
    }

    /// <summary>Starts the check (the main window opens this window and calls it straight away).</summary>
    public void Start() => OnRun(this, new RoutedEventArgs());

    private async void OnRun(object sender, RoutedEventArgs e)
    {
        if (_running is not null) { _running.Cancel(); return; }
        _running = new CancellationTokenSource();
        var token = _running.Token;
        bool folder = FolderMode;
        RunButton.Content = "Stop";
        ModeDatabase.IsEnabled = ModeFolder.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        StatusText.Text = folder ? "Reading the font folder…" : "Checking your libraries…";
        var progress = new Progress<ImportProgress>(p =>
        {
            if (p.Total <= 0 || token.IsCancellationRequested) return;
            Progress.IsIndeterminate = false;
            Progress.Maximum = p.Total;
            Progress.Value = p.Done;
            if (p.CurrentFile.Length > 0) StatusText.Text = $"Checked {p.Done:N0} of {p.Total:N0} — {Path.GetFileName(p.CurrentFile)}";
        });
        try
        {
            var report = await Task.Run(() => folder ? _engine.Verify.VerifyFontFolder(progress, token) : _engine.Verify.VerifyDatabase(progress, token), token);
            Show(report);
            if (!folder) _changed(); // missing fonts were marked missing
        }
        catch (OperationCanceledException) { StatusText.Text = "Stopped."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            StatusText.Text = "";
            Msg.Show(this, ex.Message, "Verify", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _running = null;
            RunButton.Content = "Verify again";
            ModeDatabase.IsEnabled = ModeFolder.IsEnabled = true;
            Progress.Visibility = Visibility.Collapsed;
            UpdateButtons();
        }
    }

    private void Show(VerifyReport report)
    {
        _report = report;
        int notes = report.Issues.Count - report.Errors - report.Warnings;
        var parts = new List<string> { $"{report.Checked:N0} font file{(report.Checked == 1 ? "" : "s")} checked in {report.Took.TotalSeconds:N1} s" };
        if (report.Errors > 0) parts.Add($"{report.Errors:N0} error{(report.Errors == 1 ? "" : "s")}");
        if (report.Warnings > 0) parts.Add($"{report.Warnings:N0} warning{(report.Warnings == 1 ? "" : "s")}");
        if (notes > 0) parts.Add($"{notes:N0} note{(notes == 1 ? "" : "s")}");
        SummaryText.Text = string.Join(" · ", parts);
        StatusText.Text = _afterFix + (report.Issues.Count == 0 ? (FolderMode ? "Every file in the font folder is a sound font." : "Every font in your libraries matches its file.")
            : report.Errors + report.Warnings == 0 ? "Nothing is wrong; there are only notes." : "");
        _afterFix = "";
        ShowRows();
    }

    private void ShowRows()
    {
        if (_report is null) return;
        bool notes = ShowNotesBox.IsChecked == true;
        var rows = _report.Issues.Where(i => notes || i.Severity != CheckSeverity.Info).Select(i => new VerifyRow(i, _engine.VaultFolder)).ToList();
        Results.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Count == 0) EmptyText.Text = _report.Issues.Count == 0 ? "Nothing to report." : "Only notes were found. Tick Show notes to see them.";
        UpdateButtons();
    }

    private void OnShowNotes(object sender, RoutedEventArgs e) => ShowRows();

    private IReadOnlyList<VerifyIssue> Selected => Results.SelectedItems.Cast<VerifyRow>().Select(r => r.Issue).ToList();
    private IReadOnlyList<VerifyIssue> Shown => Results.ItemsSource is IEnumerable<VerifyRow> rows ? rows.Select(r => r.Issue).ToList() : Array.Empty<VerifyIssue>();

    private void UpdateButtons()
    {
        bool idle = _running is null;
        int fixable = Shown.Count(i => i.CanFix), selected = Selected.Count(i => i.CanFix);
        FixAllButton.IsEnabled = idle && fixable > 0;
        FixAllButton.Content = fixable > 0 ? $"Fix all ({fixable:N0})" : "Fix all";
        FixSelectedButton.IsEnabled = FixMenu.IsEnabled = idle && selected > 0;
        SaveButton.IsEnabled = idle && _report is not null;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void OnFixSelected(object sender, RoutedEventArgs e) => Fix(Selected.Where(i => i.CanFix).ToList());

    private void OnFixAll(object sender, RoutedEventArgs e) => Fix(Shown.Where(i => i.CanFix).ToList());

    private async void Fix(IReadOnlyList<VerifyIssue> issues)
    {
        if (issues.Count == 0 || _running is not null) return;
        var lines = issues.GroupBy(i => i.Problem).Select(g => g.Key switch
        {
            VerifyProblem.NotInLibrary => $"• Add {g.Count():N0} font file(s) to {_libraryName}",
            VerifyProblem.Junk => $"• Move {g.Count():N0} file(s) that aren't fonts to the Deleted folder",
            VerifyProblem.Moved => $"• Point {g.Count():N0} font(s) at where they are now",
            VerifyProblem.Changed => $"• Read {g.Count():N0} changed font file(s) again; their sets, tags and notes stay",
            VerifyProblem.MissingOriginal => $"• Forget {g.Count():N0} kept original(s) that are gone",
            VerifyProblem.OrphanRecord => $"• Remove {g.Count():N0} leftover record(s)",
            _ => "",
        }).Where(l => l.Length > 0);
        if (Dialogs.Choose(this, "Fix problems", "WBFonts will:\n\n" + string.Join("\n", lines), "Fix") != 0) return;

        _running = new CancellationTokenSource();
        UpdateButtons();
        StatusText.Text = "Fixing…";
        int fixedCount = 0;
        var failed = new List<(VerifyIssue Issue, string Reason)>();
        try
        {
            var (done, notDone) = await Task.Run(() => _engine.Verify.Fix(issues));
            fixedCount += done;
            failed.AddRange(notDone);
        }
        finally { _running = null; }
        var add = issues.Where(i => i.Problem == VerifyProblem.NotInLibrary).Select(i => i.Path).ToList();
        if (add.Count > 0 && await _addToLibrary(add)) fixedCount += add.Count;
        _changed();
        if (failed.Count > 0)
            Msg.Show(this, string.Join("\n", failed.Take(12).Select(f => $"• {Path.GetFileName(f.Issue.Path)}: {f.Reason}")) +
                           (failed.Count > 12 ? $"\n…and {failed.Count - 12:N0} more" : ""), "Some problems were not fixed", MessageBoxButton.OK, MessageBoxImage.Information);
        // Check again, so the list shows what is left.
        _afterFix = $"Fixed {fixedCount:N0}. ";
        Start();
    }

    private void OnShowInExplorer(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is VerifyRow row) Shell.RevealInExplorer(row.Issue.FoundAt ?? row.Issue.Path);
    }

    private void OnCopyPath(object sender, RoutedEventArgs e)
    {
        var paths = Selected.Select(i => i.Path).ToList();
        if (paths.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, paths));
    }

    private void OnSaveReport(object sender, RoutedEventArgs e)
    {
        if (_report is null) return;
        var dialog = new SaveFileDialog
        {
            Title = "Save the report", Filter = "Text files (*.txt)|*.txt",
            FileName = $"WBFonts {(FolderMode ? "font folder" : "database")} check {DateTime.Now:yyyy-MM-dd HHmm}.txt",
        };
        if (dialog.ShowDialog(this) != true) return;
        var text = new System.Text.StringBuilder();
        text.AppendLine($"{_report.Title} — {DateTime.Now:f}");
        text.AppendLine(SummaryText.Text);
        text.AppendLine();
        foreach (var issue in _report.Issues)
        {
            var row = new VerifyRow(issue, _engine.VaultFolder);
            text.AppendLine($"[{issue.Severity}] {row.Title}: {issue.Font}");
            text.AppendLine($"    {issue.Path}");
            text.AppendLine($"    {issue.Detail}");
        }
        File.WriteAllText(dialog.FileName, text.ToString());
        StatusText.Text = $"Saved the report to {dialog.FileName}.";
    }
}
