using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Data;

namespace WBFonts.App;

public enum ColumnKind { Text, Name, Preview }

/// <summary>
/// One column of the font list: what it shows for a font and for a family heading, how it sorts, and its width, which
/// the user can drag. Columns can be dragged into any order; Name is always shown, Preview and the rest can be hidden.
/// </summary>
public sealed class ColumnSpec(string key, string header, double width, Func<FaceItem, string> cell,
    Func<FamilyGroup, string>? familyCell = null, Func<FaceItem, IComparable?>? sortKey = null, bool alignRight = false,
    ColumnKind kind = ColumnKind.Text, double minWidth = 40, double maxWidth = 600) : INotifyPropertyChanged
{
    public string Key { get; } = key;
    public string Header { get; } = header;
    public double DefaultWidth { get; } = width;
    public bool AlignRight { get; } = alignRight;
    public ColumnKind Kind { get; } = kind;
    public bool Sortable => Kind != ColumnKind.Preview;
    public string HeaderTip => Sortable ? "Click to sort; drag to move" : "Drag to move";
    public System.Windows.TextAlignment TextAlignment => AlignRight ? System.Windows.TextAlignment.Right : System.Windows.TextAlignment.Left;

    private double _width = width;
    public double Width { get => _width; set { value = Math.Clamp(Math.Round(value), minWidth, maxWidth); if (_width == value) return; _width = value; Notify(nameof(Width)); } }

    private bool _isDragging;
    /// <summary>True while its heading is being dragged to a new place.</summary>
    public bool IsDragging { get => _isDragging; set { if (_isDragging == value) return; _isDragging = value; Notify(nameof(IsDragging)); } }

    private string _sortMark = "";
    /// <summary>▲ or ▼ while the list is sorted by this column.</summary>
    public string SortMark { get => _sortMark; set { if (_sortMark == value) return; _sortMark = value; Notify(nameof(SortMark)); } }

    public string Cell(FaceItem face) => cell(face);
    public string Cell(FamilyGroup family) => familyCell?.Invoke(family) ?? Joined(family.Faces.Select(cell));
    public IComparable? SortKey(FaceItem face) => sortKey is null ? NullIfEmpty(cell(face)) : sortKey(face);

    private static string Joined(IEnumerable<string> values) =>
        string.Join(", ", values.Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
    private static IComparable? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Every column, in the order the column menu lists them.</summary>
    public static List<ColumnSpec> All() => new()
    {
        new("name", "NAME", 240, f => f.Name, g => g.Name, kind: ColumnKind.Name, minWidth: 120),
        new("preview", "PREVIEW", 400, _ => "", _ => "", kind: ColumnKind.Preview, minWidth: 80, maxWidth: 3000),
        new("style", "STYLE", 120, f => f.Style, g => $"{g.Faces.Count:N0} {(g.Faces.Count == 1 ? "style" : "styles")}"),
        new("family", "FAMILY", 160, f => f.Family, g => g.Name),
        new("type", "TYPE", 110, f => f.Format),
        new("foundry", "FOUNDRY", 140, f => f.Foundry),
        new("designer", "DESIGNER", 140, f => f.Row.Designer),
        new("classification", "CLASSIFICATION", 120, f => f.Classification),
        new("weight", "WEIGHT", 70, f => f.Row.Weight.ToString(CultureInfo.CurrentCulture), g => g.Representative.Row.Weight.ToString(CultureInfo.CurrentCulture),
            f => f.Row.Weight, alignRight: true),
        new("width", "WIDTH", 70, f => WidthName(f.Row.Width), g => WidthName(g.Representative.Row.Width), f => f.Row.Width),
        new("glyphs", "GLYPHS", 70, f => f.Row.GlyphCount > 0 ? f.Row.GlyphCount.ToString("N0", CultureInfo.CurrentCulture) : "",
            g => g.Representative.Row.GlyphCount > 0 ? g.Representative.Row.GlyphCount.ToString("N0", CultureInfo.CurrentCulture) : "",
            f => f.Row.GlyphCount > 0 ? f.Row.GlyphCount : null, alignRight: true),
        new("version", "VERSION", 80, f => f.Version),
        new("library", "LIBRARY", 110, f => f.Library),
        new("status", "STATUS", 150, f => f.StatusText, g => g.StateText),
        new("added", "ADDED", 100, f => f.Row.DateAdded.ToLocalTime().ToString("d", CultureInfo.CurrentCulture),
            g => g.Faces.Max(x => x.Row.DateAdded).ToLocalTime().ToString("d", CultureInfo.CurrentCulture), f => f.Row.DateAdded),
        new("psname", "POSTSCRIPT NAME", 180, f => f.PostScriptName),
        new("file", "FILE", 180, f => Path.GetFileName(f.FilePath)),
    };

    /// <summary>Shown, in this order, when nothing has been chosen yet.</summary>
    public static readonly string[] DefaultKeys = { "name", "preview", "type", "foundry", "library" };

    private static string WidthName(int width) => width switch
    {
        1 => "Ultra-condensed", 2 => "Extra-condensed", 3 => "Condensed", 4 => "Semi-condensed", 5 => "Normal",
        6 => "Semi-expanded", 7 => "Expanded", 8 => "Extra-expanded", 9 => "Ultra-expanded", _ => "",
    };
}

/// <summary>Picks a cell's template by its column: the name, the preview, or text.</summary>
public sealed class ColumnCellSelector : System.Windows.Controls.DataTemplateSelector
{
    public System.Windows.DataTemplate? NameCell { get; set; }
    public System.Windows.DataTemplate? PreviewCell { get; set; }
    public System.Windows.DataTemplate? TextCell { get; set; }

    public override System.Windows.DataTemplate? SelectTemplate(object item, System.Windows.DependencyObject container) => (item as ColumnSpec)?.Kind switch
    {
        ColumnKind.Name => NameCell,
        ColumnKind.Preview => PreviewCell,
        _ => TextCell,
    };
}

/// <summary>The text of one cell: a column (values[0]) applied to a font row or a family heading (values[1]).</summary>
public sealed class CellConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) => values switch
    {
        [ColumnSpec c, FaceItem f, ..] => c.Cell(f),
        [ColumnSpec c, FamilyGroup g, ..] => c.Cell(g),
        _ => "",
    };

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Right-aligns the headings of number columns, to sit over their values.</summary>
public sealed class AlignRightConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
