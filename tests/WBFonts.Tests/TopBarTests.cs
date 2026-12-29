using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WBFonts.App;

namespace WBFonts.Tests;

/// <summary>The two-row top bar: icon, name, open library database, font counts, gear and window buttons, with the menus below.</summary>
[Collection("ui")]
public sealed class TopBarTests(Ui ui)
{
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out long point);
    private const int HtClient = 1, HtCaption = 2, HtMaxButton = 9;

    private void WithWindow(Action<MainWindow, Grid> check) => ui.Run(() =>
    {
        using var test = new TestEngine();
        test.Engine.EnsureDefaultLibrary();
        var window = new MainWindow(test.Engine);
        window.Show();
        Ui.Settle();
        try { check(window, Ui.Named<Grid>(window, "Root")); }
        finally { window.CloseForExit(); }
    });

    private static Rect Place(FrameworkElement element, UIElement root) => new(element.TranslatePoint(default, root), element.RenderSize);

    private static int Hit(Window window, UIElement root, double x, double y)
    {
        var p = root.PointToScreen(new Point(x, y));
        return SendMessage(new WindowInteropHelper(window).Handle, 0x84, 0, (IntPtr)(((int)p.Y << 16) | ((int)p.X & 0xFFFF))).ToInt32();
    }

    private static List<MenuItem> Menus(Window window) => Ui.Named<Menu>(window, "MenuBar").Items.OfType<MenuItem>().ToList();

    // Sizes allow for rounding to whole pixels at display scales such as 125%.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Both_rows_fit(bool smallest, bool crowded) => WithWindow((window, root) =>
    {
        window.Width = smallest ? window.MinWidth : 1400; window.Height = smallest ? window.MinHeight : 840;
        var name = Ui.Named<TextBlock>(window, "CatalogueText");
        if (crowded)
        {
            name.Text = "— " + new string('W', 300);
            Ui.Named<TextBlock>(window, "CountsText").Text = "888,888 fonts · 888,888 families · ";
            Ui.Named<TextBlock>(window, "ActiveCountText").Text = "888,888 active";
            Ui.Named<TextBlock>(window, "UpdateButtonText").Text = "Downloading update… 100%";
            Ui.Named<Button>(window, "UpdateButton").Visibility = Visibility.Visible;
        }
        Ui.Settle();
        Assert.Equal(40, root.RowDefinitions[0].ActualHeight, 0.6);
        Assert.Equal(32, root.RowDefinitions[1].ActualHeight, 0.6);
        var parts = new[] { "AppIcon", "Wordmark", "CatalogueText", "CountsPanel", "UpdateButton", "PreferencesButton", "MinimizeButton", "MaximizeButton", "CloseButton" }
            .Select(n => Ui.Named<FrameworkElement>(window, n)).Where(e => e.IsVisible).ToList();
        for (int i = 1; i < parts.Count; i++)
            Assert.True(Place(parts[i], root).Left >= Place(parts[i - 1], root).Right - 0.01, $"{parts[i].Name} overlaps {parts[i - 1].Name}");
        Assert.All(parts, p => Assert.InRange(Place(p, root).Bottom, 1, 40.6));
        Assert.True(name.ActualWidth >= 80, $"Only {name.ActualWidth} left for the library's name");
        var gear = Place(Ui.Named<Button>(window, "PreferencesButton"), root);
        Assert.Equal(36, gear.Width, 0.6);
        Assert.Equal(32, gear.Height, 0.6);
        Assert.Equal(6, Place(Ui.Named<Button>(window, "MinimizeButton"), root).Left - gear.Right, 0.7);
        Assert.Equal(root.ActualWidth, Place(Ui.Named<Button>(window, "CloseButton"), root).Right, 0.6);
        var menus = Menus(window).Select(m => Place(m, root)).ToList();
        Assert.Equal(10, menus[0].Left, 0.6);
        Assert.All(menus, m => { Assert.Equal(26, m.Height, 0.6); Assert.InRange(m.Top, 40, 66.6); Assert.True(m.Right < root.ActualWidth); });
        for (int i = 1; i < menus.Count; i++) Assert.Equal(2, menus[i].Left - menus[i - 1].Right, 0.7);
    });

    [Fact]
    public void No_text_in_the_bar_is_cut_by_rounding() => WithWindow((window, _) =>
    {
        Rect Bounds(FrameworkElement part, Visual around) => part == around ? new Rect(part.RenderSize) : part.TransformToAncestor(around).TransformBounds(new Rect(part.RenderSize));
        // Whether a label's width rounds up or down depends on the label, so many are tried as well as the real ones.
        foreach (string label in new[] { "" }.Concat(Enumerable.Range(1, 40).Select(n => new string('i', n) + "e")))
        {
            if (label != "") Menus(window)[0].Header = label;
            Ui.Settle();
            foreach (string row in new[] { "TitleBar", "MenuBar" })
                foreach (var text in Ui.All<TextBlock>(Ui.Named<FrameworkElement>(window, row)))
                    for (FrameworkElement? around = text; around is not null && around.Name != row; around = VisualTreeHelper.GetParent(around) as FrameworkElement)
                        if (LayoutInformation.GetLayoutClip(around) is { } clip)
                            Assert.True(clip.Bounds.Right >= Bounds(text, around).Right - 0.01, $"\"{label}\": {around} cuts \"{text.Text}\" at {clip.Bounds.Right}");
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_first_row_drags_and_the_second_does_not(bool maximized) => WithWindow((window, root) =>
    {
        // Set either way, because the window opens as an earlier test left it.
        window.WindowState = maximized ? WindowState.Maximized : WindowState.Normal;
        Ui.Settle();
        foreach (string name in new[] { "AppIcon", "Wordmark", "CatalogueText", "CountsPanel" })
        {
            var place = Place(Ui.Named<FrameworkElement>(window, name), root);
            Assert.Equal(HtCaption, Hit(window, root, place.Left + place.Width / 2, place.Top + place.Height / 2));
        }
        double x = root.ActualWidth / 2;
        Assert.Equal(HtCaption, Hit(window, root, x, 38));
        Assert.Equal(HtClient, Hit(window, root, x, 42));
        Assert.Equal(HtClient, Hit(window, root, x, 60));
        foreach (var button in new FrameworkElement[] { Ui.Named<Button>(window, "PreferencesButton"), Ui.Named<Button>(window, "MinimizeButton"), Ui.Named<Button>(window, "CloseButton"), Menus(window)[0] })
        {
            var place = Place(button, root);
            Assert.Equal(HtClient, Hit(window, root, place.Left + place.Width / 2, place.Top + place.Height / 2));
        }
        // Windows shows its snap layouts over this one.
        var maximize = Ui.Named<Button>(window, "MaximizeButton");
        var over = Place(maximize, root);
        Assert.Equal(HtMaxButton, Hit(window, root, over.Left + over.Width / 2, over.Top + over.Height / 2));
        Assert.Equal(maximized ? ("\uE923", "Restore down") : ("\uE922", "Maximize"), ((string)maximize.Content, AutomationProperties.GetName(maximize)));
    });

    [Fact]
    public void Double_click_maximizes_and_right_click_opens_the_system_menu() => WithWindow((window, root) =>
    {
        window.WindowState = WindowState.Normal;
        Ui.Settle();
        var handle = new WindowInteropHelper(window).Handle;
        var name = Place(Ui.Named<TextBlock>(window, "CatalogueText"), root);
        IntPtr At() { var p = root.PointToScreen(new Point(name.Left + 10, 20)); return (IntPtr)(((int)p.Y << 16) | ((int)p.X & 0xFFFF)); }
        SendMessage(handle, 0xA3, HtCaption, At()); // WM_NCLBUTTONDBLCLK
        Ui.Settle();
        Assert.Equal(WindowState.Maximized, window.WindowState);
        SendMessage(handle, 0xA3, HtCaption, At());
        Ui.Settle();
        Assert.Equal(WindowState.Normal, window.WindowState);

        bool opened = false;
        HwndSource.FromHwnd(handle)!.AddHook((IntPtr hwnd, int msg, IntPtr _, IntPtr _, ref bool _) =>
        {
            if (msg == 0x117) { opened = true; PostMessage(hwnd, 0x1F, 0, 0); } // WM_INITMENUPOPUP: close it again with WM_CANCELMODE
            return IntPtr.Zero;
        });
        SendMessage(handle, 0xA5, HtCaption, At()); // WM_NCRBUTTONUP
        Assert.True(opened);
    });

    [Fact]
    public void It_names_the_open_library_and_its_buttons() => WithWindow((window, _) =>
    {
        var name = Ui.Named<TextBlock>(window, "CatalogueText");
        Assert.StartsWith("— ", name.Text);
        Assert.Equal("WBFonts " + name.Text, window.Title);
        Assert.Equal("Library database: " + name.Text[2..], AutomationProperties.GetName(name));
        Assert.EndsWith(".db", AutomationProperties.GetHelpText(name));
        Assert.Matches(@"^\d+ fonts · \d+ families · \d+ active$", Ui.Named<TextBlock>(window, "CountsText").Text + Ui.Named<TextBlock>(window, "ActiveCountText").Text);
        var gear = Ui.Named<Button>(window, "PreferencesButton");
        Assert.Equal(("Preferences (Ctrl+,)", "Preferences"), ((string)gear.ToolTip, AutomationProperties.GetName(gear)));
        Assert.Same(MainWindow.PreferencesCommand, gear.Command);
        Assert.All(new[] { "MinimizeButton", "MaximizeButton", "CloseButton" }, n => Assert.NotEmpty(AutomationProperties.GetName(Ui.Named<Button>(window, n))));
        Assert.Equal("WBFonts", string.Concat(Words(window).Select(w => w.Text)));
    });

    [Fact]
    public void Resting_on_the_library_name_shows_its_file() => WithWindow((window, root) =>
    {
        var name = Ui.Named<TextBlock>(window, "CatalogueText");
        var place = Place(name, root);
        void Move(int hit, double x, double y)
        {
            var p = root.PointToScreen(new Point(x, y));
            SendMessage(new WindowInteropHelper(window).Handle, 0xA0, hit, (IntPtr)(((int)p.Y << 16) | ((int)p.X & 0xFFFF)));
        }
        string? Tip() => PresentationSource.CurrentSources.OfType<HwndSource>().Where(s => s.RootVisual is not null).SelectMany(s => Ui.All<ToolTip>(s.RootVisual)).FirstOrDefault(t => t.IsOpen)?.Content as string;
        void Rest(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        // The real pointer is somewhere else, so this only works where there is none to ask about: on a desktop that isn't shown.
        if (GetCursorPos(out _)) return;
        Move(HtCaption, place.Left + 10, 20);
        Assert.Null(Tip());
        Rest(700);
        Assert.Equal(AutomationProperties.GetHelpText(name), Tip());
        Move(HtCaption, root.ActualWidth / 2, 5);
        Rest(100);
        Assert.Null(Tip());
    });

    [Fact]
    public void The_gear_and_menus_show_the_focus_ring() => WithWindow((window, _) =>
    {
        var ring = Application.Current.FindResource("FocusRing");
        var gear = Ui.Named<Button>(window, "PreferencesButton");
        Assert.True(gear.Focusable && gear.IsTabStop);
        Assert.Same(ring, gear.FocusVisualStyle);
        Assert.Equal(["_File", "_Edit", "_View", "_Library", "_Tools", "_Help"], Menus(window).Select(m => (string)m.Header));
        Assert.All(Menus(window), m => Assert.Same(ring, m.FocusVisualStyle));
        Assert.True(Ui.Named<Menu>(window, "MenuBar").IsMainMenu); // Alt and F10 go to it
    });

    [Fact]
    public void The_name_reads_with_every_accent_in_both_themes() => WithWindow((window, _) =>
    {
        var chip = ((SolidColorBrush)Ui.Named<Border>(window, "Wordmark").Background).Color;
        foreach (string mode in new[] { "Dark", "Light" })
            foreach (var tint in Theme.Tints)
            {
                Theme.Apply(mode, tint.Name);
                Ui.Settle();
                byte Mix(byte over, byte under) => (byte)(over * chip.A / 255d + under * (1 - chip.A / 255d));
                var behind = Color.FromRgb(Mix(chip.R, Theme.Base.R), Mix(chip.G, Theme.Base.G), Mix(chip.B, Theme.Base.B));
                Assert.Equal(tint.Dark, ((SolidColorBrush)Words(window)[1].Foreground).Color);
                Assert.All(Words(window), w => Assert.True(Contrast(((SolidColorBrush)w.Foreground).Color, behind) >= 3, $"\"{w.Text}\" is hard to read: {mode}, {tint.Name}"));
                Assert.True(Contrast(((SolidColorBrush)Ui.Named<TextBlock>(window, "CatalogueText").Foreground).Color, Theme.Base) >= 4.5);
            }
    });

    private static List<Run> Words(Window window) => ((TextBlock)Ui.Named<Border>(window, "Wordmark").Child).Inlines.OfType<Run>().Where(r => r.Text.Trim().Length > 0).ToList();

    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte value) { var c = value / 255d; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
