using System.IO;
using System.Windows;
using WBFonts.Core.Library;
using WBFonts.Core.Sharing;

namespace WBFonts.App;

// Sharing the library with the user's other computers through the font folder: what the window shows and asks.
// The work itself is WBFonts.Core.Sharing.SharedLibrary, run in the background by the engine.
public partial class MainWindow
{
    private DateTime _sharingProgressShown;

    private void StartSharing()
    {
        _engine.LibrarySynced += OnLibrarySynced;
        _engine.SharingProgress += OnSharingProgress;
        // Asked from the background pass, which must not wait for a person: it holds the removals and carries on (taking in
        // fonts the other computers added, among the rest), and the question is put when this window is showing.
        _engine.Sharing.ConfirmRemoval = notice =>
        {
            if (!_exiting) Dispatcher.BeginInvoke(() => OnRemovalsHeld(notice));
            return false;
        };
        IsVisibleChanged += OnShownAskAboutRemovals;
        StateChanged += OnShownAskAboutRemovals;
    }

    private void StopSharing()
    {
        _engine.LibrarySynced -= OnLibrarySynced;
        _engine.SharingProgress -= OnSharingProgress;
        _engine.Sharing.ConfirmRemoval = null;
        IsVisibleChanged -= OnShownAskAboutRemovals;
        StateChanged -= OnShownAskAboutRemovals;
    }

    // Removals another computer made that are waiting for a yes or no here, and whether the question is on screen.
    private RemovalNotice? _removalsWaiting;
    private bool _askingAboutRemovals, _removalsNotified;

    /// <summary>On screen, so a dialog it owns can be seen: not hidden in the notification area, and not minimized.</summary>
    private bool OnScreen => IsVisible && WindowState != WindowState.Minimized;

    private void OnRemovalsHeld(RemovalNotice notice)
    {
        if (_exiting) return;
        _removalsWaiting = notice; // the latest count, if it was asked again meanwhile
        if (OnScreen) { AskAboutRemovals(); return; }
        // In the notification area or minimized, a dialog would open behind whatever is in front and leave WBFonts looking frozen.
        if (_removalsNotified) return;
        _removalsNotified = true;
        ((App)Application.Current).Notify("Shared library: fonts removed elsewhere",
            $"{RemovalWho(notice)} removed {RemovalWhat(notice)} from the shared library. Nothing is removed here until you " +
            "open WBFonts and decide; everything else keeps syncing.");
    }

    private void OnShownAskAboutRemovals(object? sender, EventArgs e) => OnShownAskAboutRemovals();
    private void OnShownAskAboutRemovals(object sender, DependencyPropertyChangedEventArgs e) => OnShownAskAboutRemovals();

