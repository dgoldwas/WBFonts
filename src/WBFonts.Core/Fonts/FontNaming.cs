using System.Text.RegularExpressions;

namespace WBFonts.Core.Fonts;

/// <summary>The names a font carries for one face: Windows (IDs 1/2), typographic (IDs 16/17), full (4) and PostScript (6).</summary>
public sealed record FontNames(string Family, string Style, string TypoFamily, string TypoStyle, string FullName, string PostScriptName, bool Bold);

/// <summary>
/// Works out a face's Windows names from its typographic family and style, by the usual rule: Regular, Italic, Bold and
/// Bold Italic share the family name and are told apart by the style; any other weight or width is a family of its own
/// ("Badhouse Light" / Regular).
/// </summary>
public static class FontNaming
{
    public static FontNames Derive(string typoFamily, string typoStyle, bool italic, string? keepPostScriptName)
    {
        typoFamily = typoFamily.Trim();
        typoStyle = typoStyle.Trim();
        if (typoStyle.Length == 0) typoStyle = italic ? "Italic" : "Regular";
        string weightPart = Regex.Replace(typoStyle, @"\b(Italic|Oblique)\b", "", RegexOptions.IgnoreCase);
        weightPart = Regex.Replace(weightPart, @"\s+", " ").Trim();
        if (weightPart.Equals("Roman", StringComparison.OrdinalIgnoreCase) || weightPart.Equals("Regular", StringComparison.OrdinalIgnoreCase)) weightPart = "";
        bool bold = weightPart.Equals("Bold", StringComparison.OrdinalIgnoreCase);
        string family = weightPart.Length == 0 || bold ? typoFamily : $"{typoFamily} {weightPart}";
        string style = (bold, italic) switch { (true, true) => "Bold Italic", (true, false) => "Bold", (false, true) => "Italic", _ => "Regular" };
        string full = typoStyle.Equals("Regular", StringComparison.OrdinalIgnoreCase) ? typoFamily : $"{typoFamily} {typoStyle}";
        string ps = keepPostScriptName is { Length: > 0 } keep ? keep : PostScriptNameFor(typoFamily, typoStyle);
        return new FontNames(family, style, typoFamily, typoStyle, full, ps, bold);
    }

    /// <summary>A PostScript name for a family and style: "Badhouse Light Italic" gives "Badhouse-LightItalic".</summary>
    public static string PostScriptNameFor(string family, string style)
    {
        static string Clean(string s) => new(s.Where(c => c is > ' ' and < (char)127 && "[](){}<>/%".IndexOf(c) < 0).ToArray());
        string f = Clean(family), s = Clean(style);
        string ps = s.Length == 0 ? f : $"{f}-{s}";
        if (ps.Length == 0) ps = "Untitled";
        return ps.Length > 63 ? ps[..63] : ps;
    }
}
