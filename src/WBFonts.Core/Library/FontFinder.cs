using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Library;

/// <summary>What finding one font for a document came to.</summary>
public enum FindStatus
{
    /// <summary>Found in a library and not active: activating it makes it available.</summary>
    Found,
    /// <summary>Already available: active, installed in Windows, or synced by Adobe (Adobe apps see those).</summary>
    Available,
    /// <summary>Found, but only as a Windows font that has been turned off in Windows.</summary>
    TurnedOffInWindows,
    /// <summary>Found, but its file is missing.</summary>
    FileMissing,
    NotFound,
}

public sealed record FontMatch(DocumentFont Wanted, FindStatus Status, FaceRow? Face, string How)
{
    /// <summary>Adobe apps stopped loading PostScript Type 1 fonts in 2023.</summary>
    public bool IsType1 => Face?.Format == FontFormat.PostScriptType1;
}

public sealed record DocumentActivation(IReadOnlyList<FontMatch> Matches, int Activated, IReadOnlyList<string> Problems)
{
    /// <summary>Fonts that were in no library but were found in the font folder, and added to a set before activating.</summary>
    public FolderAddition? AddedFromFontFolder { get; init; }

    /// <summary>Whether a match's face is one of those added from the font folder.</summary>
    public bool WasAdded(FontMatch m) => m.Face is not null && AddedFromFontFolder?.FaceIds.Contains(m.Face.Id) == true;

    public int Count(FindStatus s) => Matches.Count(m => m.Status == s);
}

/// <summary>
/// Finds the fonts a document names in the catalogue and activates them: by exact PostScript name, then by the name
/// with spacing, punctuation and case ignored, then by family and style. Only an exact name or family-and-style match is
/// activated; nothing is activated on a guess. Among duplicates the one already active wins, then OpenType or TrueType
/// over PostScript Type 1 (which Adobe apps no longer load), then the newest version, then one in your own libraries.
/// </summary>
public sealed class FontFinder(Database db, ActivationService activation)
{
    /// <summary>Where <see cref="ActivateFor"/> looks for fonts no library holds, when that is turned on.</summary>
    public FontFolderLookup? FontFolder { get; set; }

    private sealed record Index(Dictionary<string, List<FaceRow>> ByPs, Dictionary<string, List<FaceRow>> ByName,
        Dictionary<string, List<FaceRow>> AliasByPs, Dictionary<string, List<FaceRow>> AliasByName);

    private Index Build()
    {
        var all = db.GetFaces(new FaceQuery());
        var byPs = all.Where(f => f.PostScriptName.Length > 0).GroupBy(f => Key(f.PostScriptName)).ToDictionary(g => g.Key, g => g.ToList());
        var byName = new Dictionary<string, List<FaceRow>>();
        foreach (var f in all)
            foreach (string family in new[] { f.Family, f.GdiFamily }.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string k = Key(family) + "|" + Key(Style(f.Style));
                if (!byName.TryGetValue(k, out var list)) byName[k] = list = new List<FaceRow>();
                list.Add(f);
            }
        // The names corrected fonts had before, so documents made with them still find them.
        var byId = all.ToDictionary(f => f.Id);
        var aliasByPs = new Dictionary<string, List<FaceRow>>();
        var aliasByName = new Dictionary<string, List<FaceRow>>();
        foreach (var a in db.GetAliases())
        {
            if (!byId.TryGetValue(a.FaceId, out var face)) continue;
            Add(aliasByPs, Key(a.PostScriptName), face);
            foreach (string family in new[] { a.Family, a.GdiFamily }.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                Add(aliasByName, Key(family) + "|" + Key(Style(a.Style)), face);
        }
        return new Index(byPs, byName, aliasByPs, aliasByName);
    }

    private static void Add(Dictionary<string, List<FaceRow>> map, string key, FaceRow face)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<FaceRow>();
        if (!list.Contains(face)) list.Add(face);
    }

