using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WBFonts.App;
using WBFonts.Core.Library;

namespace WBFonts.Tests;

internal static class SafeDataFolder
{
    /// <summary>Nothing in this test run can reach the real library: the default data folder is a throw-away one.</summary>
    [ModuleInitializer]
    internal static void Use() =>
        Environment.SetEnvironmentVariable("WBFONTS_DATA", Path.Combine(Path.GetTempPath(), "wbfonts-tests", "data-" + Guid.NewGuid().ToString("N")));
}

/// <summary>One thread with the app's styles on it, on a desktop nobody sees, for tests that open its windows. The app itself never starts.</summary>
public sealed class Ui : IDisposable
{
    private readonly Dispatcher _dispatcher;

    public Ui()
    {
        Assert.True(App.App.Hosted, "The app must not be able to start in a test run.");
        var ready = new TaskCompletionSource<Dispatcher>();
        HiddenDesktop.Start(() =>
        {
            try
            {
                var app = new App.App();
                app.InitializeComponent();
                Theme.Apply("Dark", "Butter");
                ready.SetResult(Dispatcher.CurrentDispatcher);
            }
            catch (Exception ex) { ready.SetException(ex); return; }
            Dispatcher.Run();
        }).ContinueWith(ended => ready.TrySetException(ended.Exception!.InnerExceptions), TaskContinuationOptions.OnlyOnFaulted);
        _dispatcher = ready.Task.GetAwaiter().GetResult();
    }

    public void Run(Action test)
    {
        ExceptionDispatchInfo? failure = null;
        _dispatcher.Invoke(() =>
        {
            Theme.Apply("Dark", "Butter");
            try { test(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            foreach (Window window in Application.Current.Windows.OfType<Window>().ToList()) window.Close();
        });
        failure?.Throw();
    }

    /// <summary>Shows a dialog and runs <paramref name="act"/> once it is up; the dialog is closed if that leaves it open.</summary>
    public static void During(Func<object?> showDialog, Action<Window> act)
    {
        Exception? failure = null;
        var before = Application.Current.Windows.OfType<Window>().Where(w => w.IsVisible).ToList();
        int waits = 0;
        void Act()
        {
            var window = Application.Current.Windows.OfType<Window>().LastOrDefault(w => w.IsVisible && !before.Contains(w));
            if (window is null)
            {
                // Opening it can run other work first; look again once that is done.
                if (++waits < 1000) Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Act);
                else failure = new InvalidOperationException("No dialog opened.");
                return;
            }
            try { act(window); }
            catch (Exception ex) { failure = ex; }
            if (window.IsVisible) window.Close();
        }
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Act);
        showDialog();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    public static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    public static void Press(Window window, Key key)
    {
        var target = Keyboard.FocusedElement as UIElement ?? window;
        var source = PresentationSource.FromVisual(window)!;
        foreach (var routed in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent })
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = routed };
            if (routed == Keyboard.PreviewKeyDownEvent) target.RaiseEvent(args);
            else InputManager.Current.ProcessInput(args);
        }
        Settle();
    }

    public static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    public static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var deeper in All<T>(child)) yield return deeper;
        }
    }

    public static T Named<T>(FrameworkElement root, string name) where T : class => (T)root.FindName(name)!;

    public void Dispose() => _dispatcher.InvokeShutdown();
}

[CollectionDefinition("ui")]
public sealed class UiCollection : ICollectionFixture<Ui>;

[Collection("ui")]
public sealed class PreferencesTests(Ui ui)
{
    /// <summary>A library, and a Preferences window on it that records what it would have done to Windows.</summary>
    private sealed class Setup : IDisposable
    {
        public readonly TestEngine Test = new();
        public readonly List<bool> AutoStart = new(), Sharing = new();
        public readonly PreferencesWindow Window;

