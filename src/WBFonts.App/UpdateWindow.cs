using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WBFonts.Core.Updates;

namespace WBFonts.App;

/// <summary>
/// The window that says everything about updates, the same in every Warm Butter app: WB Tunes' "Update available" window in look,
/// sizes and wording. It stays open while what it says changes, from checking to what was found, so there is only ever one.
/// </summary>
internal sealed class UpdateWindow : Window
{
    private readonly TextBlock _heading = new() { FontSize = 21, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Maximum = 1, Margin = new Thickness(0, 4, 0, 20) };
    private readonly ScrollViewer _scroller;
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly string _current;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private AvailableUpdate? _downloading;

    /// <param name="current">The version that is running.</param>
    public UpdateWindow(Window owner, string current)
    {
        _current = current;
        // From the notification area, or minimized, there is no window to be centered on.
        bool over = owner is { IsVisible: true } && owner.WindowState != WindowState.Minimized;
        if (over) Owner = owner;
        WindowStartupLocation = over ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = !over;
        Style = (Style)Application.Current.FindResource("ThemedWindow");
        // The other apps' font and colors, so the window is the same in all of them.
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "UpdateWindowBrush");
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/WBFonts;component/assets/WBFonts.ico"));
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        AutomationProperties.SetHeadingLevel(_heading, AutomationHeadingLevel.Level1);
        AutomationProperties.SetLiveSetting(_heading, AutomationLiveSetting.Assertive);
        _text.SetResourceReference(TextBlock.ForegroundProperty, "UpdateTextBrush");
        // Long reasons scroll, so the buttons always stay on the screen.
        _scroller = new ScrollViewer
        {
            Content = _text, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Max(120, SystemParameters.WorkArea.Height - 260), Margin = new Thickness(0, 0, 0, 20),
        };
        Content = new StackPanel { Margin = new Thickness(24), Children = { _heading, _progress, _scroller, _buttons } };

