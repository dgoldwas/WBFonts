using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WBFonts.App;
using WBFonts.Core.Updates;

namespace WBFonts.Tests;

/// <summary>
/// What WBFonts says about updates, in the window that is the same in every Warm Butter app. The updates here are made up:
/// nothing is asked of GitHub, downloaded or installed.
/// </summary>
[Collection("ui")]
public sealed class UpdateWindowTests(Ui ui)
{
    private const string Old = "2026.12.28.2", New = "2026.12.28.3";
    private static readonly string[] NewerButtons = ["Release notes", "Later", "Download and install"], ReadyButtons = ["Later", "Install now"];

    /// <summary>A main window whose updates come from tasks the test completes itself.</summary>
    private sealed class Setup : IDisposable
    {
        private readonly TestEngine _engine = new();
        public readonly MainWindow Window;
        public TaskCompletionSource<AvailableUpdate?> Check = new();
        public TaskCompletionSource<string> Download = new();
        public IProgress<double>? Progress;
        public CancellationToken CheckToken;
        public int Checks, Downloads, Exits;
        public readonly List<string> Installs = [];

        public Setup(TimeSpan patience = default)
        {
            _engine.Engine.EnsureDefaultLibrary();
            Window = new MainWindow(_engine.Engine)
            {
                Updates = new UpdateSource
                {
                    CurrentVersion = Old, Patience = patience,
                    CheckLatest = token => { Checks++; CheckToken = token; return Check.Task.WaitAsync(token); },
                    Download = (_, progress, token) => { Downloads++; Progress = progress; return Download.Task.WaitAsync(token); },
                    Install = (setup, version) => Installs.Add(setup + " " + version),
                    Exit = () => Exits++,
                },
            };
            Window.Show();
            Ui.Settle();
        }

        public void Found(string version, long size = 52 * 1048576, string page = "https://github.com/dgoldwas/WBFonts/releases/tag/v1") =>
            Check.SetResult(new AvailableUpdate(version, "WBFonts " + version, page, "Setup.exe", "https://example.invalid/asset", size, null));

        public void Menu() => Ui.Named<MenuItem>(Window, "CheckForUpdatesMenu").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        public Button Pill => Ui.Named<Button>(Window, "UpdateButton");
        public string PillText => Ui.Named<TextBlock>(Window, "UpdateButtonText").Text;
        public IReadOnlyList<string> Toasts => Ui.All<ToastHost>(Window).SelectMany(t => t.Texts).ToList();
        public string Status => Ui.Named<TextBlock>(Window, "StatusText").Text;
        public List<Window> Open => Application.Current.Windows.OfType<Window>().Where(w => w != Window && w.IsVisible).ToList();
        public void Busy(bool on) => typeof(MainWindow).GetField("_busy", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(Window, on);

        public void Dispose() { Window.CloseForExit(); _engine.Dispose(); }
    }

    private void With(Action<Setup> test) => ui.Run(() => { using var s = new Setup(); test(s); });

    /// <summary>Title, heading, text and buttons, as someone looking at the window reads them.</summary>
    private static (string Title, string Heading, string Text, string[] Buttons) Read(Window w)
    {
        Ui.Settle();
        var buttons = Ui.All<Button>(w).Where(b => b.IsVisible && b.Content is string).ToList();
        var words = Ui.All<TextBlock>(w).Where(t => t.IsVisible && t.Text.Length > 0 && !buttons.Any(b => b.IsAncestorOf(t))).ToList();
        var heading = words.MaxBy(t => t.FontSize)!;
        return (w.Title, heading.Text, string.Join("\n\n", words.Where(t => t != heading).Select(t => t.Text)).Replace("\r", ""),
            buttons.OrderBy(b => b.TranslatePoint(default, w).X).Select(b => (string)b.Content).ToArray());
    }

    private static void Shows(Window w, string title, string heading, string text, params string[] buttons)
    {
        var read = Read(w);
        Assert.Equal((title, heading, text), (read.Title, read.Heading, read.Text));
        Assert.Equal(buttons, read.Buttons);
        var accent = Application.Current.FindResource("PrimaryButton");
        foreach (var b in Ui.All<Button>(w).Where(b => b.Content is string))
            Assert.Equal((string)b.Content is "Download and install" or "Install now", b.Style == accent);
    }