    internal static string Key(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Style names that mean the same thing ("Roman", "Book", "Normal" and "Regular"; "Oblique" and "Italic").</summary>
    internal static string Style(string style)
    {
        string s = style.Trim();
        if (s.Length == 0 || s.Equals("Roman", StringComparison.OrdinalIgnoreCase) || s.Equals("Normal", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Book", StringComparison.OrdinalIgnoreCase) || s.Equals("Plain", StringComparison.OrdinalIgnoreCase)) return "Regular";
        return s.Replace("Oblique", "Italic", StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<FontMatch> Find(IEnumerable<DocumentFont> wanted)
    {
        var index = Build();
        var results = new List<FontMatch>();
        foreach (var w in wanted)
        {
            List<FaceRow>? candidates = null;
            string how = "";
            if (w.PostScriptName is { Length: > 0 } ps)
            {
                candidates = db.FindByPostScriptName(ps).ToList();
                how = "PostScript name";
                if (candidates.Count == 0 && index.ByPs.TryGetValue(Key(ps), out var near)) { candidates = near; how = "PostScript name (ignoring spacing and case)"; }
            }
            if ((candidates is null || candidates.Count == 0) && w.Family is { Length: > 0 } family
                && index.ByName.TryGetValue(Key(family) + "|" + Key(Style(w.Style ?? "Regular")), out var byName))
            {
                candidates = byName;
                how = "family and style";
            }
            if (candidates is null || candidates.Count == 0)
            {
                if (w.PostScriptName is { Length: > 0 } oldPs && index.AliasByPs.TryGetValue(Key(oldPs), out var aliasPs)) candidates = aliasPs;
                else if (w.Family is { Length: > 0 } oldFamily
                         && index.AliasByName.TryGetValue(Key(oldFamily) + "|" + Key(Style(w.Style ?? "Regular")), out var aliasName)) candidates = aliasName;
                how = "its name before it was corrected in WBFonts";
            }
            if (candidates is null || candidates.Count == 0) { results.Add(new FontMatch(w, FindStatus.NotFound, null, "")); continue; }

            var best = candidates
                .OrderByDescending(f => f.IsActive || f.Storage == StorageKind.Adobe)
                .ThenBy(f => f.Missing)
                .ThenBy(f => f.Format == FontFormat.PostScriptType1)
                .ThenByDescending(f => VersionNumber(f.Version))
                .ThenBy(f => f.IsReadOnly)
                .First();
            var status = best.IsActive || best.Storage == StorageKind.Adobe ? FindStatus.Available
                : best.Missing ? FindStatus.FileMissing
                : best.Storage == StorageKind.System ? FindStatus.TurnedOffInWindows
                : FindStatus.Found;
            results.Add(new FontMatch(w, status, best, how));
        }
        return results;
    }

    internal static double VersionNumber(string v)
    {
        var m = System.Text.RegularExpressions.Regex.Match(v, @"\d+(\.\d+)?");
        return m.Success && double.TryParse(m.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : 0;
    }

    /// <summary>
    /// Finds a document's fonts and activates the ones found in your libraries that are not active. They are activated
    /// Permanent, so a document that needed them keeps working after a restart (while WBFonts starts at sign-in). Fonts in
    /// no library are looked for in the font folder first (unless that is turned off), and the ones found there are added
    /// to the set "Auto Added" with the date and time.
    /// </summary>
    public DocumentActivation ActivateFor(IEnumerable<DocumentFont> wanted)
    {
        var list = wanted.ToList();
        var matches = Find(list);
        FolderAddition? added = null;
        var notFound = matches.Where(m => m.Status == FindStatus.NotFound).Select(m => m.Wanted).ToList();
        if (notFound.Count > 0 && FontFolder is { Enabled: true } folder && (added = folder.AddMissing(notFound)) is not null)
            matches = Find(list);
        var ids = matches.Where(m => m.Status == FindStatus.Found).Select(m => m.Face!.Id).Distinct().ToList();
        var problems = new List<string>();
        int activated = 0;
        if (ids.Count > 0)
        {
            var result = activation.Activate(ids, ActivationMode.Permanent);
            activated = result.FilesChanged;
            problems.AddRange(result.Issues.Select(i => i.Describe()));
        }
        return new DocumentActivation(matches, activated, problems) { AddedFromFontFolder = added };
    }

    public DocumentActivation ActivateForDocument(string path) => ActivateFor(DocumentFonts.Read(path));
}
