using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;

namespace WBFonts.App;

/// <summary>
/// Small modal prompts in the same glass style as the rest of the app, built in code so they need no
/// XAML files of their own. <see cref="Msg"/> stands in for the plain Windows message box.
/// </summary>
public static class Dialogs
{
    /// <summary>A themed dialog shell: a caption row with the title and a close button, then the body.</summary>
    private static Window Shell(Window? owner, string title, UIElement body)
    {
        var close = new Button
        {
            Style = (Style)Application.Current.FindResource("CloseCaptionButton"), VerticalAlignment = VerticalAlignment.Top,
            Content = new Path { Data = Geometry.Parse("M0,0 L10,10 M10,0 L0,10"), StrokeThickness = 1 },
        };
        ((Path)close.Content).SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground") { Source = close });
        System.Windows.Automation.AutomationProperties.SetName(close, "Close");
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        DockPanel.SetDock(close, Dock.Right);
        var caption = new DockPanel { Height = 52 };
        caption.Children.Add(close);
        caption.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(22, 0, 0, 0) });

        var root = new DockPanel();
        root.SetResourceReference(Panel.BackgroundProperty, "MenuBrush");
        DockPanel.SetDock(caption, Dock.Top);
        root.Children.Add(caption);
        root.Children.Add(body);

        var dialog = new Window
        {
            Title = title, Content = root, Style = (Style)Application.Current.FindResource("ThemedWindow"),
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = owner is { IsVisible: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        WindowFrame.Attach(dialog, root, null, null, close, 52);
        return dialog;
    }

    private static Button MakeButton(string text, bool primary) => new()
    {
        Content = text, MinWidth = 88, Margin = new Thickness(8, 0, 0, 0),
        Style = primary ? (Style)Application.Current.FindResource("PrimaryButton") : (Style)Application.Current.FindResource(typeof(Button)),
    };

    private static TextBlock Message(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 500, MinWidth = 300, LineHeight = 19 };
        return block;
    }

    /// <summary>
    /// Tells the user what a check for updates found. With <paramref name="newer"/> it offers the download and
    /// returns true when they accept; otherwise it reports that WBFonts is up to date.
    /// </summary>
    public static bool Update(Window owner, WBFonts.Core.Updates.AvailableUpdate? release, bool newer)
    {
        string current = WBFonts.Core.Updates.UpdateService.CurrentVersion;
        string size = release is { Size: > 0 } ? $" ({release.Size / 1048576.0:N0} MB)" : "";
        string text = newer
            ? $"WBFonts {release!.Version} is available. You have {current}." + Environment.NewLine + Environment.NewLine +
              $"Download the installer{size} while you keep working. WBFonts will ask before closing to install it and reopen."
            : $"You have WBFonts {current}, the latest release.";
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var dialog = Shell(owner, newer ? "A new version is available" : "WBFonts is up to date", new StackPanel { Margin = new Thickness(22, 2, 22, 20), Children = { Message(text), buttons } });
        // Only ever open the release page on github.com, whatever the reply said.
        if (release is not null && Uri.TryCreate(release.ReleaseUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            var notes = MakeButton("Release notes", false);
            notes.ToolTip = "Open the release notes in your browser";
            notes.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
                catch (System.ComponentModel.Win32Exception) { }
            };
            buttons.Children.Add(notes);
        }
        var later = MakeButton(newer ? "Later" : "Close", false);
        later.IsCancel = true;
        buttons.Children.Add(later);
        if (newer)
        {
            var download = MakeButton("Download and install", true);
            download.IsDefault = true;
            download.Click += (_, _) => dialog.DialogResult = true;
            buttons.Children.Add(download);
        }
        return dialog.ShowDialog() == true;
    }

    /// <summary>Asks for one line of text. Returns null when cancelled or left empty.</summary>
    public static string? Ask(Window owner, string title, string prompt, string initial = "")
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 10, 0, 0), MinWidth = 340 };
        var ok = MakeButton("OK", true);
        ok.IsDefault = true;
        var cancel = MakeButton("Cancel", false);
        cancel.IsCancel = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0), Children = { cancel, ok } };
        var dialog = Shell(owner, title, new StackPanel { Margin = new Thickness(22, 2, 22, 20), Children = { Message(prompt), box, buttons } });
        ok.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (dialog.ShowDialog() != true) return null;
        string value = box.Text.Trim();
        return value.Length == 0 ? null : value;
    }

    /// <summary>Offers named choices as buttons, the first one primary. Returns the index chosen, or -1 when cancelled.</summary>
    public static int Choose(Window? owner, string title, string message, params string[] choices) => Choose(owner, title, message, true, choices);

    internal static int Choose(Window? owner, string title, string message, bool withCancel, params string[] choices) =>
        Choose(owner, title, message, withCancel, choices.Length - 1, choices);

    /// <summary>Without a Cancel button, Esc picks <paramref name="escapeChoice"/>.</summary>
    internal static int Choose(Window? owner, string title, string message, bool withCancel, int escapeChoice, params string[] choices)
    {
        int result = -1;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var dialog = Shell(owner, title, new StackPanel { Margin = new Thickness(22, 2, 22, 20), Children = { Message(message), buttons } });
        if (withCancel)
        {
            var cancel = MakeButton("Cancel", false);
            cancel.IsCancel = true;
            buttons.Children.Add(cancel);
        }
        for (int i = choices.Length - 1; i >= 0; i--) // the primary choice sits at the right-hand end
        {
            int index = i;
            var b = MakeButton(choices[i], i == 0);
            b.IsDefault = i == 0;
            if (!withCancel && i == escapeChoice) b.IsCancel = true;
            b.Click += (_, _) => { result = index; dialog.DialogResult = true; };
            buttons.Children.Add(b);
        }
        dialog.ShowDialog();
        return result;
    }
}

/// <summary>A themed stand-in for <see cref="MessageBox"/> with the same call shape.</summary>
public static class Msg
{
    public static MessageBoxResult Show(Window? owner, string text, string title, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
    {
        if (buttons == MessageBoxButton.OKCancel)
            return Dialogs.Choose(owner, title, text, true, "OK") == 0 ? MessageBoxResult.OK : MessageBoxResult.Cancel;
        Dialogs.Choose(owner, title, text, false, "OK");
        return MessageBoxResult.OK;
    }
}
