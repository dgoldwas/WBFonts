using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace WBFonts.App;

/// <summary>
/// Turns the Markdown the README and FAQ are written in into a themed <see cref="FlowDocument"/> for the Help window.
/// It knows the subset those files use: headings, paragraphs, nested lists, tables, code blocks, bold, italic, inline code
/// and links. HTML, images and rules are for GitHub's page and are left out.
/// </summary>
public static partial class MarkdownDocument
{
    /// <param name="highlight">Words to mark, such as what was typed in the Help search box.</param>
    /// <param name="openLink">Called with a link's target when it is clicked.</param>
    public static FlowDocument Render(string title, string markdown, IReadOnlyList<string> highlight, Action<string> openLink)
    {
        var doc = new FlowDocument { PagePadding = new Thickness(28, 22, 28, 28), FontSize = 14, LineHeight = 21, TextAlignment = TextAlignment.Left };
        doc.SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
        doc.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        var r = new Renderer(doc, highlight, openLink);
        doc.Blocks.Add(r.Heading(title, 1));
        r.Blocks(markdown.Replace("\r\n", "\n").Split('\n'));
        return doc;
    }

    [GeneratedRegex(@"^(\s*)([-*]|\d+\.)\s+(.*)$")]
    private static partial Regex ListItemPattern();
    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")]
    private static partial Regex HeadingPattern();
    // `code`, **bold**, *italic*, [text](target): the first that matches at each point wins.
    [GeneratedRegex(@"`(?<code>[^`]+)`|\*\*(?<bold>.+?)\*\*|(?<![\w*])\*(?<italic>[^*\s][^*]*?)\*(?!\w)|\[(?<text>[^\]]+)\]\((?<url>[^)\s]+)\)")]
    private static partial Regex InlinePattern();

    private sealed class Renderer(FlowDocument doc, IReadOnlyList<string> highlight, Action<string> openLink)
    {
        public Paragraph Heading(string text, int level)
        {
            var p = new Paragraph
            {
                FontSize = level switch { 1 => 24, 2 => 19, 3 => 16.5, _ => 14.5 },
                FontWeight = level == 1 ? FontWeights.SemiBold : FontWeights.Bold,
                Margin = new Thickness(0, level == 1 ? 0 : 20, 0, level == 1 ? 14 : 6),
                LineHeight = double.NaN,
            };
            Inlines(p.Inlines, text);
            return p;
        }

