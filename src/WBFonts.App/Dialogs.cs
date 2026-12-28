using System.Windows;
using System.Windows.Controls;

namespace WBFonts.App;

/// <summary>
/// Small modal prompts in the same glass style as the rest of the app, built in code so they need no
/// XAML files of their own. <see cref="Msg"/> stands in for the plain Windows message box.
/// </summary>
public static class Dialogs
{
    private const double CardWidth = 460;

    /// <summary>
    /// A dialog card: the title, with an icon beside it when there is one, then the message and anything else, then the buttons
    /// along the bottom right. It has no title bar, and is moved by dragging anywhere on it.
    /// </summary>
    private static Window Shell(Window? owner, string title, StackPanel buttons, MessageBoxImage image, params UIElement[] body)
    {
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        if (image is MessageBoxImage.Error or MessageBoxImage.Warning)
        {
            var icon = new TextBlock { Text = image == MessageBoxImage.Error ? "\uEA39" : "\uE7BA", FontSize = 18, Margin = new Thickness(0, 3, 11, 0), VerticalAlignment = VerticalAlignment.Top };
            icon.SetResourceReference(TextBlock.FontFamilyProperty, "Icons");
            icon.SetResourceReference(TextBlock.ForegroundProperty, image == MessageBoxImage.Error ? "DangerTextBrush" : "MutedBrush");
            heading.Children.Add(icon);
        }
        heading.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });

        var card = new StackPanel { Margin = new Thickness(24, 22, 24, 22), Children = { heading } };
        foreach (var part in body) card.Children.Add(part);
        card.Children.Add(buttons);

        // Wider only when the buttons need it.
        buttons.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = Math.Max(CardWidth, Math.Ceiling(buttons.DesiredSize.Width) + 56);
        foreach (var part in body.OfType<FrameworkElement>()) if (!double.IsNaN(part.Width)) width = Math.Max(width, part.Width + 48);
        var root = new Grid { Width = width, Children = { card } };
        root.SetResourceReference(Panel.BackgroundProperty, "DialogBrush");

        var dialog = new Window
        {
            Title = title, Content = root, Style = (Style)Application.Current.FindResource("ThemedWindow"),
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = owner is not { IsVisible: true },
            WindowStartupLocation = owner is { IsVisible: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        root.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) dialog.DragMove(); };
        WindowFrame.Attach(dialog, root, null, null, null, 0);
        return dialog;
    }

    private static StackPanel ButtonRow(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        foreach (var button in buttons) AddButton(row, button);
        return row;
    }

    private static void AddButton(StackPanel row, Button button)
    {
        if (row.Children.Count > 0) button.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(button);
    }

    private static Button MakeButton(string text, bool primary, bool danger = false) => new()
    {
        Content = text, MinWidth = 84,
        Style = (Style)Application.Current.FindResource(danger ? "DangerButton" : primary ? "PrimaryButton" : typeof(Button)),
    };

    private static ScrollViewer Message(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
        block.SetResourceReference(TextBlock.ForegroundProperty, "BodyTextBrush");
        // A long list of fonts scrolls, so the buttons always stay on the screen.
        return new ScrollViewer { Content = block, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, MaxHeight = Math.Max(200, SystemParameters.WorkArea.Height - 220) };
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
        var buttons = ButtonRow();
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
            AddButton(buttons, notes);
        }
        var later = MakeButton(newer ? "Later" : "Close", false);
        later.IsCancel = true;
        AddButton(buttons, later);
        Button? download = newer ? MakeButton("Download and install", true) : null;
        if (download is not null) { download.IsDefault = true; AddButton(buttons, download); }
        var dialog = Shell(owner, newer ? "A new version is available" : "WBFonts is up to date", buttons, MessageBoxImage.None, Message(text));
        if (download is not null) download.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => (download ?? later).Focus();
        return dialog.ShowDialog() == true;
    }

    /// <summary>Asks for one line of text. Returns null when cancelled or left empty.</summary>
    public static string? Ask(Window owner, string title, string prompt, string initial = "")
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 10, 0, 0) };
        var ok = MakeButton("OK", true);
        ok.IsDefault = true;
        var cancel = MakeButton("Cancel", false);
        cancel.IsCancel = true;
        var dialog = Shell(owner, title, ButtonRow(cancel, ok), MessageBoxImage.None, Message(prompt), box);
        ok.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (dialog.ShowDialog() != true) return null;
        string value = box.Text.Trim();
        return value.Length == 0 ? null : value;
    }

    /// <summary>Offers named choices as buttons, the first one primary. Returns the index chosen, or -1 when cancelled.</summary>
    public static int Choose(Window? owner, string title, string message, params string[] choices) =>
        Choose(owner, title, message, true, choices.Length - 1, MessageBoxImage.None, false, choices);

    /// <summary>As <see cref="Choose(Window?, string, string, string[])"/>, with a red first button: it deletes or removes something.</summary>
    public static int ChooseDanger(Window? owner, string title, string message, params string[] choices) =>
        Choose(owner, title, message, true, choices.Length - 1, MessageBoxImage.Warning, true, choices);

    internal static int Choose(Window? owner, string title, string message, bool withCancel, params string[] choices) =>
        Choose(owner, title, message, withCancel, choices.Length - 1, MessageBoxImage.None, false, choices);

    /// <summary>Without a Cancel button, Esc picks <paramref name="escapeChoice"/>.</summary>
    internal static int Choose(Window? owner, string title, string message, bool withCancel, int escapeChoice, MessageBoxImage image, bool danger, params string[] choices)
    {
        int result = -1;
        Window? dialog = null;
        Button? main = null;
        var buttons = ButtonRow();
        if (withCancel)
        {
            var cancel = MakeButton("Cancel", false);
            cancel.IsCancel = true;
            AddButton(buttons, cancel);
        }
        for (int i = choices.Length - 1; i >= 0; i--) // the primary choice sits at the right-hand end
        {
            int index = i;
            var b = MakeButton(choices[i], i == 0, danger && i == 0);
            b.IsDefault = i == 0 && !danger;
            if (!withCancel && i == escapeChoice) b.IsCancel = true;
            b.Click += (_, _) => { result = index; dialog!.DialogResult = true; };
            AddButton(buttons, b);
            main = b;
        }
        dialog = Shell(owner, title, buttons, image, Message(message));
        dialog.Loaded += (_, _) => main?.Focus();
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
        var grid = new Grid { Width = 452, Margin = new Thickness(0, 14, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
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
        var widthBox = new ComboBox();
        foreach (var (v, _) in WBFonts.Core.Library.FaceFixes.Widths) widthBox.Items.Add(WBFonts.Core.Library.FaceFixes.WidthLabel(v));
        widthBox.SelectedIndex = width is int wi && wi is >= 1 and <= 9 ? wi - 1 : -1;
        var slopeBox = new ComboBox { Items = { "Upright", "Italic" }, SelectedIndex = italic is bool b ? (b ? 1 : 0) : -1 };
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
            TextWrapping = TextWrapping.Wrap, LineHeight = 20,
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "BodyTextBrush");
        var psWarn = new TextBlock { Text = "Documents made with the old PostScript name will ask to replace the font.", FontSize = 11, Margin = new Thickness(25, 2, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        psWarn.SetResourceReference(TextBlock.ForegroundProperty, "CautionBrush");
        ps.Checked += (_, _) => psWarn.Visibility = Visibility.Visible;
        ps.Unchecked += (_, _) => psWarn.Visibility = Visibility.Collapsed;

        var ok = MakeButton("Continue", true);
        ok.IsDefault = true;
        var cancel = MakeButton("Cancel", false);
        cancel.IsCancel = true;
        string title = faces.Count == 1 ? "Correct font details" : $"Correct details of {faces.Count:N0} fonts";
        var dialog = Shell(owner, title, ButtonRow(cancel, ok), MessageBoxImage.None, note, grid, fromFamily, move, ps, psWarn);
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

/// <summary>
/// A themed stand-in for <see cref="MessageBox"/> with the same call shape. The plain Windows box appears only when this
/// one can't: before the theme is applied, very early at startup, or off the window's thread.
/// </summary>
public static class Msg
{
    public static MessageBoxResult Show(Window? owner, string text, string title, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
    {
        if (!Theme.IsApplied || Application.Current?.Dispatcher.CheckAccess() != true) return MessageBox.Show(text, title, buttons, image);
        // A question that ends in something being deleted gets the red button.
        bool danger = buttons == MessageBoxButton.OKCancel && (image == MessageBoxImage.Warning || title.StartsWith("Delete", StringComparison.Ordinal));
        int choice = Dialogs.Choose(owner, title, text, buttons == MessageBoxButton.OKCancel, 0, image, danger, "OK");
        return choice == 0 || buttons == MessageBoxButton.OK ? MessageBoxResult.OK : MessageBoxResult.Cancel;
    }
}