    private void OnShownAskAboutRemovals()
    {
        if (OnScreen && _removalsWaiting is not null)
            Dispatcher.BeginInvoke(AskAboutRemovals, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private void AskAboutRemovals()
    {
        if (_exiting || _askingAboutRemovals || !OnScreen || _removalsWaiting is not { } notice) return;
        _askingAboutRemovals = true;
        try
        {
            _removalsWaiting = null;
            _removalsNotified = false;
            if (ConfirmRemovals(notice))
            {
                _engine.Sharing.ApproveRemovals(notice);
                _engine.RequestSync();
                ShowNews("Removing them here…");
            }
            else ShowNews("Removals from another computer are on hold.");
        }
        finally { _askingAboutRemovals = false; }
        if (_removalsWaiting is not null) AskAboutRemovals(); // asked again, with a new count, while the dialog was open
    }

    private static string RemovalWho(RemovalNotice notice) => notice.From.Count == 0 ? "Another computer" : string.Join(" and ", notice.From);

    private static string RemovalWhat(RemovalNotice notice) => notice.Libraries > 0
        ? $"{notice.Libraries:N0} librar{(notice.Libraries == 1 ? "y" : "ies")}" + (notice.Fonts > 0 ? $" and {notice.Fonts:N0} font(s)" : "")
        : $"{notice.Fonts:N0} fonts";

    private bool ConfirmRemovals(RemovalNotice notice)
    {
        return Dialogs.ChooseDanger(this, "Shared library",
            $"{RemovalWho(notice)} removed {RemovalWhat(notice)} from the shared library.\n\nRemove them from this PC's library too? Only WBFonts' list changes here; " +
            "the font files are left for your sync program to deal with.\n\nIf this looks wrong, choose Not now: nothing is removed here, " +
            "and WBFonts asks again when that computer's library next changes.", "Remove them here", "Not now") == 0;
    }

    private void OnLibrarySynced(SyncReport report) => Dispatcher.BeginInvoke(() =>
    {
        if (_exiting) return;
        if (!_busy) { Progress.Visibility = Visibility.Collapsed; EndProgress(); }
        if (report.CatalogueChanged) AfterChange();
        if (report.CatalogueChanged || report.HeardFrom.Count > 0) ShowStatus(report.Describe() + NewFilesNote(report));
        else if (report.NewFiles > 0 && report.NewFiles != _newFilesShown) ShowStatus(NewFilesNote(report).Trim());
        _newFilesShown = report.NewFiles;
    });

    private int _newFilesShown;

    private static string NewFilesNote(SyncReport report) => report.NewFiles == 0 ? ""
        : $" {report.NewFiles:N0} new font file(s) in the font folder aren't in a library: Library › Add new fonts from the font folder.";

    private void OnSharingProgress(ImportProgress p)
    {
        // A pass over a big folder reports every file; the status line needs only a few updates a second.
        var now = DateTime.UtcNow;
        if ((now - _sharingProgressShown).TotalMilliseconds < 250 || p.CurrentFile.Length == 0) return;
        _sharingProgressShown = now;
        Dispatcher.BeginInvoke(() =>
        {
            if (_exiting || _busy) return;
            ShowProgress(p.Total > 0 ? $"Reading the font folder: {p.Done:N0} of {p.Total:N0} — {Path.GetFileName(p.CurrentFile)}"
                : $"Adding fonts from the shared library: {p.Done:N0} — {Path.GetFileName(p.CurrentFile)}");
        });
    }

    /// <summary>
    /// When the font folder holds a library another of the user's computers shares, and this one isn't sharing yet, offers to
    /// join. Asked once for each font folder; Preferences turns sharing on or off at any time.
    /// </summary>
    private void OfferSharing()
    {
        if (_exiting || _engine.Sharing.Enabled) return;
        string folder = Path.GetFullPath(_engine.VaultFolder).TrimEnd('\\');
        if (string.Equals(_db.GetSetting(SharedLibrary.AskedSetting), folder, StringComparison.OrdinalIgnoreCase)) return;
        var others = _engine.Sharing.ComputersIn(folder);
        if (others.Count == 0) return;
        _db.SetSetting(SharedLibrary.AskedSetting, folder);
        var newest = others[0];
        int mine = _db.GetCounts().Faces;
        string text = $"This font folder holds a library shared by {string.Join(" and ", others.Select(o => o.Name).Distinct())}" +
                      $" ({newest.Fonts:N0} fonts, {newest.Sets:N0} sets, last changed {newest.Written.ToLocalTime():g}).\n\n" +
                      "Share it on this PC too? WBFonts then takes in its fonts, sets, tags and favorites, and keeps both computers' " +
                      "changes in step as your sync program copies the folder between them." +
                      (mine > 0 ? $"\n\nThe {mine:N0} font(s) already in this PC's libraries join the shared library." : "");
        if (Dialogs.Choose(this, "Shared library found", text, "Share it here", "Not now") != 0) return;
        SetSharing(true);
    }

    /// <summary>Turns sharing on or off for this library and starts or stops the background work.</summary>
    private void SetSharing(bool on)
    {
        _engine.SetSharing(on);
        if (on)
        {
            ShowNews("Sharing this library through the font folder; reading it now…");
            _engine.StartSharing();
        }
        else
        {
            ShowNews("This library is no longer shared. Fonts active from the font folder stay active until you switch them off.");
        }
    }

    private async Task<SyncReport?> SyncNowAsync()
    {
        if (!_engine.Sharing.Enabled) return null;
        var report = await Run<SyncReport?>(() => _engine.SyncNow(), "Syncing the shared library…");
        if (report is null) return null;
        if (report.CatalogueChanged) AfterChange();
        return report;
    }

    private async void OnSyncNow(object sender, RoutedEventArgs e)
    {
        if (!_engine.Sharing.Enabled)
        {
            ShowNews("This library isn't shared. Turn on \"Share this library with my other computers\" in Edit › Preferences first.");
            return;
        }
        if (await SyncNowAsync() is { } report) ShowNews(report.Describe() + NewFilesNote(report));
    }

    /// <summary>Opens Search folder for fonts on the font folder, where fonts that aren't in a library yet are marked New.</summary>
    private void OnAddNewFromFontFolder(object sender, RoutedEventArgs e)
    {
        if (_folderSearch is { IsLoaded: true }) _folderSearch.Close();
        _folderSearch = new FolderSearchWindow(_db, TargetLibraryId(), (library, files, set) => ImportPathsAsync(library, files, set),
            _engine.VaultFolder, _engine.Library.DeletedRoot, scanFontFolderNow: true) { Owner = this };
        _folderSearch.Closed += (_, _) => _folderSearch = null;
        _folderSearch.Show();
    }

    private void UpdateSharingMenu()
    {
        bool shared = _engine.Sharing.Enabled;
        int waiting = shared ? _engine.Sharing.NewFiles.Count : 0;
        SyncNowMenu.Visibility = shared ? Visibility.Visible : Visibility.Collapsed;
        AddNewFromFolderMenu.Header = waiting > 0 ? $"Add new fonts from the font _folder… ({waiting:N0})" : "Add new fonts from the font _folder…";
    }
}
