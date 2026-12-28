using System.Windows;
using System.Windows.Controls;
using WBFonts.Core.Fonts;

namespace WBFonts.App;

/// <summary>One character of the font being browsed.</summary>
public sealed record GlyphCell(FaceItem Font, int Code)
{
    public string Text => char.ConvertFromUtf32(Code);
    public string Hex => "U+" + Code.ToString(Code > 0xFFFF ? "X5" : "X4");
    public string ShortHex => Code.ToString(Code > 0xFFFF ? "X5" : "X4");
}

/// <summary>Shows every character a font has, in Unicode order, with a jump list of the blocks it covers.</summary>
public partial class GlyphWindow : Window
{
    private const int Columns = 10, MaxCharacters = 80000;

    // The blocks people look for; anything else is listed under its code range.
    private static readonly (int Start, int End, string Name)[] Blocks =
    {
        (0x0020, 0x007F, "Basic Latin"), (0x00A0, 0x00FF, "Latin-1 Supplement"), (0x0100, 0x017F, "Latin Extended-A"),
        (0x0180, 0x024F, "Latin Extended-B"), (0x0250, 0x02AF, "IPA Extensions"), (0x02B0, 0x02FF, "Spacing Modifier Letters"),
        (0x0300, 0x036F, "Combining Diacritical Marks"), (0x0370, 0x03FF, "Greek and Coptic"), (0x0400, 0x04FF, "Cyrillic"),
        (0x0500, 0x052F, "Cyrillic Supplement"), (0x0530, 0x058F, "Armenian"), (0x0590, 0x05FF, "Hebrew"), (0x0600, 0x06FF, "Arabic"),
        (0x0900, 0x097F, "Devanagari"), (0x0E00, 0x0E7F, "Thai"), (0x10A0, 0x10FF, "Georgian"), (0x1E00, 0x1EFF, "Latin Extended Additional"),
        (0x1F00, 0x1FFF, "Greek Extended"), (0x2000, 0x206F, "General Punctuation"), (0x2070, 0x209F, "Superscripts and Subscripts"),
        (0x20A0, 0x20CF, "Currency Symbols"), (0x2100, 0x214F, "Letterlike Symbols"), (0x2150, 0x218F, "Number Forms"),
        (0x2190, 0x21FF, "Arrows"), (0x2200, 0x22FF, "Mathematical Operators"), (0x2300, 0x23FF, "Miscellaneous Technical"),
        (0x2460, 0x24FF, "Enclosed Alphanumerics"), (0x2500, 0x257F, "Box Drawing"), (0x2580, 0x259F, "Block Elements"),
        (0x25A0, 0x25FF, "Geometric Shapes"), (0x2600, 0x26FF, "Miscellaneous Symbols"), (0x2700, 0x27BF, "Dingbats"),
        (0x3000, 0x303F, "CJK Symbols and Punctuation"), (0x3040, 0x309F, "Hiragana"), (0x30A0, 0x30FF, "Katakana"),
        (0x4E00, 0x9FFF, "CJK Unified Ideographs"), (0xAC00, 0xD7AF, "Hangul Syllables"), (0xE000, 0xF8FF, "Private Use Area"),
        (0xFB00, 0xFB4F, "Alphabetic Presentation Forms"), (0xFE70, 0xFEFF, "Arabic Presentation Forms-B"),
        (0xFF00, 0xFFEF, "Halfwidth and Fullwidth Forms"), (0x1F300, 0x1F5FF, "Miscellaneous Symbols and Pictographs"),
        (0x1F600, 0x1F64F, "Emoticons"), (0xF0000, 0x10FFFF, "Supplementary Private Use"),
    };

    private readonly FaceItem _font;
    private readonly List<GlyphCell[]> _rows = new();
    private readonly List<(string Name, int RowIndex)> _jumps = new();
    private GlyphCell? _selected;

