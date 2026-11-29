using WBFonts.Core.Fonts;

namespace WBFonts.Core.Data;

public enum LibraryKind { Local, System, Adobe, Google }

/// <summary>Where a font file lives and who owns it.</summary>
public enum StorageKind
{
    Vault,    // copied into the WBFonts vault; WBFonts owns the file
    InPlace,  // referenced where the user keeps it
    System,   // installed in Windows; read-only here
    Adobe,    // synced by Adobe Creative Cloud; read-only here
}

/// <summary>Activation state of a font file. A file's faces always share one state.</summary>
public enum ActivationMode
{
    Inactive = 0,
    Temporary = 1, // until sign-out or restart
    Permanent = 2, // re-applied at every sign-in
    External = 3,  // made active by Windows or Adobe, not by WBFonts
}

public sealed record Library(long Id, string Name, LibraryKind Kind, int FaceCount = 0)
{
    /// <summary>The library's id on every computer that shares it; <see cref="Id"/> is only this catalogue's.</summary>
    public string Uid { get; init; } = "";
}

public sealed record FontSet(long Id, long LibraryId, long? ParentId, string Name, string? AppPath, int FaceCount = 0)
{
    public string Uid { get; init; } = "";
}

public sealed record SmartSet(long Id, string Name, FaceQuery Query, bool BuiltIn)
{
    public string Uid { get; init; } = "";
}

public sealed record Tag(long Id, string Name);

/// <summary>A face joined with its file, as shown in lists.</summary>
public sealed record FaceRow
{
    public long Id { get; init; }
    public long FileId { get; init; }
    public long LibraryId { get; init; }
    public string FilePath { get; init; } = "";
    public string? CompanionPath { get; init; }
    public int FaceIndex { get; init; }
    public StorageKind Storage { get; init; }
    public ActivationMode Activation { get; init; }
    public bool Missing { get; init; }
    public string PostScriptName { get; init; } = "";
    public string Family { get; init; } = "";
    public string Style { get; init; } = "";
    public string FullName { get; init; } = "";
    public string GdiFamily { get; init; } = "";
    public string Version { get; init; } = "";
    public string Foundry { get; init; } = "";
    public string Designer { get; init; } = "";
    public string Copyright { get; init; } = "";
    public FontFormat Format { get; init; }
    public bool IsCollection { get; init; }
    public bool IsVariable { get; init; }
    public bool IsItalic { get; init; }
    public bool IsMonospace { get; init; }
    public bool IsSymbol { get; init; }
    public int Weight { get; init; }
    public int Width { get; init; }
    public int GlyphCount { get; init; }
    public string Fingerprint { get; init; } = "";
    public string Classification { get; init; } = "";
    public bool Favorite { get; init; }
    public string Comment { get; init; } = "";
    public DateTime DateAdded { get; init; }
    /// <summary>Adobe font id or Google family name for faces that came from those services.</summary>
    public string SourceId { get; init; } = "";
    /// <summary>Extra state reported by the owning service, e.g. "Adobe apps only".</summary>
    public string ExternalState { get; init; } = "";
    /// <summary>The font file was corrected in WBFonts, and the original is kept so it can be put back.</summary>
    public bool Corrected { get; init; }

    public bool IsActive => Activation != ActivationMode.Inactive;
    public bool IsReadOnly => Storage is StorageKind.System or StorageKind.Adobe;
    public string DisplayName => string.IsNullOrEmpty(Style) ? Family : $"{Family} {Style}";
}

/// <summary>Filter for face lists; also the stored form of a smart search.</summary>
/// <summary>Which part of a font a text search looks in.</summary>
public enum SearchField
{
    All, Name, PostScriptName, Family, Style, Foundry, Classification, Type, Tags, Notes,
}

public sealed record FaceQuery
{
    public long? LibraryId { get; init; }
    public long? SetId { get; init; }
    public bool IncludeChildSets { get; init; } = true;
    /// <summary>With <see cref="LibraryId"/>: also the Windows, Adobe and Google fonts the library links to.</summary>
    public bool IncludeLinks { get; init; }
    public string? Text { get; init; }
    /// <summary>Where <see cref="Text"/> is looked for; every field by default.</summary>
    public SearchField SearchIn { get; init; }
    public bool? Active { get; init; }
    public bool? Favorite { get; init; }
    public bool DuplicatesOnly { get; init; }
    public bool ProblemsOnly { get; init; }
    public int? AddedWithinDays { get; init; }
    public FontFormat? Format { get; init; }
    public string? Classification { get; init; }
    public string? Tag { get; init; }
    public string? Foundry { get; init; }
    public bool? Variable { get; init; }
    public bool? Monospace { get; init; }
    public LibraryKind? LibraryKind { get; init; }
    /// <summary>Hides Windows and Adobe fonts, keeping only fonts held in WBFonts libraries.</summary>
    public bool ManagedOnly { get; init; }
    /// <summary>Only fonts whose files were corrected in WBFonts.</summary>
    public bool CorrectedOnly { get; init; }
}

/// <summary>The original of a corrected font file, kept so the correction can be undone.</summary>
public sealed record FileOriginal(long FileId, string OriginalPath, string BackupPath, IReadOnlyList<string> OriginalFingerprints, DateTime Made);

/// <summary>The names a face had before it was corrected, so documents that use them still find it.</summary>
public sealed record FaceAlias(long FaceId, string PostScriptName, string Family, string GdiFamily, string Style, string FullName);

/// <summary>
/// A Google Fonts family from the catalogue. <see cref="Styles"/> lists its styles as Google names them ("400", "400i", "700"),
/// <see cref="Axes"/> its variable axes ("wght 100-900"), and <see cref="Designers"/> who made it.
/// </summary>
public sealed record GoogleFamily(
    string Family, string Category, int StyleCount, string Subsets, int Popularity,
    string LastModified, bool IsVariable, bool Installed,
    string Styles = "", string Designers = "", string Axes = "", string DateAdded = "")
{
    public IReadOnlyList<string> StyleKeys => Styles.Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The style that stands for the family: regular when it has one, else the first it has (some are italic only).</summary>
    public string? RegularStyle => StyleKeys.Contains("400") ? "400" : StyleKeys.FirstOrDefault();

    private static readonly string[] WeightNames = { "Thin", "ExtraLight", "Light", "Regular", "Medium", "SemiBold", "Bold", "ExtraBold", "Black" };

    /// <summary>Google's name for a style key: "400" Regular, "400i" Italic, "700i" Bold Italic.</summary>
    public static string StyleName(string key)
    {
        bool italic = key.EndsWith('i');
        string name = int.TryParse(key.TrimEnd('i'), out int w) && w is >= 100 and <= 900 && w % 100 == 0 ? WeightNames[w / 100 - 1] : key.TrimEnd('i');
        if (!italic) return name;
        return name == "Regular" ? "Italic" : name + " Italic";
    }
}
