using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace WBFonts.App;

/// <summary>One page of the Help window: a section of the README or the FAQ.</summary>
public sealed class HelpTopic(string group, string title, string body, IReadOnlyList<string> anchors)
{
    public string Group { get; } = group;
    public string Title { get; } = title;
    public string Body { get; } = body;
    /// <summary>The GitHub anchors of the section and of the headings inside it, so links into it can find it.</summary>
    public IReadOnlyList<string> Anchors { get; } = anchors;
    public string SearchText { get; } = (title + "\n" + body).Replace("**", "").Replace("`", "");
}

/// <summary>
/// The Help window's topics, read from the README and docs/FAQ.md built into the program, so Help works offline and
/// says the same as the GitHub page.
/// </summary>
public static partial class HelpContent
{
    public const string StartHere = "Start here", Questions = "Questions", Guide = "Using WBFonts", Reference = "Reference";
    public const string FaqAnchor = "faq", ShortcutsAnchor = "keyboard-shortcuts";

    private static IReadOnlyList<HelpTopic>? _topics;
    public static IReadOnlyList<HelpTopic> Topics => _topics ??= Load();

    private const string Start = "Getting started";

    private static IReadOnlyList<HelpTopic> Load()
    {
        string readme = Resource("Help.README.md"), faq = Resource("Help.FAQ.md");
        var topics = new List<HelpTopic>();
        var readmeTop = Sections(readme, 2).ToList();
        HelpTopic From(string group, (string Title, string Body) s, string? title = null, params string[] extra) =>
            new(group, title ?? s.Title, s.Body, [Slug(s.Title), .. extra, .. Headings(s.Body)]);
        (string, string)? Find(string title) => readmeTop.FirstOrDefault(s => s.Title == title) is { Title: not null } s ? s : null;

        if (Find("What it does") is { } features) topics.Add(From(StartHere, features));
        if (Find("Install") is { } install) topics.Add(From(StartHere, install));
        var usingIt = Find("Using it") is { } u ? Sections(u.Item2, 3).ToList() : [];
        // The README's own quick start begins with downloading WBFonts; links to it come here.
        if (usingIt.FirstOrDefault(s => s.Title == Start) is { Title: not null } start) topics.Insert(0, From(StartHere, start, null, "get-started-in-a-minute"));
        if (usingIt.FirstOrDefault(s => s.Title == "Keyboard shortcuts") is { Title: not null } keys) topics.Add(From(StartHere, keys));

        bool first = true;
        foreach (var s in Sections(faq, 2))
        {
            topics.Add(From(Questions, s, null, first ? new[] { FaqAnchor, Slug("Frequently asked questions") } : Array.Empty<string>()));
            first = false;
        }

        foreach (var s in usingIt.Where(s => s.Title is not (Start or "Keyboard shortcuts"))) topics.Add(From(Guide, s));

        foreach (var title in new[] { "Command line", "Where things live", "Limits and things not built yet" })
            if (Find(title) is { } s) topics.Add(From(Reference, s));
        return topics;
    }

    private static string Resource(string name)
    {
        using var stream = typeof(HelpContent).Assembly.GetManifestResourceStream(name);
        if (stream is null) return "";
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>The sections that start with a heading of exactly <paramref name="level"/>, outside code blocks.</summary>
    private static IEnumerable<(string Title, string Body)> Sections(string markdown, int level)
    {
        string? title = null;
        var body = new StringBuilder();
        bool code = false;
        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.TrimStart().StartsWith("```")) code = !code;
            var m = code ? Match.Empty : HeadingPattern().Match(raw);
            if (m.Success && m.Groups[1].Length <= level)
            {
                if (title != null) yield return (title, body.ToString().Trim('\n'));
                title = m.Groups[1].Length == level ? m.Groups[2].Value.Trim() : null;
                body.Clear();
                continue;
            }
            if (title != null) body.Append(raw).Append('\n');
        }
        if (title != null) yield return (title, body.ToString().Trim('\n'));
    }

    private static IEnumerable<string> Headings(string body) =>
        HeadingPattern().Matches(body).Select(m => Slug(m.Groups[2].Value));

    /// <summary>The anchor GitHub gives a heading: lower case, punctuation dropped, spaces as hyphens.</summary>
    public static string Slug(string heading)
    {
        var sb = new StringBuilder();
        foreach (char c in heading.Trim().ToLowerInvariant())
            if (char.IsLetterOrDigit(c) || c is '-' or '_') sb.Append(c);
            else if (c == ' ') sb.Append('-');
        return sb.ToString();
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$", RegexOptions.Multiline)]
    private static partial Regex HeadingPattern();
}

/// <summary>Where Help sends people on the web.</summary>
public static class HelpLinks
{
    public static readonly string Repository = $"https://github.com/{WBFonts.Core.Updates.UpdateService.Repository}";
    public static string Changelog => Repository + "/blob/main/CHANGELOG.md";
    public const string WarmButter = "https://warmbutter.com";

    /// <summary>Hands an address to the default browser. Tests put their own here, so they never open one.</summary>
    internal static Action<string> Browser { get; set; } = url =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });

    public static void Open(string url)
    {
        try { Browser(url); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Msg.Show(Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive), $"WBFonts couldn't open your web browser.\n\n{url}", "WBFonts Help");
        }
    }

    /// <summary>Opens a new GitHub issue with the versions a bug report needs already filled in.</summary>
    public static void ReportProblem()
    {
        string body = "**What happened**\n\n\n**What you expected to happen**\n\n\n**How to make it happen**\n\n1. \n\n" +
                      $"---\nWBFonts {WBFonts.Core.Updates.UpdateService.CurrentVersion} · {RuntimeInformation.OSDescription.Trim()} · {RuntimeInformation.OSArchitecture}";
        Open($"{Repository}/issues/new?body={Uri.EscapeDataString(body)}");
    }
}

