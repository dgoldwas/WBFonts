using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using WBFonts.App;
using WBFonts.Core;
using WBFonts.Core.Library;
using WBFonts.Core.Sources;
using WBFonts.Core.Updates;

namespace WBFonts.Tests;

/// <summary>
/// The Help menu and Help window, and the start window, which has the main window's top bar and menus. No browser is ever
/// opened: <see cref="HelpLinks.Browser"/> is replaced.
/// </summary>
[Collection("ui")]
public sealed class HelpTests(Ui ui)
{
    private static readonly string[] HelpMenu =
    [
        "WBFonts _Help [F1]", "_Frequently asked questions", "_Keyboard shortcuts", "-",
        "_Report a problem…", "What's _new", "WBFonts on _GitHub", "_Warm Butter Design website", "-",
        "Check for _Updates…", "Open _data folder", "_About WBFonts",
    ];

    /// <summary>The start window's commands that work without a library database. Everything else is grayed out.</summary>
    private static readonly string[] WorkAtStart =
    [
        "_New library database…", "_Open library database…", "Install Adobe _plug-ins…", "_Restore from archive…", "E_xit WBFonts",
        "Turn _all Windows fonts back on", .. HelpMenu.Where(h => h != "-").Select(h => h.Replace(" [F1]", "")),
    ];

    private void WithMain(Action<Window> check) => ui.Run(() =>
    {
        using var test = new TestEngine();
        test.Engine.EnsureDefaultLibrary();
        var window = new MainWindow(test.Engine);
        window.Show();
        Ui.Settle();
        try { check(window); }
        finally { window.CloseForExit(); }
    });

    private void WithStart(Action<StartWindow> check, IFontRegistry? registry = null) => ui.Run(() =>
    {
        var window = new StartWindow { WindowsFonts = () => new SystemFontSwitch(registry ?? new FakeRegistry(), new FakeLoader()) };
        window.Show();
        Ui.Settle();
        try { check(window); }
        finally { window.CloseQuietly(); }
    });

    private void WithEach(Action<Window> check) { WithMain(check); WithStart(check); }

    private static List<MenuItem> Menus(Window window) => Ui.Named<Menu>(window, "MenuBar").Items.OfType<MenuItem>().ToList();
    private static MenuItem Item(Window window, string header) => Menus(window).SelectMany(m => m.Items.OfType<MenuItem>()).Single(i => (string)i.Header == header);
    private static void Choose(Window window, string header)
    {
        var item = Item(window, header);
        Assert.True(item.IsEnabled, header);
        if (item.Command is RoutedCommand command) command.Execute(null, window);
        else item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Ui.Settle();
    }
    private static HelpWindow? Help => Application.Current.Windows.OfType<HelpWindow>().SingleOrDefault();
    private static string Topic => ((HelpTopic)Ui.Named<ListBox>(Help!, "Topics").SelectedItem).Title;
    private static string Text(Window dialog) => string.Join("\n", Ui.All<TextBlock>(dialog).Select(t => t.Text).Concat(Ui.All<TextBox>(dialog).Select(t => t.Text)));

    private static List<string> Opened(Action act)
    {
        var opened = new List<string>();
        var before = HelpLinks.Browser;
        HelpLinks.Browser = opened.Add;
        try { act(); }
        finally { HelpLinks.Browser = before; }
        return opened;
    }

    /// <summary>Every menu item as text: its level, name, shortcut and tooltip.</summary>
    private static IEnumerable<string> Tree(ItemsControl menu, int level = 0)
    {
        foreach (var item in menu.Items)
        {
            if (item is Separator) { yield return new string(' ', level) + "-"; continue; }
            var m = (MenuItem)item;
            yield return $"{new string(' ', level)}{m.Header} [{m.InputGestureText}] {m.ToolTip}";
            if ((string)m.Header != "Open _recent") // filled with this PC's own as the menu opens
                foreach (string line in Tree(m, level + 1)) yield return line;
        }
    }

    // ---- the menu -----------------------------------------------------------

    [Fact]
    public void Help_is_the_last_menu_with_these_items() => WithEach(window =>
    {
        var help = Menus(window)[^1];
        Assert.Equal("_Help", help.Header);
        Assert.Equal(HelpMenu, help.Items.Cast<object>().Select(i => i is MenuItem m ? m.Header + (m.InputGestureText.Length > 0 ? $" [{m.InputGestureText}]" : "") : "-"));
        Assert.All(help.Items.OfType<MenuItem>(), i => Assert.True(i.IsEnabled));
    });