        public void Blocks(string[] lines)
        {
            var text = new StringBuilder();
            var lists = new List<(int Indent, List List)>();
            ListItem? lastItem = null;

            void FlushText()
            {
                if (text.Length == 0) return;
                var p = new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
                Inlines(p.Inlines, text.ToString());
                doc.Blocks.Add(p);
                text.Clear();
            }
            void EndLists() { lists.Clear(); lastItem = null; }

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd();
                string trimmed = line.TrimStart();

                if (trimmed.StartsWith("```"))
                {
                    FlushText(); EndLists();
                    var code = new StringBuilder();
                    for (i++; i < lines.Length && !lines[i].TrimStart().StartsWith("```"); i++)
                        code.Append(code.Length > 0 ? "\n" : "").Append(lines[i].TrimEnd());
                    doc.Blocks.Add(CodeBlock(code.ToString()));
                    continue;
                }
                if (trimmed.Length == 0)
                {
                    FlushText();
                    // A list carries on past a blank line only when the next line belongs to it.
                    int next = i + 1;
                    while (next < lines.Length && lines[next].Trim().Length == 0) next++;
                    if (lists.Count > 0 && (next >= lines.Length || !(ListItemPattern().IsMatch(lines[next]) || lines[next].StartsWith(' ')))) EndLists();
                    continue;
                }
                if (trimmed.StartsWith('<') || trimmed.StartsWith("![") || trimmed is "---" or "***")
                {
                    FlushText(); EndLists();
                    continue;
                }
                if (HeadingPattern().Match(trimmed) is { Success: true } h)
                {
                    FlushText(); EndLists();
                    doc.Blocks.Add(Heading(h.Groups[2].Value, h.Groups[1].Length));
                    continue;
                }
                if (trimmed.StartsWith('|'))
                {
                    FlushText(); EndLists();
                    var rows = new List<string>();
                    for (; i < lines.Length && lines[i].TrimStart().StartsWith('|'); i++) rows.Add(lines[i].Trim());
                    i--;
                    doc.Blocks.Add(Table(rows));
                    continue;
                }
                if (ListItemPattern().Match(line) is { Success: true } m)
                {
                    FlushText();
                    int indent = m.Groups[1].Value.Length;
                    bool numbered = char.IsDigit(m.Groups[2].Value[0]);
                    while (lists.Count > 0 && lists[^1].Indent > indent) lists.RemoveAt(lists.Count - 1);
                    if (lists.Count == 0 || lists[^1].Indent < indent)
                    {
                        var list = new List
                        {
                            MarkerStyle = numbered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                            Margin = new Thickness(0, 0, 0, lists.Count == 0 ? 10 : 2),
                            Padding = new Thickness(22, 0, 0, 0),
                        };
                        if (lists.Count > 0 && lastItem != null) lastItem.Blocks.Add(list);
                        else doc.Blocks.Add(list);
                        lists.Add((indent, list));
                    }
                    var para = new Paragraph { Margin = new Thickness(0, 0, 0, 4) };
                    Inlines(para.Inlines, m.Groups[3].Value);
                    lastItem = new ListItem(para);
                    lists[^1].List.ListItems.Add(lastItem);
                    continue;
                }
                if (lists.Count > 0 && lastItem != null && line.StartsWith(' '))
                {
                    // A line wrapped inside a list item, or a paragraph indented under it.
                    if (lastItem.Blocks.LastBlock is Paragraph last && i > 0 && lines[i - 1].Trim().Length > 0)
                    {
                        last.Inlines.Add(new Run(" "));
                        Inlines(last.Inlines, trimmed);
                    }
                    else
                    {
                        var para = new Paragraph { Margin = new Thickness(0, 2, 0, 4) };
                        Inlines(para.Inlines, trimmed);
                        lastItem.Blocks.Add(para);
                    }
                    continue;
                }
                EndLists();
                text.Append(text.Length > 0 ? " " : "").Append(trimmed);
            }
            FlushText();
        }