    public GlyphWindow(FaceItem font)
    {
        _font = font;
        InitializeComponent();
        WindowFrame.Attach(this, Root, null, MaximizeButton, CloseButton, 52);
        WindowPlacement.Track(this, "Glyphs");
        Title = font.Name + " — glyphs";
        TitleText.Text = font.Name;
        Big.FilePath = font.FilePath; Big.FaceIndex = font.FaceIndex;
        Big.GdiSource = font.GdiSource; Big.GdiFamily = font.GdiFamily; Big.GdiWeight = font.GdiWeight; Big.GdiItalic = font.GdiItalic;
        Load();
    }

    private static string BlockName(int code)
    {
        foreach (var b in Blocks) if (code >= b.Start && code <= b.End) return b.Name;
        int start = code & ~0xFF;
        return $"U+{start:X4}–U+{start + 0xFF:X4}";
    }

    private void Load()
    {
        IReadOnlyList<(int Start, int End)> ranges;
        try
        {
            var faces = FontReader.ReadFile(_font.FilePath);
            ranges = faces[Math.Min(_font.FaceIndex, faces.Count - 1)].UnicodeRanges;
        }
        catch (FontParseException ex)
        {
            CountText.Text = ex.Message;
            return;
        }
        var codes = new List<int>();
        foreach (var (start, end) in ranges)
            for (int c = start; c <= end && codes.Count < MaxCharacters; c++)
                if (c >= 0x20 && c is not (>= 0x7F and <= 0x9F) and not (>= 0xD800 and <= 0xDFFF) && c != 0xFFFF) codes.Add(c);

        string? block = null;
        for (int i = 0; i < codes.Count; i += Columns)
        {
            var row = codes.Skip(i).Take(Columns).Select(c => new GlyphCell(_font, c)).ToArray();
            foreach (var cell in row)
            {
                string name = BlockName(cell.Code);
                if (name == block) continue;
                block = name;
                _jumps.Add((name, _rows.Count));
            }
            _rows.Add(row);
        }
        Rows.ItemsSource = _rows;
        foreach (var (name, _) in _jumps) BlockPicker.Items.Add(name);
        if (BlockPicker.Items.Count > 0) BlockPicker.SelectedIndex = 0;
        CountText.Text = codes.Count == 0 ? "This font maps no characters" :
            $"{codes.Count:N0} characters in {_jumps.Count:N0} blocks" + (codes.Count >= MaxCharacters ? " (first 80,000 shown)" : "");
        // Start on a letter rather than the blank space that usually comes first.
        var cells = _rows.SelectMany(r => r).ToList();
        var first = cells.FirstOrDefault(c => c.Code == 'A') ?? cells.FirstOrDefault(c => c.Code > 0x20) ?? cells.FirstOrDefault();
        if (first is not null) Select(first);
    }

    private void OnBlockChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BlockPicker.SelectedIndex < 0 || BlockPicker.SelectedIndex >= _jumps.Count || !IsLoaded) return;
        // Scroll past the target first so it lands at the top rather than the bottom of the view.
        Rows.ScrollIntoView(_rows[^1]);
        Rows.UpdateLayout();
        Rows.ScrollIntoView(_rows[_jumps[BlockPicker.SelectedIndex].RowIndex]);
    }

    private void OnCellClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: GlyphCell cell }) Select(cell);
    }

    private void Select(GlyphCell cell)
    {
        _selected = cell;
        Big.Text = cell.Text;
        CodeText.Text = cell.Hex;
        BlockText.Text = BlockName(cell.Code);
        DecimalText.Text = $"Decimal {cell.Code} · HTML &#{cell.Code};";
        CopyCharButton.IsEnabled = CopyCodeButton.IsEnabled = true;
        CopiedText.Text = "";
    }

    private void Copy(string text, string what)
    {
        try { Clipboard.SetText(text); CopiedText.Text = $"Copied {what}."; }
        catch (System.Runtime.InteropServices.ExternalException) { CopiedText.Text = "The clipboard is busy; try again."; }
    }

    private void OnCopyCharacter(object sender, RoutedEventArgs e) { if (_selected is not null) Copy(_selected.Text, "the character"); }
    private void OnCopyCode(object sender, RoutedEventArgs e) { if (_selected is not null) Copy(_selected.Hex, _selected.Hex); }
}
