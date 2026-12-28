using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace WBFonts.App;

/// <summary>
/// Short news over the bottom right corner of a window, in WB Tunes' style and with its timings. Put one in the window's
/// root, above everything else, and call <see cref="Show"/>. News leaves by itself; a warning stays until it is closed.
/// </summary>
public sealed class ToastHost : StackPanel
{
    private const int MostWarnings = 3;

    private sealed class Toast(string text, bool sticky, Border card, DispatcherTimer? timer)
    {
        public string Text => text;
        public bool Sticky => sticky;
        public Border Card => card;
        public DispatcherTimer? Timer => timer;
    }

    private readonly List<Toast> _toasts = new();

    public ToastHost()
    {
        Width = 380;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(0, 0, 16, 44); // clear of the status bar
        Panel.SetZIndex(this, 100);
    }

    /// <summary>What is on show, oldest first.</summary>
    public IReadOnlyList<string> Texts => _toasts.Select(t => t.Text).ToList();

    /// <summary>
    /// Shows news. New news takes the place of older news, since the older is then out of date; warnings stack until
    /// they are closed. The same words are never up twice.
    /// </summary>
    public void Show(string text, string? title = null, bool warning = false)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        string whole = title is null ? text : title + "\n" + text;
        foreach (var old in _toasts.Where(t => t.Text == whole || !t.Sticky && !warning).ToList()) Dismiss(old);
        foreach (var old in _toasts.Where(t => t.Sticky).SkipLast(MostWarnings - 1).ToList()) if (warning) Dismiss(old);

        var card = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(14, 11, 8, 11), Margin = new Thickness(0, 8, 0, 0) };
        card.SetResourceReference(Border.BackgroundProperty, "ToastBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "ToastBorderBrush");
        card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 20, ShadowDepth = 5, Direction = 270, Opacity = 0.3 };

        DispatcherTimer? timer = warning ? null : new DispatcherTimer { Interval = Duration(whole) };
        var toast = new Toast(whole, warning, card, timer);

        var icon = new TextBlock { Text = warning ? "\uE7BA" : "\uE946", FontSize = 15, Margin = new Thickness(0, 2, 11, 0), VerticalAlignment = VerticalAlignment.Top };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "Icons");
        icon.SetResourceReference(TextBlock.ForegroundProperty, warning ? "DangerTextBrush" : "MutedBrush");

        var close = new Button { Width = 26, Height = 26, Margin = new Thickness(6, -3, 0, 0), VerticalAlignment = VerticalAlignment.Top, ToolTip = "Dismiss" };
        close.SetResourceReference(StyleProperty, "IconButton");
        var cross = new TextBlock { Text = "\uE711", FontSize = 9 };
        cross.SetResourceReference(TextBlock.FontFamilyProperty, "Icons");
        close.Content = cross;
        AutomationProperties.SetName(close, "Dismiss");
        close.Click += (_, _) => Dismiss(toast);

        var words = new StackPanel();
        if (title is not null) words.Children.Add(Line(title, FontWeights.SemiBold, "TextBrush"));
        var body = Line(text, FontWeights.Normal, title is null ? "TextBrush" : "BodyTextBrush");
        AutomationProperties.SetLiveSetting(body, warning ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        words.Children.Add(body);
        var scroller = new ScrollViewer { Content = words, MaxHeight = 170, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        card.Child = new DockPanel { Children = { icon, close, scroller } };

        _toasts.Add(toast);
        Children.Add(card);
        UIElementAutomationPeer.CreatePeerForElement(body)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

        if (timer is null) return;
        bool unseen = false;
        timer.Tick += (_, _) =>
        {
            // News waits while it is being read, and while nobody can see it: then it gets its full time once they can.
            bool seen = OnScreen();
            if (seen && !unseen && !card.IsMouseOver) { Dismiss(toast); return; }
            timer.Interval = seen && unseen ? Duration(whole) : TimeSpan.FromSeconds(4);
            unseen = !seen;
        };
        timer.Start();
    }

    /// <summary>Takes down every toast, news and warnings alike.</summary>
    public void Clear()
    {
        foreach (var toast in _toasts.ToList()) Dismiss(toast);
    }

    /// <summary>Long enough to read: six seconds and more for longer news, between 8 and 30.</summary>
    public static TimeSpan Duration(string text) => TimeSpan.FromSeconds(Math.Clamp(6 + text.Length / 15.0, 8, 30));

    private static TextBlock Line(string text, FontWeight weight, string brush)
    {
        var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 19, FontWeight = weight, Cursor = Cursors.Arrow };
        line.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return line;
    }

    /// <summary>Whether the window can be seen and used: not hidden in the notification area, minimized or behind a dialog of its own.</summary>
    private bool OnScreen() => Window.GetWindow(this) is { IsVisible: true } window && window.WindowState != WindowState.Minimized && !ComponentDispatcher.IsThreadModal;

    private void Dismiss(Toast toast)
    {
        toast.Timer?.Stop();
        _toasts.Remove(toast);
        Children.Remove(toast.Card);
    }
}
