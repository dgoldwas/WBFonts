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
    /// <summary>A Find similar search: the font the list is ranked against.</summary>
    public FaceRow? SimilarTo { get; init; }
    public ObservableCollection<NavNode> Children { get; } = new();
    public bool IsHeader => Kind == NavKind.Header;
    /// <summary>Shows a "+" button after the title, such as New library on the Libraries heading.</summary>
    public string AddTip { get; init; } = "";
    public bool HasAdd => AddTip.Length > 0;
    /// <summary>The "+" shows only while the row is pointed at or selected (libraries and sets); headings always show theirs.</summary>
    public bool AddOnHover { get; init; }
    public bool AddAlways => HasAdd && !AddOnHover;

    private bool _expanded = true, _selected, _dropTarget;
    public bool IsExpanded { get => _expanded; set { _expanded = value; Notify(nameof(IsExpanded)); } }
    private bool _editing;
    private string _editText = "";
    /// <summary>True while the row's name is being edited in place.</summary>
    public bool IsEditing { get => _editing; set { if (_editing == value) return; _editing = value; Notify(nameof(IsEditing)); } }
    public string EditText { get => _editText; set { _editText = value; Notify(nameof(EditText)); } }

    /// <summary>True while fonts are dragged over this row and dropping them here would do something.</summary>
    public bool IsDropTarget { get => _dropTarget; set { if (_dropTarget == value) return; _dropTarget = value; Notify(nameof(IsDropTarget)); } }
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
        ActivationMode.Permanent => "Permanent: stays active after restart",
        ActivationMode.Temporary => "Temporary: active until you sign out or restart",
        ActivationMode.External => Row.ExternalState.Length > 0 ? Row.ExternalState : "Active",
        _ => Row.ExternalState.Length > 0 ? Row.ExternalState : "Not active",
    };

    public string StarGlyph => Row.Favorite ? "" : "";
    /// <summary>A small star shows after the name of a favourite.</summary>
    /// <summary>True when the row is a Windows, Adobe or Google font shown in one of the user's libraries by a link.</summary>
    public bool IsLink { get; init; }
    public System.Windows.Visibility LinkVisibility => IsLink ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public string LinkTip => $"Linked from {Library}. The font stays there; this library only refers to it.";
    public System.Windows.Visibility CorrectedVisibility => Row.Corrected ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility FavoriteVisibility => Row.Favorite ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    /// <summary>
    /// In Duplicates, where the font's other copies are ("Also in Adobe Fonts"), so a twin hidden by the source filter
    /// is still named. Empty elsewhere.
    /// </summary>
    public string DuplicateNote => DuplicateLibraries.Count == 0 ? "" : "Also in " + string.Join(", ", DuplicateLibraries);
    public IReadOnlyList<string> DuplicateLibraries { get; set; } = Array.Empty<string>();
    /// <summary>Every other copy: where it is, its version and its file.</summary>
    public string DuplicateTip { get; set; } = "";
    public System.Windows.Visibility DuplicateVisibility => DuplicateLibraries.Count > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    /// <summary>Styles listed under a family heading are indented.</summary>
    public System.Windows.Thickness NameMargin => new(Group is null ? 2 : 16, 0, 12, 0);

    // The state dot: filled when active, hollow when not. Accent for WBFonts activations, green when permanent,
    // grey when Windows or Adobe made it active, amber when the file is missing.
    public Brush DotFill => Row.Missing ? Themed("CautionBrush") : Row.Activation switch
    {
        ActivationMode.Permanent => Themed("GoodBrush"),
        ActivationMode.Temporary => Themed("AccentInkBrush"),
        ActivationMode.External => Themed("MutedBrush"),
        _ => Brushes.Transparent,
    };
    public Brush DotStroke => Row.IsActive || Row.Missing ? DotFill : Themed("OutlineStrongBrush");
    public Brush StarBrush => Themed(Row.Favorite ? "AccentInkBrush" : "OutlineStrongBrush");

    // ---- the family page -------------------------------------------------------

    public string Style => Row.Style.Length > 0 ? Row.Style : "Regular";
    /// <summary>"Style // version", shown after the name of each style.</summary>
    public string StyleLine => Row.Version.Length > 0 ? $"// {Style} // {Row.Version}" : $"// {Style}";

    /// <summary>The words on the activation pill.</summary>
    public string StateLabel => Row.Missing ? "Missing" : Row.Activation switch
    {
        ActivationMode.Permanent => "Permanent",
        ActivationMode.Temporary => "Temporary",
        ActivationMode.External => "Active", // the lock and the note under the preview say who controls it
        _ => Row.ExternalState.Length > 0 ? Row.ExternalState : "Inactive",
    };

    /// <summary>A lock for fonts Windows or Adobe control; otherwise the same dot as the status column.</summary>
    public string StateGlyph => Row.IsReadOnly ? "" : StatusGlyph;
    public bool CanToggle => !Row.IsReadOnly && !Row.Missing;
    public string StateTip => Row.Storage switch
    {
        StorageKind.Adobe => "Adobe Creative Cloud controls this font; right-click it and choose Deactivate in Adobe Fonts to switch it off on fonts.adobe.com",
        StorageKind.System => "Installed in Windows; use \"Turn off in Windows\" to switch it off",
        _ => Row.Missing ? "The font file is missing" : Row.IsActive ? "Click to deactivate" : "Click to activate until you sign out or restart",
    };

    /// <summary>Where the style comes from, shown under its preview.</summary>
    public string LocationNote => Row.Storage switch
    {
        StorageKind.Adobe => "Adobe Fonts contains this font.",
        StorageKind.System => "Installed in Windows.",
        StorageKind.Vault => $"In {Library} · stored in the WBFonts vault.",
        _ => $"In {Library} · {Row.FilePath}",
    };

    // ---- the Specimens view ----------------------------------------------------

    /// <summary>The caption beside the name: classification and foundry, whichever are known.</summary>
    public string SpecimenMeta => string.Join(" · ", new[] { Classification.Equals("Unclassified", StringComparison.OrdinalIgnoreCase) ? "" : Classification, Foundry }
        .Where(s => s.Length > 0));

    /// <summary>Shown at the end of the caption while the activation choices are hidden; blank for a font that isn't active.</summary>
    public string SpecimenState => Row.Missing ? "File is missing" : Row.Activation switch
    {
        ActivationMode.Permanent => "Permanent",
        ActivationMode.Temporary => "Temporary",
        ActivationMode.External => Row.ExternalState.Length > 0 ? Row.ExternalState : "Active",
        _ => Row.ExternalState,
    };

    // The activation choice the font is in is marked "on", which fills it with the accent.
    public string TemporaryPill => Row.Activation == ActivationMode.Temporary ? "on" : "";
    public string PermanentPill => Row.Activation == ActivationMode.Permanent ? "on" : "";
    public string InactivePill => Row.Activation == ActivationMode.Inactive ? "on" : "";
    /// <summary>Windows, Adobe and missing fonts have no activation choices; their state dot says why.</summary>
    public System.Windows.Visibility ToggleVisibility => CanToggle ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    /// <summary>The family this row is shown under when the list is grouped by family; the list groups on this object.</summary>
    public FamilyGroup? Group { get; set; }
}

