using WBFonts.Core.Updates;

namespace WBFonts.App;

/// <summary>Where the main window gets its updates: GitHub, or a made-up source in tests so they never download or install anything.</summary>
internal sealed class UpdateSource
{
    public string CurrentVersion { get; init; } = UpdateService.CurrentVersion;
    /// <summary>How long a check may take before a window says it is going on.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(0.5);
    public Func<CancellationToken, Task<AvailableUpdate?>> CheckLatest { get; init; } = UpdateService.CheckLatestAsync;
    public Func<AvailableUpdate, IProgress<double>, CancellationToken, Task<string>> Download { get; init; } = UpdateService.DownloadAsync;
    /// <summary>Hands the installer to the helper that runs it once WBFonts has closed.</summary>
    public Action<string, string> Install { get; init; } = UpdateService.LaunchInstallerAfterExit;
    public Action Exit { get; init; } = () => ((App)System.Windows.Application.Current).ExitApplication();
}