        public Setup()
        {
            var db = Test.Engine.Database;
            db.SetSetting(PreferencesWindow.ThemeKey, "Dark");
            db.SetSetting(PreferencesWindow.AccentKey, "Butter");
            Window = new PreferencesWindow(db, Test.Engine.VaultFolder, _ => Task.FromResult<string?>(null), Test.Engine.GooglePreviews, () => { },
                Test.Engine.Sharing, on => { Sharing.Add(on); Test.Engine.Sharing.Enabled = on; }, null, startsAtSignIn: false, setStartsAtSignIn: AutoStart.Add);
        }

        public Dictionary<string, string> Saved() => new(Test.Engine.Database.GetSettings());

        /// <summary>Changes every setting on every page.</summary>
        public void ChangeEverything()
        {
            Ui.Named<RadioButton>(Window, "ThemeLight").IsChecked = true;
            Ui.Named<StackPanel>(Window, "TintPicks").Children.OfType<RadioButton>().Single(r => ((Theme.Tint)r.Tag).Name == "Sky").IsChecked = true;
            foreach (string name in new[] { "SharingBox", "AutoStartBox", "CopyBox", "SearchFolderBox" })
            {
                var box = Ui.Named<CheckBox>(Window, name);
                box.IsChecked = box.IsChecked != true;
                Ui.Click(box);
            }
        }

