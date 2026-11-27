using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Media;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.App;

public enum NavKind { Header, Faces, GoogleCatalogue }

/// <summary>One entry in the sidebar: a heading, a list of faces defined by a query, or the Google catalogue.</summary>
public sealed class NavNode : INotifyPropertyChanged
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public string Glyph { get; init; } = "";
    public NavKind Kind { get; init; } = NavKind.Faces;
    public FaceQuery Query { get; init; } = new();
    public long? LibraryId { get; init; }
    public LibraryKind? LibraryKind { get; init; }
    public long? SetId { get; init; }
    public long? SmartSetId { get; init; }
    public bool BuiltIn { get; init; }
    public string CountText { get; init; } = "";
    public ObservableCollection<NavNode> Children { get; } = new();
    public bool IsHeader => Kind == NavKind.Header;

    private bool _expanded = true, _selected;
    public bool IsExpanded { get => _expanded; set { _expanded = value; Notify(nameof(IsExpanded)); } }
    public bool IsSelected { get => _selected; set { _selected = value; Notify(nameof(IsSelected)); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A face as one row of the font list.</summary>
public sealed class FaceItem(FaceRow row, string libraryName)
{
    // Looked up when a row is shown, so rows follow the current theme and accent.
    private static Brush Themed(string key) => (Brush)System.Windows.Application.Current.Resources[key];

    public FaceRow Row { get; } = row;
    public long Id => Row.Id;
    public string Name => Row.DisplayName;
    public string Family => Row.Family;
    public string PostScriptName => Row.PostScriptName;
    public string FilePath => Row.FilePath;
    public int FaceIndex => Row.FaceIndex;
    public string Foundry => Row.Foundry;
    public string Version => Row.Version;
    public string Classification => Row.Classification;
    public string Library => libraryName;

    public string Format => Row.Format switch
    {
        FontFormat.TrueType => Row.IsCollection ? "TrueType collection" : "TrueType",
        FontFormat.OpenTypeTT => Row.IsVariable ? "OpenType variable" : "OpenType TT",
        FontFormat.OpenTypePS => Row.IsVariable ? "OpenType variable" : "OpenType PS",
        FontFormat.PostScriptType1 => "PostScript Type 1",
        _ => "",
    };

    public string PreviewFallback => Row.Missing ? "File is missing" : "Preview not available";

    // Used when WPF cannot open the file itself (Type 1 fonts and Adobe's extension-less files).
    public string GdiSource => Row.Missing ? "" : WBFonts.Core.Activation.ActivationService.ActivationString(Row.FilePath, Row.CompanionPath);
    /// <summary>Names GDI may know the face by, most likely first, separated by '|'.</summary>
    public string GdiFamily => string.Join('|', new[] { Row.GdiFamily, Row.Family, Row.FullName, Row.PostScriptName }.Where(n => n.Length > 0));
    public int GdiWeight => Row.Weight;
    public bool GdiItalic => Row.IsItalic;

    // Segoe MDL2 glyphs: filled circle, half circle, lock, warning, hollow circle.
    public string StatusGlyph => Row.Missing ? "" : Row.Activation switch
    {
        ActivationMode.Permanent => "",
        ActivationMode.Temporary => "",
        ActivationMode.External => "",
        _ => "",
    };

    public Brush StatusBrush => Themed(Row.Missing ? "CautionBrush" : Row.Activation switch
    {
        ActivationMode.Permanent => "GoodBrush",
        ActivationMode.Temporary => "AccentInkBrush",
        ActivationMode.External => "MutedBrush",
        _ => "OutlineStrongBrush",
    });

    public string StatusText => Row.Missing ? "File is missing" : Row.Activation switch
    {
        ActivationMode.Permanent => "Active — stays active after restart",
        ActivationMode.Temporary => "Active until you sign out or restart",
        ActivationMode.External => Row.ExternalState.Length > 0 ? Row.ExternalState : "Active",
        _ => Row.ExternalState.Length > 0 ? Row.ExternalState : "Not active",
    };

    public string StarGlyph => Row.Favorite ? "" : "";
    public Brush StarBrush => Themed(Row.Favorite ? "AccentInkBrush" : "OutlineStrongBrush");
}

/// <summary>A Google Fonts family as one row of the catalogue.</summary>
public sealed class GoogleItem(GoogleFamily family)
{
    public GoogleFamily Family { get; } = family;
    public string Name => Family.Family;
    public string Category => Family.Category;
    public string Styles => Family.IsVariable ? $"{Family.StyleCount} · variable" : Family.StyleCount.ToString();
    public string Subsets => Family.Subsets;
    public string Updated => Family.LastModified;
    public string Status => Family.Installed ? "Downloaded" : "";
}
