namespace WBFonts.Core.Fonts;

/// <summary>
/// Assigns a starting classification from what the font declares about itself. It is a first guess
/// from names and flags, not an analysis of the outlines; users can change it per face.
/// </summary>
public static class Classifier
{
    public static readonly string[] All =
        { "Sans serif", "Serif", "Slab serif", "Script", "Handwriting", "Display", "Monospaced", "Blackletter", "Symbol", "Unclassified" };

    public static string Classify(FontFaceInfo f)
    {
        if (f.IsSymbol) return "Symbol";
        string n = (f.Family + " " + f.FullName).ToLowerInvariant();
        if (ContainsAny(n, "dingbat", "symbol", "icons", "wingding", "webding", "ornament", "emoji")) return "Symbol";
        if (f.IsMonospace || ContainsAny(n, " mono", "monospace", "courier", "consol", " code")) return "Monospaced";
        if (ContainsAny(n, "blackletter", "fraktur", "gothic text", "old english", "textura")) return "Blackletter";
        if (ContainsAny(n, "script", "brush", "calligraph", "cursive")) return "Script";
        if (ContainsAny(n, "hand", "marker", "comic")) return "Handwriting";
        if (ContainsAny(n, "slab", "egyptian", "clarendon", "rockwell")) return "Slab serif";
        if (ContainsAny(n, "sans", "grotesk", "grotesque", "gothic", "helvet", "arial", "futura", "univers")) return "Sans serif";
        if (ContainsAny(n, "serif", "garamond", "caslon", "baskerville", "bodoni", "didot", "times", "roman", "minion")) return "Serif";
        if (ContainsAny(n, "display", "poster", "stencil", "inline", "outline", "shadow")) return "Display";
        return "Unclassified";
    }

    /// <summary>Maps a Google Fonts category onto the same vocabulary.</summary>
    public static string FromGoogleCategory(string category) => category.ToLowerInvariant() switch
    {
        "sans serif" => "Sans serif",
        "serif" => "Serif",
        "slab serif" => "Slab serif",
        "handwriting" => "Handwriting",
        "display" => "Display",
        "monospace" => "Monospaced",
        _ => "Unclassified",
    };

    private static bool ContainsAny(string haystack, params string[] needles) => needles.Any(haystack.Contains);
}
