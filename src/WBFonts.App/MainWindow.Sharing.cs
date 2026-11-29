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
        // Asked from the background pass; the answer comes from this window.
        _engine.Sharing.ConfirmRemoval = notice => !_exiting && Dispatcher.Invoke(() => ConfirmRemovals(notice));
    }

    private void StopSharing()
    {
        _engine.LibrarySynced -= OnLibrarySynced;
        _engine.SharingProgress -= OnSharingProgress;
        _engine.Sharing.ConfirmRemoval = null;
    }

    private bool ConfirmRemovals(RemovalNotice notice)
    {
        string who = notice.From.Count == 0 ? "Another computer" : string.Join(" and ", notice.From);
        string what = notice.Libraries > 0
            ? $"{notice.Libraries:N0} librar{(notice.Libraries == 1 ? "y" : "ies")}" + (notice.Fonts > 0 ? $" and {notice.Fonts:N0} font(s)" : "")
            : $"{notice.Fonts:N0} fonts";
        return Dialogs.Choose(this, "Shared library",
            $"{who} removed {what} from the shared library.\n\nRemove them from this PC's library too? Only WBFonts' list changes here; " +
            "the font files are left for your sync program to deal with.\n\nIf this looks wrong, choose Not now: nothing is removed here, " +
            "and WBFonts asks again when that computer's library next changes.", "Remove them here", "Not now") == 0;
    }

    private void OnLibrarySynced(SyncReport report) => Dispatcher.BeginInvoke(() =>
    {
        if (_exiting) return;
        if (!_busy) Progress.Visibility = Visibility.Collapsed;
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
            ShowStatus(p.Total > 0 ? $"Reading the font folder: {p.Done:N0} of {p.Total:N0} — {Path.GetFileName(p.CurrentFile)}"
                : $"Adding fonts from the shared library: {p.Done:N0} — {Path.GetFileName(p.CurrentFile)}");
        });
    }

    /// <summary>
    /// When the font folder holds a library another of the user's computers shares, and this one isn't sharing yet, offers to
    /// join. Asked once for each font folder; Settings turns sharing on or off at any time.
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
                      "Share it on this PC too? WBFonts then takes in its fonts, sets, tags and favourites, and keeps both computers' " +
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
            ShowStatus("Sharing this library through the font folder; reading it now…");
            _engine.StartSharing();
        }
        else
        {
            ShowStatus("This library is no longer shared. Fonts active from the font folder stay active until you switch them off.");
        }
    }

    private async Task<SyncReport?> SyncNowAsync()
    {
        if (!_engine.Sharing.Enabled) return null;
        var report = await Run<SyncReport?>(() => _engine.SyncNow(), "Syncing the shared library…");
        if (report is null) return null;
        if (report.CatalogueChanged) AfterChange();
        ShowStatus(report.Describe() + NewFilesNote(report));
        return report;
    }

    private async void OnSyncNow(object sender, RoutedEventArgs e)
    {
        if (!_engine.Sharing.Enabled)
        {
            Msg.Show(this, "This library isn't shared. Turn on \"Share this library with my other computers\" in Edit › Settings first.", "Shared library");
            return;
        }
        await SyncNowAsync();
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