/// <summary>One style on the family page's Styles tab; the one being looked at is marked.</summary>
public sealed record StyleEntry(FaceItem Face, bool IsCurrent);

/// <summary>One labelled value on the family page's Info tab. Chips are shown as outlined pills (style, foundry, tags).</summary>
public sealed record InfoFact(string Label, string Value, IReadOnlyList<string>? Chips = null)
{
    public bool HasChips => Chips is { Count: > 0 };
}

/// <summary>A font family as the heading of a group of rows in the font list.</summary>
public sealed class FamilyGroup(string name, IReadOnlyList<FaceItem> faces) : INotifyPropertyChanged
{
    public string Name { get; } = name;
    public IReadOnlyList<FaceItem> Faces { get; } = faces;

    /// <summary>The family's name, which is also what screen readers announce for its heading.</summary>
    public override string ToString() => Name;

    /// <summary>The style shown in the heading's preview: the upright face closest to Regular.</summary>
    public FaceItem Representative { get; } = faces
        .OrderBy(f => f.Row.IsItalic ? 1 : 0).ThenBy(f => Math.Abs(f.Row.Weight - 400)).ThenBy(f => Math.Abs(f.Row.Width - 5)).First();

    public string Summary
    {
        get
        {
            int active = Faces.Count(f => f.Row.IsActive);
            string libraries = string.Join(", ", Faces.Select(f => f.Library).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
            return $"{Faces.Count:N0} {(Faces.Count == 1 ? "style" : "styles")}"
                   + (active == 0 ? "" : active == Faces.Count ? " · all active" : $" · {active:N0} active")
                   + (libraries.Length > 0 ? " · " + libraries : "");
        }
    }

    /// <summary>"40 styles · 10 active", under the family name.</summary>
    public string Meta
    {
        get
        {
            int active = Faces.Count(f => f.Row.IsActive);
            return $"{Faces.Count:N0} {(Faces.Count == 1 ? "style" : "styles")}"
                   + (active == 0 ? "" : active == Faces.Count ? " · all active" : $" · {active:N0} active")
                   + (Faces.All(f => f.IsLink) ? $" · linked from {Faces[0].Library}" : "")
                   + (DuplicateLibraries.Length > 0 ? " · also in " + DuplicateLibraries : "");
        }
    }

    /// <summary>In Duplicates, where the family's styles have other copies.</summary>
    private string DuplicateLibraries => Joined(Faces.SelectMany(f => f.DuplicateLibraries.Select(l => System.Text.RegularExpressions.Regex.Replace(l, @" \(\d+\)$", ""))));

    private static string Joined(IEnumerable<string> values) =>
        string.Join(", ", values.Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
    public string Format => Joined(Faces.Select(f => f.Format));
    public string Foundry => Joined(Faces.Select(f => f.Foundry));
    public string Library => Joined(Faces.Select(f => f.Library));

    // The state dot, in the same colours as each style's dot: green Permanent, accent Temporary, grey for Windows or
    // Adobe, empty when off. When every style is in the same state it is one solid dot; otherwise it is split into a
    // slice per state, left to right, with the empty part last: half green for some Permanent and some off, half accent
    // for some Temporary and some off, green and accent for a mix of Permanent and Temporary.
    public int ActiveCount => Faces.Count(f => f.Row.IsActive);

    private static readonly ActivationMode[] DotOrder =
        { ActivationMode.Permanent, ActivationMode.Temporary, ActivationMode.External, ActivationMode.Inactive };
    private List<(ActivationMode Mode, int Count)> States =>
        DotOrder.Select(m => (m, Faces.Count(f => f.Row.Activation == m))).Where(x => x.Item2 > 0).ToList();

    private static Brush ModeBrush(ActivationMode mode) => mode switch
    {
        ActivationMode.Permanent => Res("GoodBrush"),
        ActivationMode.Temporary => Res("AccentInkBrush"),
        ActivationMode.External => Res("MutedBrush"),
        _ => Brushes.Transparent,
    };

    public string StateText
    {
        get
        {
            var states = States;
            string Word(ActivationMode m) => m switch
            {
                ActivationMode.Permanent => "Permanent", ActivationMode.Temporary => "Temporary",
                ActivationMode.External => "active through Windows or Adobe", _ => "not active",
            };
            if (states.Count == 1) return states[0].Mode == ActivationMode.Inactive ? "None active" : "All " + Word(states[0].Mode);
            return string.Join(", ", states.Select(s => $"{s.Count:N0} {Word(s.Mode)}"));
        }
    }

    public Brush DotStroke
    {
        get
        {
            var first = States.FirstOrDefault(s => s.Mode != ActivationMode.Inactive);
            return first.Count == 0 ? Res("OutlineStrongBrush") : ModeBrush(first.Mode);
        }
    }

    public Brush DotFill
    {
        get
        {
            var states = States;
            if (states.Count == 1) return ModeBrush(states[0].Mode);
            var slices = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 0) };
            for (int i = 0; i < states.Count; i++)
            {
                var color = ModeBrush(states[i].Mode) is SolidColorBrush solid ? solid.Color : Colors.Transparent;
                slices.GradientStops.Add(new GradientStop(color, (double)i / states.Count));
                slices.GradientStops.Add(new GradientStop(color, (double)(i + 1) / states.Count));
            }
            slices.Freeze();
            return slices;
        }
    }
    private static Brush Res(string key) => (Brush)System.Windows.Application.Current.Resources[key];

