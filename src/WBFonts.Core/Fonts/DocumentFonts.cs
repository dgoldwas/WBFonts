using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace WBFonts.Core.Fonts;

/// <summary>A font a document uses, as the document names it: its PostScript name, or its family and style, or both.</summary>
public sealed record DocumentFont(string? PostScriptName, string? Family, string? Style)
{
    public string Display => PostScriptName ?? $"{Family} {Style}".Trim();
}

/// <summary>
/// Reads the fonts an Adobe document uses, without the app: InDesign (.indd, .idml), Illustrator (.ai), Photoshop
/// (.psd, .psb), and PDF and EPS files that carry the same metadata. Names come from what the apps write into the file:
/// the XMP font list (InDesign, Illustrator, PDF), the font list of an IDML package narrowed to what its text uses,
/// and the font sets of Photoshop's text layers.
/// </summary>
public static partial class DocumentFonts
{
    public static readonly string[] Extensions = { ".indd", ".idml", ".ai", ".psd", ".psb", ".pdf", ".eps" };

    public static bool IsDocument(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<DocumentFont> Read(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        var fonts = ext == ".idml" ? ReadIdml(path) : ReadBinary(path, ext is ".psd" or ".psb");
        // One entry per font; Adobe's invisible-character font is not a real font.
        return fonts.Where(f => !(f.PostScriptName ?? "").StartsWith("AdobeInvisFont", StringComparison.OrdinalIgnoreCase))
            .GroupBy(f => (f.PostScriptName ?? $"{f.Family}|{f.Style}").ToLowerInvariant())
            .Select(g => g.First())
            .OrderBy(f => f.Display, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Strips the "ABCDEF+" prefix PDF files put on subset fonts.</summary>
    private static string CleanPs(string name)
    {
        name = WebUtility.HtmlDecode(name.Trim());
        return name.Length > 7 && name[6] == '+' && name[..6].All(char.IsUpper) ? name[7..] : name;
    }

    // ---- XMP (InDesign, Illustrator, PDF) and Photoshop text layers -------------------------

    private static List<DocumentFont> ReadBinary(string path, bool photoshop)
    {
        var info = new FileInfo(path);
        if (info.Length > 1L << 31) throw new IOException("The file is too large to read.");
        byte[] d = File.ReadAllBytes(path);
        var fonts = new List<DocumentFont>();
        string latin = Encoding.Latin1.GetString(d);

        // XMP: <xmpTPg:Fonts><rdf:Bag><rdf:li …> with stFnt fields as elements or attributes.
        foreach (Match bag in XmpFonts().Matches(latin))
        {
            foreach (Match li in XmpItem().Matches(bag.Value))
            {
                string Field(string name)
                {
                    var m = Regex.Match(li.Value, $@"stFnt:{name}(?:=""([^""]*)""|>([^<]*)<)");
                    return m.Success ? Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)) : "";
                }
                string ps = Field("fontName"), family = Field("fontFamily"), face = Field("fontFace");
                if (ps.Length + family.Length > 0)
                    fonts.Add(new DocumentFont(ps.Length > 0 ? CleanPs(ps) : null, family.Length > 0 ? WebUtility.HtmlDecode(family) : null, face.Length > 0 ? WebUtility.HtmlDecode(face) : null));
            }
        }

        // EPS and older Illustrator files: %%DocumentFonts: / %%DocumentNeededFonts: comment lines.
        foreach (Match m in DscFonts().Matches(latin))
            foreach (string name in m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (name != "(atend)") fonts.Add(new DocumentFont(CleanPs(name), null, null));

        if (photoshop)
        {
            // Type layer engine data: /FontSet [ << /Name (þÿ…UTF-16…) /Script 0 … >> ].
            foreach (Match m in EngineDataName().Matches(latin))
            {
                byte[] raw = Encoding.Latin1.GetBytes(m.Groups[1].Value);
                var unescaped = new List<byte>(raw.Length);
                for (int i = 0; i < raw.Length; i++) unescaped.Add(raw[i] == (byte)'\\' && i + 1 < raw.Length ? raw[++i] : raw[i]);
                string name = Encoding.BigEndianUnicode.GetString(unescaped.ToArray()).Trim('\0', ' ');
                if (name.Length > 0) fonts.Add(new DocumentFont(CleanPs(name), null, null));
            }
            // Text layer descriptors: fontPostScriptName as a Unicode string.
            foreach (Match m in DescriptorPsName().Matches(latin))
            {
                string name = Encoding.BigEndianUnicode.GetString(Encoding.Latin1.GetBytes(m.Groups[1].Value)).Trim('\0', ' ');
                if (name.Length > 0) fonts.Add(new DocumentFont(CleanPs(name), null, null));
            }
        }
        return fonts;
    }

    [GeneratedRegex(@"<xmpTPg:Fonts>.*?</xmpTPg:Fonts>", RegexOptions.Singleline)] private static partial Regex XmpFonts();
    [GeneratedRegex(@"<rdf:li\b.*?(?:/>|</rdf:li>)", RegexOptions.Singleline)] private static partial Regex XmpItem();
    [GeneratedRegex(@"%%Document(?:Needed|Supplied)?Fonts:\s*([^\r\n]*)")] private static partial Regex DscFonts();
    [GeneratedRegex(@"/Name \(\xFE\xFF((?:\\.|[^\\)]){2,400})\)\s*/Script", RegexOptions.Singleline)] private static partial Regex EngineDataName();
    [GeneratedRegex(@"fontPostScriptNameTEXT.{4}((?:\x00[\x20-\x7E]){2,100})", RegexOptions.Singleline)] private static partial Regex DescriptorPsName();

    // ---- IDML -------------------------------------------------------------------------------

    /// <summary>
    /// An IDML package's Resources/Fonts.xml also lists fonts the document does not use (InDesign's default family, in
    /// every style). The list is narrowed to the families named by AppliedFont in its stories, spreads and styles. Styles
    /// are not narrowed: the text does not always name each style it uses, and a missing font is worse than an extra one.
    /// </summary>
    private static List<DocumentFont> ReadIdml(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var fontsXml = zip.GetEntry("Resources/Fonts.xml") ?? throw new InvalidDataException("This IDML package has no font list.");
        string fonts;
        using (var r = new StreamReader(fontsXml.Open())) fonts = r.ReadToEnd();
        var listed = new List<DocumentFont>();
        foreach (Match m in IdmlFont().Matches(fonts))
        {
            string Attr(string name) { var a = Regex.Match(m.Value, $@"\b{name}=""([^""]*)"""); return a.Success ? WebUtility.HtmlDecode(a.Groups[1].Value) : ""; }
            string ps = Attr("PostScriptName"), family = Attr("FontFamily"), style = Attr("FontStyleName");
            if (ps.Length > 0 && ps != "$ID/") listed.Add(new DocumentFont(ps, family.Length > 0 ? family : null, style.Length > 0 ? style : null));
        }

        var families = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                                                  && (e.FullName.StartsWith("Stories/") || e.FullName.StartsWith("Resources/Styles")
                                                      || e.FullName.StartsWith("MasterSpreads/") || e.FullName.StartsWith("Spreads/"))))
        {
            string xml;
            using (var r = new StreamReader(entry.Open())) xml = r.ReadToEnd();
            foreach (Match m in AppliedFont().Matches(xml)) families.Add(WebUtility.HtmlDecode(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value));
        }
        families.RemoveWhere(f => f.StartsWith("$ID/", StringComparison.Ordinal));
        if (families.Count == 0) return listed;
        var used = listed.Where(f => f.Family is not null && families.Contains(f.Family)).ToList();
        return used.Count > 0 ? used : listed;
    }

    [GeneratedRegex(@"<Font\s[^>]*>")] private static partial Regex IdmlFont();
    [GeneratedRegex(@"<AppliedFont type=""string"">([^<]*)</AppliedFont>|\bAppliedFont=""([^""]*)""")] private static partial Regex AppliedFont();
}