    /// <summary>As <see cref="Ui.During"/>, but also fails when no window opened by the time <paramref name="open"/> has done its work.</summary>
    private static void During(Func<object?> open, Action<Window> act)
    {
        bool ran = false;
        Ui.During(() => { open(); Ui.Settle(); return null; }, w => { ran = true; act(w); });
        Assert.True(ran, "No window opened.");
    }

    private static Button Button(Window w, string text) => Ui.All<Button>(w).Single(b => b.Content as string == text);

    private static void ShowsChecking(Window w)
    {
        Shows(w, "Check for Updates", "Checking for updates…", "", "Cancel");
        Assert.True(Bar(w) is { IsIndeterminate: true });
    }

    private static ProgressBar? Bar(Window w) => Ui.All<ProgressBar>(w).SingleOrDefault(b => b.IsVisible);

    private const string NewerText = "WBFonts 2026.12.28.3 is available. You have 2026.12.28.2.\n\n" +
        "Download the installer (52 MB) while you keep working. WBFonts will ask before closing to install it and reopen.";

    private static void ShowsNewer(Window w)
    {
        Shows(w, "Update available", "A new version is available", NewerText, NewerButtons);
        Assert.Null(Bar(w));
    }

    [Fact]
    public void A_quick_check_goes_straight_to_the_result() => ui.Run(() =>
    {
        Assert.Equal(TimeSpan.FromSeconds(0.5), new UpdateSource().Patience);
        using var s = new Setup(TimeSpan.FromMinutes(5));
        s.Menu();
        s.Menu();
        Ui.Settle();
        Assert.Empty(s.Open);
        Assert.Equal(1, s.Checks);
        During(() => { s.Found(Old); return null; }, w => Assert.Equal("WBFonts is up to date", Read(w).Heading));
    });

    [Fact]
    public void Checking_then_up_to_date() => With(s =>
    {
        During(() => { s.Menu(); return null; }, w =>
        {
            Assert.Same(s.Window, w.Owner);
            ShowsChecking(w);
            s.Found(Old);
            Shows(w, "Check for Updates", "WBFonts is up to date", "You have WBFonts 2026.12.28.2.", "Release notes", "Close");
            Assert.Single(s.Open);
            Ui.Click(Button(w, "Close"));
            Assert.False(w.IsVisible);
        });
        Assert.Empty(s.Toasts);
        Assert.Equal(Visibility.Collapsed, s.Pill.Visibility);
        Assert.True(Ui.Named<MenuItem>(s.Window, "CheckForUpdatesMenu").IsEnabled);
    });

    [Fact]
    public void Checking_then_available_and_later() => With(s =>
    {
        During(() => { s.Menu(); return null; }, w =>
        {
            ShowsChecking(w);
            s.Found(New);
            ShowsNewer(w);
            Ui.Click(Button(w, "Later"));
            Assert.False(w.IsVisible);
        });
        Assert.Equal((0, Visibility.Visible, "Update available"), (s.Downloads, s.Pill.Visibility, s.PillText));
        Assert.Empty(s.Toasts);
    });

    [Fact]
    public void Text_leaves_out_what_is_not_known() => With(s =>
    {
        s.Found(New, size: 0, page: "https://example.com/notes");
        During(() => { s.Menu(); return null; }, w =>
            Shows(w, "Update available", "A new version is available", NewerText.Replace(" (52 MB)", ""), "Later", "Download and install"));
    });

    private const string Later = "\n\nTry again later, or see the releases at https://github.com/dgoldwas/WBFonts/releases.";