    // Filled circle when any style is active (muted when only some are), hollow when none is.
    public string StatusGlyph => Faces.Any(f => f.Row.IsActive) ? "" : "";
    public Brush StatusBrush => (Brush)System.Windows.Application.Current.Resources[
        Faces.All(f => f.Row.IsActive) ? "AccentInkBrush" : Faces.Any(f => f.Row.IsActive) ? "MutedBrush" : "OutlineStrongBrush"];

    private bool _expanded, _selected;
    public bool IsExpanded { get => _expanded; set { if (_expanded == value) return; _expanded = value; Notify(nameof(IsExpanded)); } }
    /// <summary>True while every style of the family is selected in the list.</summary>
    public bool IsSelected { get => _selected; set { if (_selected == value) return; _selected = value; Notify(nameof(IsSelected)); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>
/// One row of the Google Fonts catalogue: a family, or (when its family is expanded) one of its styles. Style rows sit under
/// their family, indented, and show only the style's name and preview.
/// </summary>
public sealed class GoogleItem(GoogleFamily family, string? style = null) : INotifyPropertyChanged
{
    /// <summary>Where a row's sample is drawn from; set by the main window, which fetches samples as rows come into view.</summary>
    internal static Func<GoogleItem, string>? PreviewSource;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    /// <summary>The sample font file, or "" until it has been fetched (the row then shows the sentence in the interface font).</summary>
    public string PreviewPath => PreviewSource?.Invoke(this) ?? "";
    public void RefreshPreview() => Notify(nameof(PreviewPath));

    public GoogleFamily Family { get; } = family;
    /// <summary>The Google style key of a style row ("700i"); null for a family row.</summary>
    public string? Style { get; } = style;
    public bool IsStyle => Style is not null;
    /// <summary>The style a row's preview is drawn in: its own, or the family's most regular one.</summary>
    public string? PreviewStyle => Style ?? Family.RegularStyle;
    public string FamilyName => Family.Family;
    public string Name => Style is { } s ? StyleName(s) : Family.Family;
    public string Category => IsStyle ? "" : Family.Category;
    public string Styles => IsStyle ? "" : Family.IsVariable ? $"{Family.StyleCount} · variable" : Family.StyleCount.ToString();
    public string Subsets => IsStyle ? "" : Family.Subsets;
    public string Updated => IsStyle ? "" : Family.LastModified;
    public string Status => !IsStyle && Family.Installed ? "Downloaded" : "";

    private bool _expanded;
    public bool IsExpanded { get => _expanded; set { _expanded = value; Notify(nameof(IsExpanded)); } }
    public System.Windows.Visibility ExpanderVisibility =>
        !IsStyle && Family.StyleKeys.Count > 1 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Hidden;
    public System.Windows.Thickness NameMargin => new(IsStyle ? 26 : 0, 0, 0, 0);
    public System.Windows.FontWeight NameWeight => IsStyle ? System.Windows.FontWeights.Normal : System.Windows.FontWeights.SemiBold;

    public static string StyleName(string key) => GoogleFamily.StyleName(key);
}
