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
    /// <summary>
    /// Asks how to correct fonts: family, style, weight, width, slope, foundry and classification. A field whose fonts differ
    /// starts empty and is left alone unless something is typed or chosen. Returns null when cancelled or nothing changed.
    /// </summary>
    public static (WBFonts.Core.Fonts.FontEdit Edit, WBFonts.Core.Library.FixOptions Options)? CorrectFonts(Window owner,
        IReadOnlyList<WBFonts.Core.Data.FaceRow> faces, IEnumerable<string> families, IEnumerable<string> classifications, IEnumerable<string> foundries)
    {
        static string? Common<T>(IEnumerable<T> values, Func<T, string> text)
        {
            var distinct = values.Select(text).Distinct(StringComparer.Ordinal).ToList();
            return distinct.Count == 1 ? distinct[0] : null;
        }
        const string Several = "(several)";
        var grid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        int row = 0;
        void AddRow(string label, FrameworkElement editor, string? hint)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 9, 0, 8) };
            Grid.SetRow(l, row);
            grid.Children.Add(l);
            var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            stack.Children.Add(editor);
            if (hint is not null)
            {
                var h = new TextBlock { Text = hint, FontSize = 11, Margin = new Thickness(2, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
                h.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                stack.Children.Add(h);
            }
            Grid.SetRow(stack, row);
            Grid.SetColumn(stack, 1);
            grid.Children.Add(stack);
            row++;
        }
        ComboBox Editable(IEnumerable<string> items, string? initial)
        {
            var box = new ComboBox { Style = (Style)Application.Current.FindResource("EditableComboBox"), IsTextSearchEnabled = true };
            foreach (string i in items.Where(i => i.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(i => i, StringComparer.OrdinalIgnoreCase)) box.Items.Add(i);
            box.Text = initial ?? "";
            return box;
        }
        string? Hint(string? common) => common is null ? Several + ": leave empty to keep each font's own" : null;

        string? family = Common(faces, f => f.Family), style = Common(faces, f => f.Style), foundry = Common(faces, f => f.Foundry),
            classification = Common(faces, f => f.Classification);
        int? weight = Common(faces, f => f.Weight.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { } w ? int.Parse(w, System.Globalization.CultureInfo.InvariantCulture) : null;
        int? width = Common(faces, f => f.Width.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { } wd ? int.Parse(wd, System.Globalization.CultureInfo.InvariantCulture) : null;
        bool? italic = Common(faces, f => f.IsItalic ? "1" : "0") is { } it ? it == "1" : null;

        var familyBox = Editable(families, family);
        var styleBox = new TextBox { Text = style ?? "" };
        string WeightText(int v) => WBFonts.Core.Library.FaceFixes.Weights.FirstOrDefault(x => x.Value == v) is { Name: { } n } ? $"{v} {n}" : v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var weightBox = Editable(Array.Empty<string>(), weight is int wv ? WeightText(wv) : null);
        foreach (var (v, _) in WBFonts.Core.Library.FaceFixes.Weights) weightBox.Items.Add(WeightText(v));
        weightBox.Text = weight is int wv2 ? WeightText(wv2) : "";
        var widthBox = new ComboBox { Style = (Style)Application.Current.FindResource("EditableComboBox"), IsReadOnly = true };
        foreach (var (v, _) in WBFonts.Core.Library.FaceFixes.Widths) widthBox.Items.Add(WBFonts.Core.Library.FaceFixes.WidthLabel(v));
        widthBox.SelectedIndex = width is int wi && wi is >= 1 and <= 9 ? wi - 1 : -1;
        var slopeBox = new ComboBox { Style = (Style)Application.Current.FindResource("EditableComboBox"), IsReadOnly = true, Items = { "Upright", "Italic" }, SelectedIndex = italic is bool b ? (b ? 1 : 0) : -1 };
        var foundryBox = Editable(foundries, foundry);
        var classBox = Editable(classifications, classification);

        AddRow("Family", familyBox, Hint(family));
        AddRow("Style", styleBox, Hint(style) ?? "The typographic style, such as Light Italic or Bold Condensed");
        AddRow("Weight", weightBox, Hint(weight?.ToString()));
        AddRow("Width", widthBox, Hint(width?.ToString()));
        AddRow("Slope", slopeBox, Hint(italic?.ToString()));
        AddRow("Foundry", foundryBox, Hint(foundry));
        AddRow("Classification", classBox, Hint(classification) ?? "Also recorded in the font's classification fields");

        CheckBox Check(string text, bool on, string? tip = null) => new() { Content = text, IsChecked = on, Margin = new Thickness(0, 6, 0, 0), ToolTip = tip };
        var fromFamily = Check("Take style names from the old family name (Badhouse Light → Light)", true,
            "When fonts move into a family whose name their own starts with, the rest of their old family name becomes their style");
        var move = Check("Move and rename the files to match", true,
            "Fonts in the vault move to their new family's folder. Fonts kept in place move to a folder named after the new family when their folder was named after the old one, and are renamed when their file was named after the font.");
        var ps = Check("Also change the PostScript name", false,
            "Documents find fonts by their PostScript name. WBFonts will still find the font for documents that use the old name, but apps will ask to replace it.");
        if (faces.All(f => f.Format == WBFonts.Core.Fonts.FontFormat.OpenTypePS)) { ps.IsEnabled = false; ps.ToolTip = "An OpenType PS font's outlines carry its PostScript name too, so it can't be changed here."; }

        var note = new TextBlock
        {
            Text = faces.Count == 1
                ? "The change is written into the font file. WBFonts keeps the original, so you can put it back."
                : $"The changes are written into the {faces.Count:N0} font files. WBFonts keeps each original, so you can put them back.",
            TextWrapping = TextWrapping.Wrap, MaxWidth = 440,
        };
        var psWarn = new TextBlock { Text = "Documents made with the old PostScript name will ask to replace the font.", FontSize = 11, Margin = new Thickness(22, 2, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 420, Visibility = Visibility.Collapsed };
        psWarn.SetResourceReference(TextBlock.ForegroundProperty, "CautionBrush");
        ps.Checked += (_, _) => psWarn.Visibility = Visibility.Visible;
        ps.Unchecked += (_, _) => psWarn.Visibility = Visibility.Collapsed;

        var ok = MakeButton("Continue", true);
        ok.IsDefault = true;
        var cancel = MakeButton("Cancel", false);
        cancel.IsCancel = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0), Children = { cancel, ok } };
        string title = faces.Count == 1 ? "Correct font details" : $"Correct details of {faces.Count:N0} fonts";
        var dialog = Shell(owner, title, new StackPanel { Margin = new Thickness(22, 2, 22, 20), Children = { note, grid, fromFamily, move, ps, psWarn, buttons } });
        ok.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => familyBox.Focus();
        if (dialog.ShowDialog() != true) return null;

        string? Changed(string text, string? initial)
        {
            text = text.Trim();
            return text.Length == 0 || text == initial ? null : text;
        }
        int? newWeight = null;
        if (Changed(weightBox.Text, weight is int wv3 ? WeightText(wv3) : null) is { } wt)
        {
            var digits = new string(wt.TakeWhile(char.IsDigit).ToArray());
            if (int.TryParse(digits, out int parsed) && parsed is >= 1 and <= 1000) newWeight = parsed;
            else if (WBFonts.Core.Library.FaceFixes.SuggestWeight(wt) is int named) newWeight = named;
        }
        var edit = new WBFonts.Core.Fonts.FontEdit
        {
            Family = Changed(familyBox.Text, family),
            Style = Changed(styleBox.Text, style),
            Weight = newWeight,
            Width = widthBox.SelectedIndex >= 0 && widthBox.SelectedIndex + 1 != width ? widthBox.SelectedIndex + 1 : null,
            Italic = slopeBox.SelectedIndex >= 0 && (slopeBox.SelectedIndex == 1) != italic ? slopeBox.SelectedIndex == 1 : null,
            Foundry = Changed(foundryBox.Text, foundry),
            Classification = Changed(classBox.Text, classification),
            ChangePostScriptName = ps.IsChecked == true,
        };
        if (edit.IsEmpty && !edit.ChangePostScriptName) return null;
        return (edit, new WBFonts.Core.Library.FixOptions { MoveFiles = move.IsChecked == true, StylesFromOldFamily = fromFamily.IsChecked == true });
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