        public void Dispose() => Test.Dispose();
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("escape")]
    [InlineData("close")]
    public void Leaving_without_OK_puts_everything_back(string how) => ui.Run(() =>
    {
        using var s = new Setup();
        var before = s.Saved();
        Ui.During(() => s.Window.ShowDialog(), w =>
        {
            s.ChangeEverything();
            Assert.Equal(("Light", "Sky"), (Theme.Mode, Theme.CurrentTint.Name)); // shown while choosing…
            Assert.Equal(before, s.Saved());                                      // …but not saved
            if (how == "cancel") Ui.Click(Ui.Named<Button>(s.Window, "CancelButton"));
            else if (how == "escape") Ui.Press(w, Key.Escape);
            else Ui.Click(Ui.Named<Button>(s.Window, "CloseButton"));
            if (how != "cancel") Assert.False(w.IsVisible);
        });
        Assert.NotEqual(true, s.Window.DialogResult);
        Assert.Equal(before, s.Saved());
        Assert.Empty(s.AutoStart);
        Assert.Empty(s.Sharing);
        Assert.False(s.Test.Engine.Sharing.Enabled);
        Assert.Equal(("Dark", "Butter"), (Theme.Mode, Theme.CurrentTint.Name));
        Assert.True(Theme.IsDark);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OK_saves_every_setting(bool withEnter) => ui.Run(() =>
    {
        using var s = new Setup();
        Ui.During(() => s.Window.ShowDialog(), w =>
        {
            s.ChangeEverything();
            if (withEnter) Ui.Press(w, Key.Enter);
            else Ui.Click(Ui.Named<Button>(s.Window, "OkButton"));
            Assert.False(w.IsVisible);
        });
        var saved = s.Saved();
        Assert.Equal("Light", saved[PreferencesWindow.ThemeKey]);
        Assert.Equal("Sky", saved[PreferencesWindow.AccentKey]);
        Assert.Equal("false", saved[PreferencesWindow.CopyKey]);
        Assert.False(PreferencesWindow.CopiesToVault(s.Test.Engine.Database));
        Assert.Equal("false", saved[FontFolderLookup.EnabledSetting]);
        Assert.Equal([true], s.AutoStart);
        Assert.Equal([true], s.Sharing);
        Assert.Equal(("Light", "Sky"), (Theme.Mode, Theme.CurrentTint.Name));
    });

    [Fact]
    public void OK_without_changes_writes_nothing() => ui.Run(() =>
    {
        using var s = new Setup();
        var before = s.Saved();
        Ui.During(() => s.Window.ShowDialog(), _ => Ui.Click(Ui.Named<Button>(s.Window, "OkButton")));
        Assert.Equal(before, s.Saved());
        Assert.Empty(s.AutoStart);
        Assert.Empty(s.Sharing);
    });

    [Fact]
    public void Pages_are_tabs_down_the_left_side() => ui.Run(() =>
    {
        using var s = new Setup();
        Ui.During(() => s.Window.ShowDialog(), w =>
        {
            Assert.Equal("Preferences", w.Title);
            var tabs = Ui.Named<TabControl>(s.Window, "Tabs");
            var items = tabs.Items.OfType<TabItem>().ToList();
            Assert.Equal(["Appearance", "Font folder", "Fonts"], items.Select(i => (string)i.Header));
            Assert.All(items, i =>
            {
                Assert.Equal(180, i.ActualWidth, 1);
                Assert.Equal(32, i.ActualHeight, 1);
                Assert.False(string.IsNullOrEmpty((string)i.Tag));
            });
            Assert.True(items[0].IsKeyboardFocused);
            Ui.Press(w, Key.Down);
            Assert.True(items[1].IsSelected);
            Ui.Press(w, Key.Up);
            Assert.True(items[0].IsSelected);

            // Cancel then OK, at the bottom right.
            var cancel = Ui.Named<Button>(s.Window, "CancelButton");
            var ok = Ui.Named<Button>(s.Window, "OkButton");
            Point At(UIElement e) => e.TranslatePoint(default, w);
            Assert.Equal(8, At(ok).X - At(cancel).X - cancel.ActualWidth, 1);
            Assert.Equal(At(cancel).Y, At(ok).Y);
            Assert.True(ok.IsDefault && cancel.IsCancel);
            Assert.InRange(w.ActualWidth - At(ok).X - ok.ActualWidth, 20, 24);
        });
    });

    [Fact]
    public void Every_page_fits_or_scrolls_at_the_smallest_size() => ui.Run(() =>
    {
        using var s = new Setup();
        Ui.During(() => s.Window.ShowDialog(), w =>
        {
            // Set once it is open, because opening puts back the size it had last.
            w.Width = w.MinWidth;
            w.Height = w.MinHeight;
            Ui.Settle();
            Assert.Equal((w.MinWidth, w.MinHeight), (w.ActualWidth, w.ActualHeight));
            var tabs = Ui.Named<TabControl>(s.Window, "Tabs");
            foreach (TabItem item in tabs.Items)
            {
                item.IsSelected = true;
                Ui.Settle();
                var page = (ScrollViewer)item.Content;
                var body = (FrameworkElement)page.Content;
                Assert.True(body.ActualWidth <= page.ViewportWidth + 0.5, item.Header + " is cut off at the side");
                foreach (var control in Ui.All<Control>(body).Where(c => c.IsVisible && c is Button or CheckBox or RadioButton))
                {
                    double right = control.TranslatePoint(new Point(control.ActualWidth, 0), page).X;
                    Assert.True(right <= page.ViewportWidth + 0.5, $"{item.Header}: {control.Name} is cut off");
                }
            }
        });
    });

    [Fact]
    public void Sharing_says_what_OK_will_do() => ui.Run(() =>
    {
        using var s = new Setup();
        Ui.During(() => s.Window.ShowDialog(), _ =>
        {
            Ui.Named<TabItem>(s.Window, "TabFolder").IsSelected = true;
            Ui.Settle();
            var box = Ui.Named<CheckBox>(s.Window, "SharingBox");
            Assert.False(Ui.Named<DockPanel>(s.Window, "SharingStatusPanel").IsVisible);
            box.IsChecked = true;
            Ui.Click(box);
            Assert.Equal("Sharing starts when you choose OK.", Ui.Named<TextBlock>(s.Window, "SharingText").Text);
            Assert.Empty(s.Sharing);
        });
    });
}

/// <summary>
/// WBFonts does nothing at startup when something else hosts it, and must never take itself for hosted when it was really started.
/// This checks the decision itself; no test may run the real startup, which opens the real library.
/// </summary>
public sealed class StartupGuardTests
{
    [Fact]
    public void Only_WBFonts_itself_starts_up()
    {
        var wbfonts = typeof(App.App).Assembly;
        Assert.False(App.App.IsHosted(wbfonts));
        Assert.True(App.App.IsHosted(typeof(StartupGuardTests).Assembly));
        Assert.True(App.App.IsHosted(System.Reflection.Assembly.GetEntryAssembly()));
        Assert.True(App.App.IsHosted(null));
    }

    [Fact]
    public void Starting_WBFonts_exe_enters_through_the_app_class()
    {
        // The program Windows runs loads WBFonts.dll, and its entry point is in App, so the entry assembly is the one the guard compares with.
        var entry = typeof(App.App).Assembly.EntryPoint!;
        Assert.Equal(typeof(App.App), entry.DeclaringType);
        Assert.Equal("WBFonts", entry.DeclaringType!.Assembly.GetName().Name);
    }
}

[Collection("ui")]
public sealed class ToastAndDialogTests(Ui ui)
{
    [Fact]
    public void The_selected_sidebar_row_has_the_bar_and_scroll_bar_corners_show_the_panel() => ui.Run(() =>
    {
        using var test = new TestEngine();
        test.Engine.EnsureDefaultLibrary();
        var window = new MainWindow(test.Engine);
        window.Show();
        Ui.Settle();
        var rows = Ui.All<TreeViewItem>(Ui.Named<TreeView>(window, "Nav")).ToList();
        rows.First(r => !r.HasItems).IsSelected = true;
        Ui.Settle();
        var marked = rows.Where(r => ((Border)r.Template.FindName("ActiveMarker", r)).IsVisible).ToList();
        var row = Assert.Single(marked);
        Assert.True(row.IsSelected);
        var bar = (Border)row.Template.FindName("ActiveMarker", row);
        Assert.Equal((3.0, 14.0), (bar.Width, bar.Height)); // as drawn it is rounded to whole pixels
        Assert.Equal(new CornerRadius(7), ((Border)row.Template.FindName("Bd", row)).CornerRadius);
        Assert.Equal(Colors.Transparent, ((SolidColorBrush)Ui.Named<ListView>(window, "FaceList").FindResource(SystemColors.ControlBrushKey)).Color);
        window.CloseForExit();
    });

    private static (Window, ToastHost) Host()
    {
        var toasts = new ToastHost();
        var window = new Window { Content = new Grid { Children = { toasts } }, Width = 900, Height = 600, ShowActivated = false };
        window.Show();
        return (window, toasts);
    }

    [Fact]
    public void News_replaces_news_and_warnings_stay() => ui.Run(() =>
    {
        var (_, toasts) = Host();
        toasts.Show("One");
        toasts.Show("Two");
        Assert.Equal(["Two"], toasts.Texts);
        toasts.Show("Two");
        Assert.Equal(["Two"], toasts.Texts);
        toasts.Show("It failed", "Problem", warning: true);
        toasts.Show("It failed", "Problem", warning: true);
        Assert.Equal(["Two", "Problem\nIt failed"], toasts.Texts);
        toasts.Show("Three");
        Assert.Equal(["Problem\nIt failed", "Three"], toasts.Texts);
        toasts.Show("  ");
        Assert.Equal(2, toasts.Texts.Count);
        for (int i = 0; i < 5; i++) toasts.Show("Failed " + i, "Problem", warning: true);
        Assert.Equal(["Three", "Problem\nFailed 2", "Problem\nFailed 3", "Problem\nFailed 4"], toasts.Texts);
        toasts.Clear();
        Assert.Empty(toasts.Texts);
    });

    [Fact]
    public void A_toast_sits_at_the_bottom_right_and_its_button_closes_it() => ui.Run(() =>
    {
        var (window, toasts) = Host();
        toasts.Show("Added 3 fonts.");
        Ui.Settle();
        var card = (Border)toasts.Children[0];
        var root = (FrameworkElement)window.Content;
        var corner = card.TranslatePoint(new Point(card.ActualWidth, card.ActualHeight), root);
        Assert.Equal(380, card.ActualWidth, 1);
        Assert.Equal(16, root.ActualWidth - corner.X, 1);
        Assert.Equal(44, root.ActualHeight - corner.Y, 1);
        Ui.Click(Ui.All<Button>(card).Single(b => AutomationProperties.GetName(b) == "Dismiss"));
        Assert.Empty(toasts.Texts);
    });

    [Theory]
    [InlineData(5, 8)]
    [InlineData(150, 16)]
    [InlineData(2000, 30)]
    public void Longer_news_stays_longer(int length, double seconds) =>
        Assert.Equal(seconds, ToastHost.Duration(new string('x', length)).TotalSeconds, 3);

    [Fact]
    public void A_question_has_Cancel_first_and_its_main_button_last() => ui.Run(() =>
    {
        int choice = -2;
        Ui.During(() => choice = Dialogs.Choose(null, "Font conflict", "Which?", "Replace", "Keep"), w =>
        {
            var buttons = Ui.All<Button>(w).ToList();
            Assert.Equal(["Cancel", "Keep", "Replace"], buttons.Select(b => (string)b.Content));
            Assert.True(buttons[2].IsDefault);
            Assert.True(buttons[2].IsKeyboardFocused);
            Assert.All(buttons, b => Assert.Equal(32, b.ActualHeight, 1));
            Ui.Press(w, Key.Escape);
        });
        Assert.Equal(-1, choice);
        Ui.During(() => choice = Dialogs.Choose(null, "Font conflict", "Which?", "Replace", "Keep"), w => Ui.Press(w, Key.Enter));
        Assert.Equal(0, choice);
    });

    [Fact]
    public void Deleting_uses_the_red_button() => ui.Run(() =>
    {
        var red = Application.Current.FindResource("DangerButton");
        var result = MessageBoxResult.None;
        Ui.During(() => result = Msg.Show(null, "Delete it?", "Delete library", MessageBoxButton.OKCancel, MessageBoxImage.Question), w =>
        {
            Assert.Same(red, Ui.All<Button>(w).Last().Style);
            Ui.Press(w, Key.Escape);
        });
        Assert.Equal(MessageBoxResult.Cancel, result);
        Ui.During(() => result = Msg.Show(null, "Download?", "Google Fonts", MessageBoxButton.OKCancel, MessageBoxImage.Question), w =>
        {
            Assert.NotSame(red, Ui.All<Button>(w).Last().Style);
            Ui.Press(w, Key.Enter);
        });
        Assert.Equal(MessageBoxResult.OK, result);
    });

    [Fact]
    public void Preferences_opens_from_the_Edit_menu_and_with_Ctrl_comma() => ui.Run(() =>
    {
        using var test = new TestEngine();
        test.Engine.EnsureDefaultLibrary();
        var window = new MainWindow(test.Engine);
        var binding = Assert.Single(window.InputBindings.OfType<KeyBinding>(), k => k.Command == MainWindow.PreferencesCommand);
        Assert.Equal((Key.OemComma, ModifierKeys.Control), (binding.Key, binding.Modifiers));
        var edit = Descendants(window).OfType<MenuItem>().Single(m => m.Header as string == "_Edit");
        var item = edit.Items.OfType<MenuItem>().Last();
        Assert.Equal(("Pr_eferences…", "Ctrl+,"), ((string)item.Header, item.InputGestureText));
        Assert.Same(MainWindow.PreferencesCommand, item.Command);
        window.CloseForExit();
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root) =>
        LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(c => Descendants(c).Prepend(c));
}