        // Code keeps its lines, so the command-line summary stays in columns; a wide block scrolls sideways.
        private static Block CodeBlock(string code)
        {
            var text = new System.Windows.Controls.TextBlock { Text = code, FontSize = 12.5, LineHeight = 18, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Margin = new Thickness(12, 10, 12, 10) };
            text.SetResourceReference(System.Windows.Controls.TextBlock.FontFamilyProperty, "MonoFont");
            text.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextBrush");
            var scroller = new System.Windows.Controls.ScrollViewer
            {
                Content = text,
                HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled,
            };
            var border = new System.Windows.Controls.Border { Child = scroller, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8) };
            border.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "WellBrush");
            border.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "WellBorderBrush");
            // The wheel scrolls the page, not this block.
            scroller.PreviewMouseWheel += (_, e) =>
            {
                e.Handled = true;
                border.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = border });
            };
            return new BlockUIContainer(border) { Margin = new Thickness(0, 2, 0, 12) };
        }

        private Block Table(List<string> rows)
        {
            static string[] Cells(string row) => row.Trim('|').Split('|').Select(c => c.Trim()).ToArray();
            static bool IsRule(string row) => Cells(row).All(c => c.Length > 0 && c.Trim(':', '-').Length == 0);

            var parsed = rows.Where(r => !IsRule(r)).Select(Cells).ToList();
            bool header = rows.Count > 1 && IsRule(rows[1]);
            if (header && parsed.Count > 0 && parsed[0].All(c => c.Length == 0)) { parsed.RemoveAt(0); header = false; }
            int columns = parsed.Count == 0 ? 1 : parsed.Max(r => r.Length);

            var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 2, 0, 14) };
            for (int c = 0; c < columns; c++) table.Columns.Add(new TableColumn { Width = new GridLength(c == 0 ? 1 : 2, GridUnitType.Star) });
            var group = new TableRowGroup();
            table.RowGroups.Add(group);
            for (int r = 0; r < parsed.Count; r++)
            {
                var row = new TableRow();
                for (int c = 0; c < columns; c++)
                {
                    var para = new Paragraph { Margin = new Thickness(0), LineHeight = double.NaN };
                    if (r == 0 && header) { para.FontWeight = FontWeights.SemiBold; para.SetResourceReference(TextElement.ForegroundProperty, "MutedBrush"); para.FontSize = 12.5; }
                    Inlines(para.Inlines, c < parsed[r].Length ? parsed[r][c] : "");
                    var cell = new TableCell(para) { Padding = new Thickness(0, 6, 14, 6), BorderThickness = new Thickness(0, 0, 0, 1) };
                    cell.SetResourceReference(TableCell.BorderBrushProperty, "HairlineBrush");
                    row.Cells.Add(cell);
                }
                group.Rows.Add(row);
            }
            return table;
        }

        public void Inlines(InlineCollection into, string text)
        {
            int at = 0;
            foreach (Match m in InlinePattern().Matches(text))
            {
                if (m.Index > at) Plain(into, text[at..m.Index]);
                if (m.Groups["code"].Success)
                {
                    var run = new Run(m.Groups["code"].Value) { FontSize = 12.5 };
                    run.SetResourceReference(TextElement.FontFamilyProperty, "MonoFont");
                    run.SetResourceReference(TextElement.BackgroundProperty, "ControlHoverBrush");
                    into.Add(run);
                }
                else if (m.Groups["bold"].Success)
                {
                    var bold = new Bold();
                    Inlines(bold.Inlines, m.Groups["bold"].Value);
                    into.Add(bold);
                }
                else if (m.Groups["italic"].Success)
                {
                    var italic = new Italic();
                    Inlines(italic.Inlines, m.Groups["italic"].Value);
                    into.Add(italic);
                }
                else
                {
                    string target = m.Groups["url"].Value;
                    var link = new Hyperlink { ToolTip = target.StartsWith("http") ? target : null, TextDecorations = null, Cursor = System.Windows.Input.Cursors.Hand };
                    link.SetResourceReference(TextElement.ForegroundProperty, "AccentInkBrush");
                    Inlines(link.Inlines, m.Groups["text"].Value);
                    link.Click += (_, _) => openLink(target);
                    link.MouseEnter += (_, _) => link.TextDecorations = TextDecorations.Underline;
                    link.MouseLeave += (_, _) => link.TextDecorations = null;
                    into.Add(link);
                }
                at = m.Index + m.Length;
            }
            if (at < text.Length) Plain(into, text[at..]);
        }

        // Plain text, with the searched-for words marked.
        private void Plain(InlineCollection into, string text)
        {
            text = text.Replace("&nbsp;", " ").Replace("\\|", "|");
            if (highlight.Count == 0) { into.Add(new Run(text)); return; }
            int at = 0;
            while (at < text.Length)
            {
                int best = -1, length = 0;
                foreach (var word in highlight)
                {
                    int found = text.IndexOf(word, at, StringComparison.CurrentCultureIgnoreCase);
                    if (found >= 0 && (best < 0 || found < best || found == best && word.Length > length)) { best = found; length = word.Length; }
                }
                if (best < 0) { into.Add(new Run(text[at..])); break; }
                if (best > at) into.Add(new Run(text[at..best]));
                var mark = new Run(text.Substring(best, length));
                mark.SetResourceReference(TextElement.BackgroundProperty, "SelectionBrush");
                into.Add(mark);
                at = best + length;
            }
        }
    }
}
