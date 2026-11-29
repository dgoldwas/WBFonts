using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Library;

/// <summary>What looking in the font folder for a document's missing fonts added.</summary>
public sealed record FolderAddition(string SetName, long SetId, IReadOnlyList<string> Files, IReadOnlyList<long> FaceIds);

/// <summary>
/// Finds fonts a document needs among the files in the font folder that no library holds yet, and adds those files to
/// the default library and to a set named "Auto Added" with the date and time, to be sorted out by hand later. Only the
/// files of the fonts asked for are added, matched the same way <see cref="FontFinder"/> matches the catalogue: by
/// PostScript name (ignoring spacing and case), then by family and style. Files are read once and again only when their
/// size or time changes; files a library already holds are never read.
/// </summary>
public sealed class FontFolderLookup(Database db, LibraryService library, Func<Data.Library> defaultLibrary)
{
    /// <summary>Catalogue setting: "false" turns the search off. On unless turned off.</summary>
    public const string EnabledSetting = "activation.searchFontFolder";
    public const string SetPrefix = "Auto Added";

    private sealed record Names(string Ps, IReadOnlyList<string> Families, string Style, FontFormat Format, string Version);
    private sealed record ReadFile(long Size, DateTime Modified, IReadOnlyList<Names> Faces);

    private readonly object _gate = new();
    private readonly Dictionary<string, ReadFile> _read = new(StringComparer.OrdinalIgnoreCase);
    private List<(string Path, long Size, DateTime Modified)>? _listing;
    private DateTime _listedAt;

    /// <summary>How long a listing of the font folder is reused; a plug-in may ask about the same document several times.</summary>
    public TimeSpan ListingLifetime { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>For the set's name; tests pin it.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    public bool Enabled
    {
        get => db.GetSetting(EnabledSetting) != "false";
        set => db.SetSetting(EnabledSetting, value ? "true" : "false");
    }

    /// <summary>The file in the font folder, outside every library, holding each wanted font, where there is one.</summary>
    public IReadOnlyDictionary<DocumentFont, string> Find(IReadOnlyCollection<DocumentFont> wanted)
    {
        var found = new Dictionary<DocumentFont, string>();
        if (wanted.Count == 0 || !Directory.Exists(library.VaultRoot)) return found;
        lock (_gate)
        {
            var catalogued = db.GetAllFilePaths();
            var byPs = new Dictionary<string, List<(string Path, Names Face)>>();
            var byName = new Dictionary<string, List<(string Path, Names Face)>>();
            foreach (var (path, size, modified) in List())
            {
                if (catalogued.Contains(path)) continue;
                foreach (var face in Read(path, size, modified))
                {
                    if (face.Ps.Length > 0) Add(byPs, FontFinder.Key(face.Ps), (path, face));
                    foreach (string family in face.Families) Add(byName, FontFinder.Key(family) + "|" + FontFinder.Key(FontFinder.Style(face.Style)), (path, face));
                }
            }
            foreach (var w in wanted)
            {
                List<(string Path, Names Face)>? hits = null;
                if (w.PostScriptName is { Length: > 0 } ps) byPs.TryGetValue(FontFinder.Key(ps), out hits);
                if ((hits is null || hits.Count == 0) && w.Family is { Length: > 0 } family)
                    byName.TryGetValue(FontFinder.Key(family) + "|" + FontFinder.Key(FontFinder.Style(w.Style ?? "Regular")), out hits);
                if (hits is null || hits.Count == 0) continue;
                // As with the catalogue: OpenType or TrueType over Type 1 (which Adobe apps no longer load), then the newest.
                found[w] = hits.OrderBy(h => h.Face.Format == FontFormat.PostScriptType1)
                    .ThenByDescending(h => FontFinder.VersionNumber(h.Face.Version))
                    .ThenBy(h => h.Path, StringComparer.OrdinalIgnoreCase).First().Path;
            }
        }
        return found;
    }

    /// <summary>
    /// Looks for the wanted fonts in the font folder and adds the files found to the default library and to the set
    /// "Auto Added yyyy-MM-dd HH:mm" (made when needed; one made in the same minute is reused). Null when nothing was found.
    /// </summary>
    public FolderAddition? AddMissing(IReadOnlyCollection<DocumentFont> wanted)
    {
        var found = Find(wanted);
        if (found.Count == 0) return null;
        var files = found.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var lib = defaultLibrary();
        var result = library.Import(lib.Id, files, copyToVault: false); // they are in the font folder already: added where they are
        var ids = result.FaceIds.Concat(result.ExistingFaceIds).Distinct().ToList();
        if (ids.Count == 0) return null;
        string name = $"{SetPrefix} {Clock():yyyy-MM-dd HH:mm}";
        var set = db.GetSets(lib.Id).FirstOrDefault(s => s.ParentId is null && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
                  ?? db.CreateSet(lib.Id, name);
        db.AddFacesToSet(set.Id, ids);
        lock (_gate) _listing = null; // what the catalogue holds just changed
        return new FolderAddition(set.Name, set.Id, files, ids);
    }

    private static void Add(Dictionary<string, List<(string, Names)>> map, string key, (string, Names) item)
    {
        if (key.Length == 0 || key == "|") return;
        if (!map.TryGetValue(key, out var list)) map[key] = list = new();
        list.Add(item);
    }

    /// <summary>The font files in the font folder, leaving out the Deleted folder and WBFonts' own .wbfonts folder.</summary>
    private List<(string Path, long Size, DateTime Modified)> List()
    {
        if (_listing is not null && DateTime.UtcNow - _listedAt < ListingLifetime) return _listing;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        var listing = new List<(string, long, DateTime)>();
        string own = Path.Combine(library.VaultRoot, Sharing.SharedLibrary.FolderName);
        try
        {
            foreach (var f in new DirectoryInfo(library.VaultRoot).EnumerateFiles("*", options))
                if (FontReader.HasFontExtension(f.FullName) && !LibraryService.IsInside(f.FullName, library.DeletedRoot) && !LibraryService.IsInside(f.FullName, own))
                    listing.Add((f.FullName, f.Length, f.LastWriteTimeUtc));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // a font folder on a drive that went away
        _listedAt = DateTime.UtcNow;
        return _listing = listing;
    }

    private IReadOnlyList<Names> Read(string path, long size, DateTime modified)
    {
        if (_read.TryGetValue(path, out var known) && known.Size == size && known.Modified == modified) return known.Faces;
        IReadOnlyList<Names> faces;
        try
        {
            faces = FontReader.ReadFile(path).Select(f => new Names(f.PostScriptName,
                new[] { f.Family, f.GdiFamily }.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), f.Style, f.Format, f.Version)).ToList();
        }
        catch (FontParseException ex) when (!ex.Message.StartsWith("File could not be read", StringComparison.Ordinal)) { faces = Array.Empty<Names>(); }
        catch (Exception ex) when (ex is FontParseException or IOException or UnauthorizedAccessException) { return Array.Empty<Names>(); } // in use just now: look again next time
        _read[path] = new ReadFile(size, modified, faces);
        return faces;
    }
}
