namespace WBFonts.Core.Fonts;

/// <summary>Outline/container technology of a face.</summary>
public enum FontFormat
{
    Unknown = 0,
    TrueType = 1,        // sfnt with glyf outlines, .ttf
    OpenTypeTT = 2,      // sfnt with glyf outlines and OpenType layout, usually .ttf/.otf
    OpenTypePS = 3,      // sfnt with CFF/CFF2 outlines
    PostScriptType1 = 4, // .pfb (+ .pfm)
}

/// <summary>Metadata read from one face inside a font file.</summary>
public sealed record FontFaceInfo
{
    public required string FilePath { get; init; }
    public int FaceIndex { get; init; }
    public int FaceCount { get; init; } = 1;
    public string PostScriptName { get; init; } = "";
    public string Family { get; init; } = "";
    public string Style { get; init; } = "Regular";
    public string FullName { get; init; } = "";
    /// <summary>Legacy four-style family (name ID 1), the name GDI apps group by.</summary>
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
    public bool IsColor { get; init; }
    public int Weight { get; init; } = 400;
    public int Width { get; init; } = 5;
    public int GlyphCount { get; init; }
    public int UnitsPerEm { get; init; }
    /// <summary>OS/2 fsType embedding permissions, or -1 when absent.</summary>
    public int EmbeddingFlags { get; init; } = -1;
    /// <summary>Stable identity of this face's content; equal fingerprints mean identical font data.</summary>
    public string Fingerprint { get; init; } = "";
    /// <summary>Companion metrics file for Type 1 fonts (.pfm), when found.</summary>
    public string? CompanionPath { get; init; }
    /// <summary>Unicode ranges covered, as inclusive (start, end) pairs.</summary>
    public IReadOnlyList<(int Start, int End)> UnicodeRanges { get; init; } = Array.Empty<(int, int)>();

    public string FormatLabel => Format switch
    {
        FontFormat.TrueType => IsCollection ? "TrueType Collection" : "TrueType",
        FontFormat.OpenTypeTT => IsCollection ? "OpenType Collection" : "OpenType - TT",
        FontFormat.OpenTypePS => "OpenType - PS",
        FontFormat.PostScriptType1 => "PostScript Type 1",
        _ => "Unknown",
    };
}

/// <summary>Raised when a file is not a font or is too damaged to read.</summary>
public sealed class FontParseException(string message) : Exception(message);
