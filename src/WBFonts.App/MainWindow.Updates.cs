using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using WBFonts.Core.Updates;

namespace WBFonts.App;

// Shows "Update available" in the title bar when GitHub has a newer release, and installs it on request.
// The same flow as WBTunes: check quietly, download while you keep working, ask before closing to install.
public partial class MainWindow
{
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private readonly CancellationTokenSource _lifetime = new();
    private AvailableUpdate? _availableUpdate, _latestRelease;
    private string? _pendingUpdateSetup, _pendingUpdateVersion;
    private bool _updateDownloading;

    private void StartUpdateChecks()
    {
        if (UpdateService.TakeLastResult() is { } result && result.StartsWith("failed", StringComparison.OrdinalIgnoreCase))
            ShowStatus($"The last update didn't install ({result["failed: ".Length..]}). WBFonts will offer it again.");
        _updateTimer.Tick += async (_, _) => await CheckForUpdateQuietlyAsync();
        _updateTimer.Start();
        // Let the libraries load first; the check is a single small request.
        _ = Dispatcher.InvokeAsync(async () => { await Task.Delay(TimeSpan.FromSeconds(8)); await CheckForUpdateQuietlyAsync(); }, DispatcherPriority.ApplicationIdle);
    }

    private async Task CheckForUpdateQuietlyAsync()
    {
        if (_updateDownloading || _exiting || _pendingUpdateSetup is not null) return;
        try { await RefreshUpdateAsync(); }
        catch (Exception) { } // offline, GitHub unavailable, no sign-in or WBFonts closing: try again later
    }

    private async Task<AvailableUpdate?> RefreshUpdateAsync()
    {
        _latestRelease = await UpdateService.CheckLatestAsync(_lifetime.Token);
        if (_latestRelease is null) throw new InvalidOperationException("No published release with an installer was found.");
        var update = UpdateService.IsNewer(_latestRelease.Version, UpdateService.CurrentVersion) ? _latestRelease : null;
        if (_exiting || _updateDownloading) return null;
        _availableUpdate = update;
        UpdateButton.Visibility = update is null ? Visibility.Collapsed : Visibility.Visible;
        if (update is not null)
        {
            UpdateButtonText.Text = "Update available";
            UpdateButton.ToolTip = $"WBFonts {update.Version} is available (you have {UpdateService.CurrentVersion}). Click to download and install it.";
            ((App)Application.Current).SetTrayStatus($"WBFonts — version {update.Version} is available");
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
        _ => ex.Message,
    };

    // Help > Check for Updates: asks GitHub now and says what it found, offering to install a newer release.
    private async void OnCheckForUpdates(object sender, RoutedEventArgs e)
    {
        if (_updateDownloading) { Msg.Show(this, "WBFonts is already downloading an update.", "Check for Updates"); return; }
        if (_pendingUpdateSetup is not null) { ConfirmInstallUpdate(); return; }
        CheckForUpdatesMenu.IsEnabled = false;
        try
        {
            var update = await RefreshUpdateAsync();
            if (_exiting) return;
            if (update is null) Dialogs.Update(this, _latestRelease, newer: false);
            else OnUpdate(sender, e);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            Msg.Show(this, "WBFonts couldn't check for updates.\n\n" + DescribeCheckFailure(ex), "Check for Updates");
        }
        finally { CheckForUpdatesMenu.IsEnabled = true; }
    }

    private async void OnUpdate(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdateSetup is not null) { ConfirmInstallUpdate(); return; }
        if (_availableUpdate is not { } update || _updateDownloading) return;
        if (!Dialogs.Update(this, update, newer: true)) return;
        _updateDownloading = true;
        UpdateButton.IsEnabled = false;
        UpdateButtonText.Text = "Downloading update…";
        try
        {
            var progress = new Progress<double>(p => UpdateButtonText.Text = $"Downloading update… {p:P0}");
            string setup = await UpdateService.DownloadAsync(update, progress, _lifetime.Token);
            _pendingUpdateSetup = setup;
            _pendingUpdateVersion = update.Version;
            _updateDownloading = false;
            UpdateButtonText.Text = "Restart to update";
            UpdateButton.IsEnabled = true;
            UpdateButton.ToolTip = $"WBFonts {update.Version} is downloaded. Click to install it.";
            ConfirmInstallUpdate();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or TaskCanceledException)
        {
            _updateDownloading = false;
            UpdateButton.IsEnabled = true;
            UpdateButtonText.Text = "Update available";
            Msg.Show(this, "The update couldn't be downloaded.\n\n" + DescribeCheckFailure(ex), "WBFonts update");
        }
    }

    private void ConfirmInstallUpdate()
    {
        if (_busy) { Msg.Show(this, "Wait for the current operation to finish before updating WBFonts.", "WBFonts update"); return; }
        int choice = Dialogs.Choose(this, "Update ready",
            $"WBFonts {_pendingUpdateVersion} is ready to install.\n\nWBFonts will close, Windows will ask for permission to install, and WBFonts will open again. " +
            "Fonts you have activated stay active.", "Install and reopen", "Later");
        if (choice != 0 || _pendingUpdateSetup is null) return;
        try { UpdateService.LaunchInstallerAfterExit(_pendingUpdateSetup, _pendingUpdateVersion ?? ""); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Msg.Show(this, $"The update couldn't be started: {ex.Message}\n\nRun {_pendingUpdateSetup} to install it yourself.", "WBFonts update");
            return;
        }
        ((App)Application.Current).ExitApplication(); // the helper waits for this process to end before running Setup
    }
}