    [Fact]
    public void Updates_are_checked_from_the_Help_menu_and_no_other() => WithEach(window =>
        Assert.Equal(["_Help"], Menus(window).Where(m => m.Items.OfType<MenuItem>().Any(i => ((string)i.Header).Replace("_", "").Contains("update", StringComparison.OrdinalIgnoreCase))).Select(m => (string)m.Header)));

    [Fact]
    public void F1_and_the_menu_open_one_help_window() => WithEach(window =>
    {
        window.Activate();
        Ui.Press(window, Key.F1);
        var help = Help;
        Assert.NotNull(help);
        Assert.Equal("Getting started", Topic);
        Choose(window, "_Keyboard shortcuts");
        Assert.Equal("Keyboard shortcuts", Topic);
        Choose(window, "_Frequently asked questions");
        Assert.Equal("Setting up", Topic);
        help!.WindowState = WindowState.Minimized;
        Choose(window, "WBFonts _Help");
        Assert.Same(help, Help);
        Assert.NotEqual(WindowState.Minimized, help.WindowState);
        help.Close();
        Ui.Settle();
        Choose(window, "_Keyboard shortcuts"); // after closing, a new one opens at the topic
        Assert.Equal("Keyboard shortcuts", Topic);
    });

    [Fact]
    public void The_web_items_open_the_right_pages() => WithEach(window =>
    {
        var opened = Opened(() =>
        {
            foreach (string item in new[] { "What's _new", "WBFonts on _GitHub", "_Warm Butter Design website", "_Report a problem…" }) Choose(window, item);
        });
        Assert.Equal(4, opened.Count);
        Assert.Equal("https://github.com/dgoldwas/WBFonts/blob/main/CHANGELOG.md", opened[0]);
        Assert.Equal("https://github.com/dgoldwas/WBFonts", opened[1]);
        Assert.Equal("https://warmbutter.com", opened[2]);
        Assert.StartsWith("https://github.com/dgoldwas/WBFonts/issues/new?body=", opened[3]);
        string report = Uri.UnescapeDataString(opened[3]);
        Assert.Contains($"WBFonts {UpdateService.CurrentVersion}", report);
        Assert.Contains(RuntimeInformation.OSDescription.Trim(), report);
        Assert.Contains(RuntimeInformation.OSArchitecture.ToString(), report);
        Assert.DoesNotContain(Environment.UserName, report);
    });

    [Fact]
    public void The_address_is_shown_when_no_browser_opens() => WithEach(window =>
    {
        var before = HelpLinks.Browser;
        HelpLinks.Browser = _ => throw new System.ComponentModel.Win32Exception(1155);
        try
        {
            Ui.During(() => { Choose(window, "What's _new"); return null; }, dialog =>
            {
                Assert.Contains("couldn't open your web browser", Text(dialog));
                Assert.Contains(HelpLinks.Changelog, Text(dialog));
            });
        }
        finally { HelpLinks.Browser = before; }
    });

    [Fact]
    public void About_says_what_this_is() => WithEach(window => Ui.During(() => { Choose(window, "_About WBFonts"); return null; }, dialog =>
    {
        string text = Text(dialog);
        foreach (string part in new[] { "WBFonts " + UpdateService.CurrentVersion, "Warm Butter Design", "A font manager for Windows", "Copyright (c) 2026", "MIT License", HelpLinks.WarmButter, HelpLinks.Repository })
            Assert.Contains(part, text);
    }));

    // ---- the start window ---------------------------------------------------

    [Fact]
    public void The_start_window_has_the_main_windows_menus()
    {
        List<string> main = [], start = [];
        WithMain(w => main = Tree(Ui.Named<Menu>(w, "MenuBar")).ToList());
        WithStart(w => start = Tree(Ui.Named<Menu>(w, "MenuBar")).ToList());
        Assert.Equal(main, start);
        Assert.True(main.Count > 60);
    }