    public static TheoryData<int, string> Failures => new()
    {
        { 0, "GitHub couldn't be reached. Check the internet connection and try again.\n\nNo such host" },
        { 403, "GitHub is limiting how often this computer can ask. Try again in an hour, or see the releases at https://github.com/dgoldwas/WBFonts/releases." },
        { 404, "GitHub didn't find a WBFonts release. See https://github.com/dgoldwas/WBFonts/releases." },
        { -1, "GitHub has no WBFonts release with an installer." + Later },
        { -2, "Something nobody expected" + Later },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void A_failed_check_says_why(int failure, string why) => With(s =>
    {
        During(() => { s.Menu(); return null; }, w =>
        {
            if (failure == -1) s.Check.SetResult(null);
            else s.Check.SetException(failure == -2 ? new FormatException(why.Replace(Later, "")) : new HttpRequestException("No such host", null, failure == 0 ? null : (HttpStatusCode)failure));
            Shows(w, "Check for Updates", "WBFonts couldn't check for updates", why, "Close");
            Assert.Single(s.Open);
        });
        Assert.Empty(s.Toasts);
        // The next check starts afresh.
        s.Check = new();
        s.Found(Old);
        During(() => { s.Menu(); return null; }, w => Assert.Equal("WBFonts is up to date", Read(w).Heading));
    });

    [Fact]
    public void Cancel_stops_the_check() => With(s =>
    {
        During(() => { s.Menu(); return null; }, w =>
        {
            Ui.Click(Button(w, "Cancel"));
            Assert.False(w.IsVisible);
        });
        Ui.Settle();
        Assert.True(s.CheckToken.IsCancellationRequested);
        Assert.Empty(s.Open);
        Assert.Empty(s.Toasts);
        s.Check = new();
        s.Found(New);
        During(() => { s.Menu(); return null; }, ShowsNewer);
        Assert.Equal(2, s.Checks);
    });

    [Theory]
    [InlineData("checking")]
    [InlineData("current")]
    [InlineData("newer")]
    [InlineData("failed")]
    [InlineData("ready")]
    public void Escape_and_the_close_button_put_it_off(string state)
    {
        foreach (bool escape in new[] { true, false })
            With(s =>
            {
                if (state == "current") s.Found(Old);
                if (state is "newer" or "ready") s.Found(New);
                if (state == "failed") s.Check.SetException(new HttpRequestException("offline"));
                void Dismiss(Window w)
                {
                    Read(w);
                    if (escape) Ui.Press(w, Key.Escape); else w.Close(); // the title bar's close button does the same as Close
                    Assert.False(w.IsVisible);
                }
                if (state == "ready")
                {
                    During(() => { s.Menu(); return null; }, w => Ui.Click(Button(w, "Download and install")));
                    During(() => { s.Download.SetResult(@"C:\made-up\Setup.exe"); return null; }, Dismiss); // it asks by itself
                }
                else During(() => { s.Menu(); return null; }, Dismiss);
                Ui.Settle();
                Assert.Empty(s.Open);
                Assert.Empty(s.Installs);
                Assert.Equal((state == "ready" ? 1 : 0, 0), (s.Downloads, s.Exits));
            });
    }

    [Fact]
    public void A_second_check_keeps_the_one_window() => With(s =>
    {
        During(() => { s.Menu(); return null; }, w =>
        {
            s.Menu();
            Ui.Settle();
            Assert.Same(w, Assert.Single(s.Open));
            Assert.Equal(1, s.Checks);
            s.Found(New);
            ShowsNewer(w);
            s.Menu();
            Ui.Click(s.Pill);
            Ui.Settle();
            Assert.Same(w, Assert.Single(s.Open));
            Assert.Equal(1, s.Checks);
        });
    });

    [Fact]
    public void An_automatic_check_is_quiet() => With(s =>
    {
        string status = s.Status;
        void Quiet(bool pill)
        {
            _ = s.Window.CheckForUpdateQuietlyAsync();
            Ui.Settle();
            Assert.Empty(s.Open);
            Assert.Empty(s.Toasts);
            Assert.Equal(status, s.Status);
            Assert.Equal(pill, s.Pill.IsVisible);
        }
        s.Check.SetException(new HttpRequestException("offline"));
        Quiet(false);
        s.Check = new(); s.Found(Old);
        Quiet(false);
        s.Check = new(); s.Found(New);
        Quiet(true);
        During(() => { Ui.Click(s.Pill); return null; }, ShowsNewer);
        Assert.Equal(3, s.Checks); // the button shows what is already known
    });

    [Fact]
    public void Downloading_and_installing() => With(s =>
    {
        s.Found(New);
        During(() => { s.Menu(); return null; }, w => Ui.Click(Button(w, "Download and install")));
        Assert.Empty(s.Open); // it downloads while you keep working
        s.Progress!.Report(0.43);
        Ui.Settle();
        Assert.Equal(("Downloading update… 43%", false), (s.PillText.Replace("\u00A0", "").Replace(" %", "%"), s.Pill.IsEnabled));

        During(() => { s.Menu(); return null; }, w =>
        {
            Shows(w, "Update available", "Downloading the update", "22.4 MB of 52.0 MB\n\nYou can keep working.", "Cancel download", "Close");
            Assert.Equal(0.43, Bar(w)!.Value, 0.001);
            s.Progress.Report(0.5);
            Shows(w, "Update available", "Downloading the update", "26.0 MB of 52.0 MB\n\nYou can keep working.", "Cancel download", "Close");
            Assert.Equal(0.5, Bar(w)!.Value, 0.001);
            // It turns into the next question when the download ends.
            s.Download.SetResult(@"C:\made-up\Setup.exe");
            ShowsReady(w);
            Assert.Single(s.Open);
            Ui.Click(Button(w, "Later"));
        });
        Ui.Settle();
        Assert.Empty(s.Open);
        Assert.Equal(("Restart to update", true), (s.PillText, s.Pill.IsEnabled));
        Assert.Empty(s.Installs);

        During(() => { Ui.Click(s.Pill); return null; }, ShowsReady);
        During(() => { s.Menu(); return null; }, w => { ShowsReady(w); Ui.Click(Button(w, "Install now")); });
        Assert.Equal([@"C:\made-up\Setup.exe 2026.12.28.3"], s.Installs);
        Assert.Equal((1, 1, 1), (s.Checks, s.Downloads, s.Exits));
        Assert.Empty(s.Toasts);
    });

    private static void ShowsReady(Window w) => Shows(w, "Update ready", "The update is ready",
        "WBFonts will close, install 2026.12.28.3 and reopen. Fonts you have activated stay active.\n\nWindows will ask for permission.", ReadyButtons);

    [Fact]
    public void A_download_can_be_canceled() => With(s =>
    {
        s.Found(New);
        During(() => { s.Menu(); return null; }, w => Ui.Click(Button(w, "Download and install")));
        During(() => { s.Menu(); return null; }, w => Ui.Click(Button(w, "Close")));
        Assert.False(s.Pill.IsEnabled); // closing the window lets it go on
        During(() => { s.Menu(); return null; }, w => Ui.Click(Button(w, "Cancel download")));
        Ui.Settle();
        Assert.Empty(s.Open);
        Assert.Empty(s.Toasts);
        Assert.Equal(("Update available", true), (s.PillText, s.Pill.IsEnabled));
        During(() => { Ui.Click(s.Pill); return null; }, w => { ShowsNewer(w); Ui.Click(Button(w, "Download and install")); });
        Assert.Equal(2, s.Downloads);
    });

    [Fact]
    public void A_failed_download_says_why_and_can_be_tried_again() => With(s =>
    {
        s.Found(New);
        During(() => { s.Menu(); return null; }, w => Ui.Click(Button(w, "Download and install")));
        During(() => { s.Download.SetException(new System.IO.InvalidDataException("The downloaded installer is damaged.")); Ui.Settle(); return null; }, w =>
        {
            Assert.Same(s.Window, w.Owner);
            Shows(w, "Update available", "The update couldn't be downloaded", "The downloaded installer is damaged." + Later, "Close");
        });
        Assert.Empty(s.Toasts);
        Assert.Equal(("Update available", true), (s.PillText, s.Pill.IsEnabled));
        During(() => { Ui.Click(s.Pill); return null; }, ShowsNewer);
    });

    [Fact]
    public void Installing_waits_for_other_work() => With(s =>
    {
        s.Found(New);
        During(() => { s.Menu(); return null; }, w => Ui.Click(Button(w, "Download and install")));
        s.Busy(true);
        Ui.Named<TextBlock>(s.Window, "StatusText").Text = "Adding fonts…";
        During(() => { s.Download.SetResult(@"C:\made-up\Setup.exe"); return null; }, w =>
        {
            Shows(w, "Update ready", "The update is ready", "WBFonts is still working: Adding fonts…\n\nYou can install 2026.12.28.3 when that is done.", ReadyButtons);
            Assert.False(Button(w, "Install now").IsEnabled);
            s.Busy(false);
            Wait(() => Button(w, "Install now").IsEnabled);
            ShowsReady(w);
            s.Busy(true); // work that begins while the question is up
            Ui.Click(Button(w, "Install now"));
            Assert.Empty(s.Installs);
            Wait(() => !Button(w, "Install now").IsEnabled);
        });
        Assert.Empty(s.Toasts);
        Assert.Equal(0, s.Exits);
        s.Busy(false);
    });

    private static void Wait(Func<bool> done)
    {
        for (int i = 0; i < 100 && !done(); i++) { Thread.Sleep(20); Ui.Settle(); }
        Assert.True(done());
    }

    [Theory]
    [InlineData(Key.Enter)]
    [InlineData(Key.Space)]
    public void A_stray_key_never_installs_when_ready_opens_by_itself(Key key) => With(s =>
    {
        s.Found(New);
        During(() => { s.Menu(); return null; }, w => Ui.Click(Button(w, "Download and install")));
        During(() => { s.Download.SetResult(@"C:\made-up\Setup.exe"); return null; }, w =>
        {
            ShowsReady(w);
            Assert.Same(Button(w, "Later"), FocusManager.GetFocusedElement(w));
            Assert.False(Button(w, "Install now").IsDefault);
            Ui.Press(w, key);
        });
        Assert.Empty(s.Installs);
        Assert.Equal(0, s.Exits);
    });

    [Fact]
    public void An_installer_that_will_not_start_is_reported() => With(s =>
    {
        s.Window.Updates = new UpdateSource
        {
            CurrentVersion = Old, CheckLatest = s.Window.Updates.CheckLatest, Download = s.Window.Updates.Download, Exit = s.Window.Updates.Exit,
            Install = (_, _) => throw new System.IO.IOException("Access is denied."),
        };
        s.Found(New);
        During(() => { s.Menu(); return null; }, w => Ui.Click(Button(w, "Download and install")));
        During(() => { s.Download.SetResult(@"C:\made-up\Setup.exe"); Ui.Settle(); return null; }, w =>
        {
            Ui.Click(Button(w, "Install now"));
            Ui.Settle();
            var shown = s.Open.Single();
            Shows(shown, "Update ready", "The update couldn't be started", "Access is denied.\n\nRun C:\\made-up\\Setup.exe to install it yourself.", "Close");
            shown.Close();
        });
        Assert.Equal(0, s.Exits);
    });

    [Fact]
    public void It_matches_the_window_in_WB_Tunes() => With(s =>
    {
        foreach (string theme in new[] { "Dark", "Light" })
        {
            Theme.Apply(theme, "Butter");
            s.Check = new();
            During(() => { s.Menu(); return null; }, w =>
            {
                double top = w.Top + w.ActualHeight / 2;
                s.Found(New);
                Ui.Settle();
                Assert.Equal((520, ResizeMode.NoResize, WindowStyle.SingleBorderWindow, false), (w.ActualWidth, w.ResizeMode, w.WindowStyle, w.ShowInTaskbar));
                Assert.NotNull(w.Icon);
                var heading = Ui.All<TextBlock>(w).MaxBy(t => t.FontSize)!;
                Assert.Equal((21, FontWeights.SemiBold), (heading.FontSize, heading.FontWeight));
                Assert.Equal((theme == "Dark" ? "#FF222225" : "#FFFFFFFF"), ((SolidColorBrush)w.Background).Color.ToString());
                // Centered on the main window, also after it has grown for the longer text.
                Assert.Equal(s.Window.Left + s.Window.ActualWidth / 2, w.Left + w.ActualWidth / 2, 1.5);
                Assert.Equal(top, w.Top + w.ActualHeight / 2, 1.5);
                var download = Button(w, "Download and install");
                Assert.True(download.IsKeyboardFocused || FocusManager.GetFocusedElement(w) == download);
                Assert.True(download.IsDefault && Button(w, "Later").IsCancel);
                // Screen readers get the heading as a heading, and the change of state announced.
                Assert.Equal(AutomationHeadingLevel.Level1, AutomationProperties.GetHeadingLevel(heading));
                Assert.NotEqual(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(heading));
                Assert.All(Ui.All<Button>(w), b => Assert.True(b.IsTabStop));
            });
        }
    });
}