/// <summary>
/// Help › WBFonts Help (F1): the README's guide and the FAQ, searchable, drawn from copies built into WBFonts so they
/// work without the internet. Links between topics stay in the window; other links open in the browser.
/// </summary>
public partial class HelpWindow : Window
{
    private readonly ICollectionView _view;
    private string[] _words = [], _marks = [];

    public HelpWindow()
    {
        InitializeComponent();
        WindowFrame.Attach(this, Root, null, MaximizeButton, CloseButton, 52);
        WindowPlacement.Track(this, "Help");
        VersionText.Text = "Version " + WBFonts.Core.Updates.UpdateService.CurrentVersion;
        // Its own view: the default one is shared, so each opening would add the group headings once more.
        _view = new ListCollectionView(HelpContent.Topics.ToList());
        _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(HelpTopic.Group)));
        _view.Filter = o => o is HelpTopic t && _words.All(w => t.SearchText.Contains(w, StringComparison.CurrentCultureIgnoreCase));
        Topics.ItemsSource = _view;
        if (HelpContent.Topics.Count == 0)
            Viewer.Document = MarkdownDocument.Render("Help is missing", $"This copy of WBFonts was built without its help pages. Read them on [GitHub]({HelpLinks.Repository}#readme).", [], OnLink);
        else Topics.SelectedIndex = 0;
        Loaded += (_, _) => SearchBox.Focus();
    }

    /// <summary>Shows the topic that holds <paramref name="anchor"/> (a GitHub heading anchor, or <see cref="HelpContent.FaqAnchor"/>).</summary>
    public bool ShowTopic(string anchor)
    {
        anchor = anchor.TrimStart('#').ToLowerInvariant();
        if (HelpContent.Topics.FirstOrDefault(t => t.Anchors.Contains(anchor)) is not { } topic) return false;
        if (!_view.Contains(topic)) SearchBox.Clear();
        Topics.SelectedItem = topic;
        Topics.ScrollIntoView(topic);
        return true;
    }

    private void OnTopicChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Topics.SelectedItem is not HelpTopic topic) return;
        Viewer.Document = MarkdownDocument.Render(topic.Title, topic.Body, _marks, OnLink);
        Viewer.Document.Blocks.FirstBlock?.BringIntoView();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(w => w.Length > 1).ToArray();
        // Mark what was typed as a whole, and the longer words on their own; "in" would light up half the page.
        _marks = _words.Where(w => w.Length > 2).Prepend(string.Join(' ', _words)).Where(w => w.Length > 2).Distinct().ToArray();
        var selected = Topics.SelectedItem as HelpTopic;
        _view.Refresh();
        bool any = !_view.IsEmpty;
        NoMatchText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        if (selected != null && _view.Contains(selected))
        {
            Topics.SelectedItem = selected;
            OnTopicChanged(this, null!); // draw it again with the new words marked
        }
        else if (any) Topics.SelectedIndex = 0;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.Text.Length > 0) { SearchBox.Clear(); e.Handled = true; }
        else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (e.Key is Key.Down or Key.Up && !_view.IsEmpty)
        {
            int count = Topics.Items.Count;
            Topics.SelectedIndex = Math.Clamp(Topics.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, count - 1);
            Topics.ScrollIntoView(Topics.SelectedItem);
            e.Handled = true;
        }
    }

    /// <summary>A link in a topic: another topic, a file in the repository, or a web page.</summary>
    private void OnLink(string target)
    {
        if (target.StartsWith("http://") || target.StartsWith("https://")) { HelpLinks.Open(target); return; }
        int hash = target.IndexOf('#');
        string path = hash >= 0 ? target[..hash] : target, anchor = hash >= 0 ? target[(hash + 1)..] : "";
        string file = Path.GetFileName(path);
        if (path.Length == 0 || file is "README.md" or "FAQ.md")
        {
            if (anchor.Length == 0) anchor = file == "FAQ.md" ? HelpContent.FaqAnchor : "get-started-in-a-minute";
            if (ShowTopic(anchor)) return;
            HelpLinks.Open($"{HelpLinks.Repository}/blob/main/{(file == "FAQ.md" ? "docs/FAQ.md" : "README.md")}#{anchor}");
            return;
        }
        // Another file in the repository, such as CHANGELOG.md or docs/auto-activation.md.
        string repoPath = string.Join('/', path.Split('/').Where(p => p is not ("." or "..")));
        HelpLinks.Open($"{HelpLinks.Repository}/blob/main/{repoPath}{(anchor.Length > 0 ? "#" + anchor : "")}");
    }

    private void OnReportProblem(object sender, RoutedEventArgs e) => HelpLinks.ReportProblem();
    private void OnWhatsNew(object sender, RoutedEventArgs e) => HelpLinks.Open(HelpLinks.Changelog);
    private void OnOpenGitHub(object sender, RoutedEventArgs e) => HelpLinks.Open(HelpLinks.Repository);
    private void OnOpenWarmButter(object sender, RoutedEventArgs e) => HelpLinks.Open(HelpLinks.WarmButter);
}