    [Fact]
    public void Only_what_works_without_a_database_is_enabled_at_the_start() => WithStart(window =>
    {
        var enabled = Menus(window).SelectMany(m => m.Items.OfType<MenuItem>()).Where(i => i.IsEnabled && (string)i.Header != "Open _recent").Select(i => (string)i.Header);
        Assert.Equal(WorkAtStart, enabled);
        Assert.All(Menus(window), m => Assert.True(m.IsEnabled && m.IsVisible));
        Assert.All(Menus(window).SelectMany(m => m.Items.OfType<MenuItem>()), i => Assert.Equal(Visibility.Visible, i.Visibility));
        Assert.False(Ui.Named<Button>(window, "PreferencesButton").IsEnabled);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_start_windows_top_bar_fits(bool smallest) => WithStart(window =>
    {
        window.Width = smallest ? window.MinWidth : 720; window.Height = smallest ? window.MinHeight : 560; // it opens as an earlier test left it
        Ui.Named<TextBlock>(window, "UpdateButtonText").Text = "Downloading update… 100%";
        Ui.Named<Button>(window, "UpdateButton").Visibility = Visibility.Visible;
        Ui.Settle();
        var root = Ui.Named<Grid>(window, "Root");
        Rect Place(FrameworkElement e) => new(e.TranslatePoint(default, root), e.RenderSize);
        Assert.Equal(40, root.RowDefinitions[0].ActualHeight, 0.6);
        Assert.Equal(32, root.RowDefinitions[1].ActualHeight, 0.6);
        var parts = new[] { "AppIcon", "Wordmark", "CatalogueText", "UpdateButton", "PreferencesButton", "MinimizeButton", "MaximizeButton", "CloseButton" }
            .Select(n => Place(Ui.Named<FrameworkElement>(window, n))).ToList();
        for (int i = 1; i < parts.Count; i++) Assert.True(parts[i].Left >= parts[i - 1].Right - 0.01, $"part {i} overlaps");
        Assert.Equal(root.ActualWidth, parts[^1].Right, 0.6);
        Assert.True(Place(Menus(window)[^1]).Right < root.ActualWidth);
        Assert.True(Ui.Named<TextBlock>(window, "CatalogueText").ActualWidth >= 80, "Too little room for what is open");
    });

    [Fact]
    public void The_start_window_checks_for_updates() => WithStart(window =>
    {
        int installs = 0;
        window.Updates = new UpdateSource
        {
            CurrentVersion = "2026.1.1.1", Patience = TimeSpan.FromMinutes(1),
            CheckLatest = _ => Task.FromResult<AvailableUpdate?>(new("2026.1.2.1", "WBFonts", "https://example.invalid", "Setup.exe", "https://example.invalid/a", 1048576, null)),
            Download = (_, _, _) => throw new InvalidOperationException(), Install = (_, _) => installs++, Exit = () => installs++,
        };
        Ui.During(() => { Choose(window, "Check for _Updates…"); return null; }, dialog => Assert.Contains("2026.1.2.1", Text(dialog)));
        Assert.True(Ui.Named<Button>(window, "UpdateButton").IsVisible);
        Assert.Equal(0, installs);
    });

    [Fact]
    public void Windows_fonts_can_be_turned_back_on_from_the_start_window()
    {
        var registry = new FakeRegistry();
        registry.Write(machine: false, turnedOff: true, "Quill (TrueType)", @"C:\nowhere\quill.ttf");
        WithStart(window =>
        {
            var status = Ui.Named<TextBlock>(window, "StatusText");
            string After()
            {
                Choose(window, "Turn _all Windows fonts back on");
                for (int i = 0; i < 200 && status.Text.EndsWith('…'); i++) { Thread.Sleep(10); Ui.Settle(); }
                return status.Text;
            }
            Assert.StartsWith("1 Windows font", After());
            Assert.Equal("No Windows fonts are turned off.", After());
            Assert.True(status.IsVisible);
        }, registry);
        Assert.Empty(registry.Read(false, turnedOff: true));
        Assert.Single(registry.Read(false, turnedOff: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_restore_is_left_for_the_next_start(bool agree) => ui.Run(() =>
    {
        using var test = new TestEngine();
        test.Engine.EnsureDefaultLibrary();
        string archive = Path.Combine(test.Root, "saved.wbfonts"), pending = Path.Combine(Engine.DefaultDataFolder, "x");
        ArchiveService.Create(test.Engine.Database, test.Engine.VaultFolder, archive, includeInPlace: false);
        var owner = new StartWindow();
        owner.Show();
        var before = Directory.Exists(Engine.DefaultDataFolder) ? Directory.GetFiles(Engine.DefaultDataFolder).ToHashSet() : [];
        int restarts = 0;
        Ui.During(() => { CatalogueCommands.RestoreFrom(owner, archive, null, () => restarts++); return null; }, dialog =>
        {
            Assert.Contains("default library database", Text(dialog));
            if (agree) Ui.Click(Ui.All<Button>(dialog).Single(b => b.Content as string == "Restore and restart"));
        });
        var added = Directory.GetFiles(Engine.DefaultDataFolder).Where(f => !before.Contains(f)).Where(f => File.ReadAllText(f).Trim() == archive).ToList();
        Assert.Equal(agree ? 1 : 0, restarts);
        Assert.Equal(agree ? 1 : 0, added.Count);
        added.ForEach(File.Delete);
        owner.CloseQuietly();
    });

    [Fact]
    public void A_file_that_is_no_archive_is_refused() => ui.Run(() =>
    {
        using var test = new TestEngine();
        string file = Path.Combine(test.Root, "not.wbfonts");
        File.WriteAllText(file, "nothing");
        var owner = new StartWindow();
        owner.Show();
        int restarts = 0;
        Ui.During(() => { CatalogueCommands.RestoreFrom(owner, file, null, () => restarts++); return null; }, dialog => Assert.Contains("cannot be restored", Text(dialog)));
        Assert.Equal(0, restarts);
        owner.CloseQuietly();
    });

    // ---- the Help window ----------------------------------------------------

    [Fact]
    public void Searching_narrows_the_topics() => ui.Run(() =>
    {
        var help = new HelpWindow();
        help.Show();
        Ui.Settle();
        var search = Ui.Named<TextBox>(help, "SearchBox");
        var topics = Ui.Named<ListBox>(help, "Topics");
        var hint = Ui.All<TextBlock>(help).Single(t => t.Text == "Search help");
        Keyboard.Focus(search);
        Ui.Settle();
        Assert.True(search.IsKeyboardFocused || FocusManager.GetFocusedElement(help) == search);
        Assert.True(hint.IsVisible, "The hint must show while the empty box has the focus.");
        int all = topics.Items.Count;
        Assert.Equal(HelpContent.Topics.Count, all);

        search.Text = "conflicts postscript";
        Ui.Settle();
        Assert.False(hint.IsVisible);
        Assert.InRange(topics.Items.Count, 1, all - 1);
        Assert.NotNull(topics.SelectedItem);
        search.Text = "zzxqy";
        Ui.Settle();
        Assert.Empty(topics.Items);
        Assert.True(Ui.Named<TextBlock>(help, "NoMatchText").IsVisible);
        Ui.Press(help, Key.Escape);
        Assert.Equal(all, topics.Items.Count);
        Assert.True(hint.IsVisible);
    });

    [Fact]
    public void The_links_below_the_topics_go_where_they_say() => ui.Run(() =>
    {
        var help = new HelpWindow();
        help.Show();
        Ui.Settle();
        var links = new[] { "Report a problem…", "What's new", "WBFonts on GitHub", "Warm Butter Design" };
        var opened = Opened(() => { foreach (string link in links) Ui.Click(Ui.All<Button>(help).Single(b => b.Content as string == link)); });
        Assert.Equal(4, opened.Count);
        Assert.Contains("/issues/new", opened[0]);
        Assert.Equal([HelpLinks.Changelog, HelpLinks.Repository, HelpLinks.WarmButter], opened.Skip(1));
    });

    [Fact]
    public void Each_group_has_one_heading_however_often_Help_opens() => ui.Run(() =>
    {
        for (int i = 0; i < 3; i++)
        {
            var help = new HelpWindow();
            help.Show();
            Ui.Settle();
            Assert.Single(Ui.All<TextBlock>(Ui.Named<ListBox>(help, "Topics")), t => t.Text == HelpContent.StartHere);
            Assert.Equal(HelpContent.Topics.Count, Ui.Named<ListBox>(help, "Topics").Items.Count);
            Ui.Named<TextBox>(help, "SearchBox").Text = "undo"; // must not carry over
            Ui.Settle();
            help.Close();
        }
    });

    [Fact]
    public void Help_reopens_where_it_was() => ui.Run(() =>
    {
        var first = new HelpWindow();
        first.Show();
        first.Left = 90; first.Top = 70; first.Width = 910; first.Height = 610;
        Ui.Settle();
        first.Close();
        var second = new HelpWindow();
        second.Show();
        Ui.Settle();
        Assert.Equal((90, 70, 910, 610), (Math.Round(second.Left), Math.Round(second.Top), Math.Round(second.Width), Math.Round(second.Height)));
        second.WindowState = WindowState.Maximized;
        Ui.Settle();
        second.Close();
        var third = new HelpWindow();
        third.Show();
        Ui.Settle();
        Assert.Equal(WindowState.Maximized, third.WindowState);
        third.WindowState = WindowState.Normal;
        Ui.Settle();
        third.Close();
    });

    // ---- what it says -------------------------------------------------------

    [Fact]
    public void Help_covers_the_whole_app()
    {
        var titles = HelpContent.Topics.Select(t => t.Title).ToList();
        foreach (string title in new[]
        {
            "Getting started", "Install", "Keyboard shortcuts", "Setting up", "Troubleshooting", "The main window", "Adding fonts", "Searching and smart sets",
            "Favorites, tags, notes and classifications", "Libraries and sets", "Library databases", "Three ways to see a list", "Activating", "Google Fonts",
            "Adobe Fonts", "Correcting fonts", "Fonts for Adobe documents", "Collect for output", "Vault archives", "Updates", "Preferences", "Command line",
        })
            Assert.Contains(title, titles);
        Assert.Equal(titles.Count, titles.Distinct().Count());
        Assert.DoesNotContain("Building", titles);
        Assert.DoesNotContain("How it works", titles);
        Assert.All(HelpContent.Topics, t => Assert.DoesNotContain("keep active", t.SearchText, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Every_topic_is_drawn_and_its_links_lead_somewhere() => ui.Run(() =>
    {
        foreach (var topic in HelpContent.Topics)
        {
            var links = new List<string>();
            var doc = MarkdownDocument.Render(topic.Title, topic.Body, [], links.Add);
            string text = new TextRange(doc.ContentStart, doc.ContentEnd).Text;
            Assert.True(text.Length > topic.Title.Length + 40, topic.Title);
            Assert.DoesNotContain("**", text);
            Assert.DoesNotContain("](", text);
            Assert.DoesNotContain("<sub>", text);
            foreach (Match link in Regex.Matches(topic.Body, @"\]\(([^)\s]+)\)"))
            {
                string target = link.Groups[1].Value;
                if (target.StartsWith("https://") || target.StartsWith("docs/screenshots/")) continue;
                int hash = target.IndexOf('#');
                Assert.True(hash < 0 ? target is "docs/FAQ.md" or "../README.md" : HelpContent.Topics.Any(t => t.Anchors.Contains(target[(hash + 1)..])), $"{topic.Title}: {target}");
            }
        }
    });

    /// <summary>Every "Menu › Command" Help mentions is in the menus, spelled the same.</summary>
    [Fact]
    public void Help_names_commands_that_exist() => WithMain(window =>
    {
        static string Plain(object header) => ((string)header).Replace("_", "").TrimEnd('…');
        var commands = Menus(window).ToDictionary(m => Plain(m.Header), m => m.Items.OfType<MenuItem>().Select(i => Plain(i.Header)).ToHashSet());
        int found = 0;
        foreach (var topic in HelpContent.Topics)
            foreach (Match m in Regex.Matches(topic.Body, @"\*\*(\w+) › ([^*›]+?)(?: › [^*]+)?\*\*"))
            {
                if (!commands.TryGetValue(m.Groups[1].Value, out var menu)) continue; // a sidebar row, or a page of Preferences
                found++;
                Assert.True(menu.Contains(m.Groups[2].Value.TrimEnd('…')), $"{topic.Title}: {m.Value}");
            }
        Assert.True(found > 40, $"Only {found} found");
    });

    /// <summary>Every shortcut the menus show is in the list of shortcuts.</summary>
    [Fact]
    public void Every_menu_shortcut_is_listed() => WithMain(window =>
    {
        string listed = HelpContent.Topics.Single(t => t.Anchors.Contains(HelpContent.ShortcutsAnchor)).Body;
        foreach (string key in Menus(window).SelectMany(m => m.Items.OfType<MenuItem>()).Select(i => i.InputGestureText).Where(k => k.Length > 0))
            Assert.Contains($"| {(key == "Del" ? "Delete" : key)} |", listed);
    });
}
