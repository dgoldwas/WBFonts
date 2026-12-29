using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using WBFonts.Core.Updates;

namespace WBFonts.App;

// Shows "Update available" in the title bar when GitHub has a newer release, and installs it on request.
// The same flow as WBTunes: check quietly, download while you keep working, ask before closing to install.
// Everything the user asks about updates is answered in one UpdateWindow; only WBFonts' own checks are silent.
public partial class MainWindow
{
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private readonly CancellationTokenSource _lifetime = new();
    private AvailableUpdate? _availableUpdate, _latestRelease;
    private string? _pendingUpdateSetup, _pendingUpdateVersion;
    private bool _updateDownloading, _updateChecking;
    private CancellationTokenSource? _updateDownload;

    private double _updateProgress;
    private UpdateWindow? _updateWindow;

    internal UpdateSource Updates { get; set; } = new();

    private void StartUpdateChecks()
    {
        if (App.Hosted) return;
        if (UpdateService.TakeLastResult() is { } result && result.StartsWith("failed", StringComparison.OrdinalIgnoreCase))
            ShowStatus($"The last update didn't install ({result["failed: ".Length..]}). WBFonts will offer it again.");
        _updateTimer.Tick += async (_, _) => await CheckForUpdateQuietlyAsync();
        _updateTimer.Start();
        // Let the libraries load first; the check is a single small request.
        _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(TimeSpan.FromSeconds(8)); await CheckForUpdateQuietlyAsync(); }, DispatcherPriority.ApplicationIdle);
    }

    internal async Task CheckForUpdateQuietlyAsync()
    {
        if (_updateDownloading || _exiting || _pendingUpdateSetup is not null) return;
        try { await RefreshUpdateAsync(_lifetime.Token); }
        catch (Exception) { } // offline, GitHub unavailable, no sign-in or WBFonts closing: try again later
    }

    private async Task<AvailableUpdate?> RefreshUpdateAsync(CancellationToken cancel)
    {
        _latestRelease = await Updates.CheckLatest(cancel);
        if (_latestRelease is null) throw new InvalidOperationException("GitHub has no WBFonts release with an installer.");
        var update = UpdateService.IsNewer(_latestRelease.Version, Updates.CurrentVersion) ? _latestRelease : null;
        if (_exiting || _updateDownloading) return null;
        _availableUpdate = update;
        UpdateButton.Visibility = update is null ? Visibility.Collapsed : Visibility.Visible;
        if (update is not null)
        {
            UpdateButtonText.Text = "Update available";
            UpdateButton.ToolTip = $"WBFonts {update.Version} is available (you have {Updates.CurrentVersion}). Click to download and install it.";
            if (!App.Hosted) ((App)Application.Current).SetTrayStatus($"WBFonts — version {update.Version} is available");
        }
        return update;
    }

    /// <summary>Says why GitHub didn't answer in words a user can act on.</summary>
    private static string DescribeCheckFailure(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests } =>
            "GitHub is limiting how often this computer can ask. Try again in an hour, or see the releases at " +
            $"https://github.com/{WBFonts.Core.Updates.UpdateService.Repository}/releases.",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound } =>
            "GitHub didn't find a WBFonts release. See " + $"https://github.com/{WBFonts.Core.Updates.UpdateService.Repository}/releases.",
        HttpRequestException or TaskCanceledException => "GitHub couldn't be reached. Check the internet connection and try again.\n\n" + ex.Message,
        _ => ex.Message + "\n\nTry again later, or see the releases at " + $"https://github.com/{UpdateService.Repository}/releases.",
    };

    /// <summary>Opens the update window, or brings the open one forward and leaves it as it is. Returns once it is closed.</summary>
    private void ShowUpdateWindow(Action<UpdateWindow> fill)
    {
        if (_updateWindow is { } open) { open.Activate(); return; }
        var window = _updateWindow = new UpdateWindow(this, Updates.CurrentVersion);
        // Cleared as it closes, so whatever its button started can open the next one.
        window.Closed += (_, _) => _updateWindow = null;
        fill(window);
        window.ShowDialog();
    }

    /// <summary>Changes what the open update window says, or opens one to say it.</summary>
    private void SayInUpdateWindow(Action<UpdateWindow> fill)
    {
        if (_updateWindow is { } open) { fill(open); open.Activate(); }
        else ShowUpdateWindow(fill);
    }

    // Help > Check for Updates: asks GitHub now and says what it found, offering to install a newer release.
    private void OnCheckForUpdates(object sender, RoutedEventArgs e)
    {
        if (_updateDownloading && _availableUpdate is { } update)
            ShowUpdateWindow(w => w.ShowDownloading(update, _updateProgress, () => _updateDownload?.Cancel()));
        else if (_pendingUpdateSetup is not null) ConfirmInstallUpdate();
        else if (_updateWindow is { } open) open.Activate();
        else if (!_updateChecking) _ = CheckNowAsync();
    }

    private async Task CheckNowAsync()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        bool answered = false, canceled = false;
        // GitHub usually answers at once; only a slow check gets a window of its own, which then shows the result.
        var slow = new DispatcherTimer { Interval = Updates.Patience };
        slow.Tick += (_, _) =>
        {
            slow.Stop();
            ShowUpdateWindow(w =>
            {
                w.Closed += (_, _) => { if (!answered) { canceled = true; cancel.Cancel(); } };
                w.ShowChecking();
            });
        };
        Action<UpdateWindow> result;
        _updateChecking = true;
        slow.Start();
        try
        {
            var update = await RefreshUpdateAsync(cancel.Token);
            result = update is null ? w => w.ShowUpToDate(_latestRelease) : w => Offer(w, update);
        }
        catch (Exception ex) { result = w => w.ShowProblem("Check for Updates", "WBFonts couldn't check for updates", DescribeCheckFailure(ex)); }
        finally { slow.Stop(); answered = true; _updateChecking = false; }
        // A download started from the title bar meanwhile has already answered the question.
        if (canceled || _exiting || _updateDownloading || _pendingUpdateSetup is not null) return;
        SayInUpdateWindow(result);
    }

    private void Offer(UpdateWindow window, AvailableUpdate update) => window.ShowAvailable(update, () =>
    {
        window.Close();
        _ = DownloadUpdateAsync(update);
    });

    // The "Update available" button, which reads "Restart to update" once the installer is here.
    private void OnUpdate(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdateSetup is not null) ConfirmInstallUpdate();
        else if (_availableUpdate is { } update && !_updateDownloading) ShowUpdateWindow(w => Offer(w, update));
    }

    private async Task DownloadUpdateAsync(AvailableUpdate update)
    {
        if (_updateDownloading) return;
        _updateDownloading = true;
        _updateProgress = 0;
        UpdateButton.IsEnabled = false;
        UpdateButtonText.Text = "Downloading update…";
        try
        {
            _updateDownload = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            var progress = new Progress<double>(p =>
            {
                if (!_updateDownloading) return; // the last report can arrive after the download has ended
                _updateProgress = p;
                UpdateButtonText.Text = $"Downloading update… {p:P0}";
                _updateWindow?.ReportDownload(p);
            });
            string setup = await Updates.Download(update, progress, _updateDownload.Token);
            _pendingUpdateSetup = setup;
            _pendingUpdateVersion = update.Version;
            _updateDownloading = false;
            UpdateButtonText.Text = "Restart to update";
            UpdateButton.IsEnabled = true;
            UpdateButton.ToolTip = $"WBFonts {update.Version} is downloaded. Click to install it.";
        }
        catch (Exception ex)
        {
            _updateDownloading = false;
            if (_exiting) return;
            UpdateButton.IsEnabled = true;
            UpdateButtonText.Text = "Update available";
            if (_updateDownload?.IsCancellationRequested == true) return; // the user stopped it
            SayInUpdateWindow(w => w.ShowProblem("Update available", "The update couldn't be downloaded", DescribeCheckFailure(ex)));
            return;
        }
        if (!_exiting) ConfirmInstallUpdate();
    }

    private void ConfirmInstallUpdate() => SayInUpdateWindow(w =>
    {
        if (!SayBusy(w)) w.ShowReady(_pendingUpdateVersion ?? "", () => InstallUpdate(w));
    });

    private bool SayBusy(UpdateWindow window)
    {
        if (_busy) window.ShowBusy();
        return _busy;
    }

    private void InstallUpdate(UpdateWindow window)
    {
        if (_pendingUpdateSetup is null || SayBusy(window)) return;
        try { Updates.Install(_pendingUpdateSetup, _pendingUpdateVersion ?? ""); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            window.ShowProblem("Update ready", "The update couldn't be started", $"{ex.Message}\n\nRun {_pendingUpdateSetup} to install it yourself.");
            return;
        }
        window.Close();
        Updates.Exit(); // the helper waits for this process to end before running Setup
    }
}