        SourceInitialized += (_, _) => ColorTitleBar();
        Theme.Changed += ColorTitleBar;
        Closed += (_, _) => { Theme.Changed -= ColorTitleBar; _watch.Stop(); };
        // Stay centered when what it says gets longer or shorter.
        SizeChanged += (_, e) => { if (IsLoaded && e.PreviousSize.Height > 0) Top -= (e.NewSize.Height - e.PreviousSize.Height) / 2; };
        Loaded += (_, _) => FocusMainButton();
    }

    public void ShowChecking() =>
        Say("Check for Updates", "Checking for updates…", "", double.NaN, Quiet("Cancel"));

    public void ShowUpToDate(AvailableUpdate? release) =>
        Say("Check for Updates", "WBFonts is up to date", $"You have WBFonts {_current}.", null, ReleaseNotes(release), Quiet("Close"));

    public void ShowAvailable(AvailableUpdate release, Action download)
    {
        string size = release.Size > 0 ? $" ({release.Size / 1048576.0:N0} MB)" : "";
        Say("Update available", "A new version is available",
            $"WBFonts {release.Version} is available. You have {_current}.\n\n" +
            $"Download the installer{size} while you keep working. WBFonts will ask before closing to install it and reopen.", null,
            ReleaseNotes(release), Quiet("Later"), Accent("Download and install", download));
    }

    public void ShowDownloading(AvailableUpdate release, double progress, Action cancel)
    {
        var stop = new Button { Content = "Cancel download" };
        stop.Click += (_, _) => { Close(); cancel(); };
        Say("Update available", "Downloading the update", DownloadText(release, progress), progress, stop, Quiet("Close"));
        _downloading = release;
    }

    /// <summary>Moves the download along, when that is what the window shows.</summary>
    public void ReportDownload(double progress)
    {
        if (_downloading is null) return;
        _progress.Value = progress;
        _text.Text = DownloadText(_downloading, progress);
    }

    private static string DownloadText(AvailableUpdate release, double progress)
    {
        const double mb = 1048576;
        return (release.Size > 0 ? $"{progress * release.Size / mb:N1} MB of {release.Size / mb:N1} MB" : $"{Math.Floor(progress * 100)}% done") + "\n\nYou can keep working.";
    }

    /// <param name="work">What WBFonts is still doing, or null. Until that is done it can't be installed.</param>
    public void ShowReady(string version, Func<string?> work, Action install)
    {
        // This can open by itself while someone is typing, so Enter must not install: focus starts on Later.
        var now = Accent("Install now", install, onEnter: false);
        string Text() => work() is { } doing
            ? $"WBFonts is still working: {doing}\n\nYou can install {version} when that is done."
            : $"WBFonts will close, install {version} and reopen. Fonts you have activated stay active.\n\nWindows will ask for permission.";
        now.IsEnabled = work() is null;
        Say("Update ready", "The update is ready", Text(), null, Quiet("Later"), now);
        _watch.Tick += Watch;
        _watch.Start();
        void Watch(object? sender, EventArgs e)
        {
            if (!_buttons.Children.Contains(now)) { _watch.Tick -= Watch; return; } // it says something else now
            now.IsEnabled = work() is null;
            _text.Text = Text();
            AutomationProperties.SetHelpText(this, _text.Text);
        }
    }

    public void ShowProblem(string title, string heading, string why) => Say(title, heading, why, null, Quiet("Close"));

    /// <param name="progress">How far something has come, from 0 to 1; NaN when that isn't known, null when nothing is going on.</param>
    private void Say(string title, string heading, string text, double? progress, params Button?[] buttons)
    {
        _progress.Visibility = progress is null ? Visibility.Collapsed : Visibility.Visible;
        _progress.IsIndeterminate = progress is double.NaN;
        _progress.Value = progress is double part and not double.NaN ? part : 0;
        AutomationProperties.SetName(_progress, heading);
        _scroller.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _downloading = null;
        _watch.Stop();
        Title = title;
        _heading.Text = heading;
        _text.Text = text;
        AutomationProperties.SetHelpText(this, text);
        _buttons.Children.Clear();
        foreach (var button in buttons.OfType<Button>())
        {
            if (_buttons.Children.Count > 0) button.Margin = new Thickness(button.IsCancel ? 8 : 12, 0, 0, 0);
            _buttons.Children.Add(button);
        }
        if (!IsLoaded) return;
        FocusMainButton();
        UIElementAutomationPeer.CreatePeerForElement(_heading)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void FocusMainButton() => Dispatcher.InvokeAsync(() => (_buttons.Children.OfType<Button>().FirstOrDefault(b => b.IsDefault) ?? _buttons.Children.OfType<Button>().FirstOrDefault(b => b.IsCancel))?.Focus(), DispatcherPriority.Input);

    /// <summary>The button that puts it off or closes the window. Esc does the same.</summary>
    private Button Quiet(string text)
    {
        var button = new Button { Content = text, IsCancel = true };
        button.Click += (_, _) => Close();
        return button;
    }

    private static Button Accent(string text, Action action, bool onEnter = true)
    {
        var button = new Button { Content = text, IsDefault = onEnter, Style = (Style)Application.Current.FindResource("PrimaryButton") };
        button.Click += (_, _) => action();
        return button;
    }

    private Button? ReleaseNotes(AvailableUpdate? release)
    {
        // Only ever open the release page on github.com, whatever the reply said.
        if (release is null || !Uri.TryCreate(release.ReleaseUrl, UriKind.Absolute, out var page) || page.Scheme != Uri.UriSchemeHttps
            || !page.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) return null;
        var button = new Button { Content = "Release notes", ToolTip = "Open the release notes in your browser" };
        string text = "";
        button.Click += (_, _) =>
        {
            if (text.Length == 0) text = _text.Text;
            try { Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception ex) { _text.Text = $"{text}\n\nCould not open the release notes: {ex.Message}"; }
        };
        return button;
    }

    private void ColorTitleBar()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        int dark = Theme.IsDark ? 1 : 0;
        try { DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)); } // DWMWA_USE_IMMERSIVE_DARK_MODE
        catch (DllNotFoundException) { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
