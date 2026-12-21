using System.Globalization;
using System.Xml.Linq;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Sources;

/// <summary>
/// Reads the fonts that Adobe Creative Cloud has synced to this computer and mirrors them into a
/// read-only library. Creative Cloud keeps the files and decides which are active; WBFonts only
/// looks. Nothing here copies, moves or activates an Adobe font.
/// </summary>
public sealed class AdobeFontsSource(Database db, string? syncRoot = null)
{
    public const string LibraryName = "Adobe Fonts";
    public const string ActiveState = "Active through Adobe";
    public const string AppsOnlyState = "Adobe apps only";

    /// <summary>Creative Cloud's font sync folder for the current user.</summary>
    public string SyncRoot { get; } = syncRoot ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Adobe", "CoreSync", "plugins", "livetype");

    /// <summary>Fonts Creative Cloud has made available to every Windows application.</summary>
    public string SystemActiveFolder => Path.Combine(SyncRoot, "r");
    /// <summary>Fonts available only inside Adobe applications.</summary>
    public string AppsOnlyFolder => Path.Combine(SyncRoot, "w");
    public string ManifestPath => Path.Combine(SyncRoot, "c", "entitlements.xml");

    public bool IsAvailable => Directory.Exists(SystemActiveFolder) || Directory.Exists(AppsOnlyFolder);

    public sealed record Entitlement(string Id, string FullName, string Family, string Variation, string FamilyUrl);

    /// <summary>Reads Creative Cloud's manifest of synced fonts, keyed by the numeric id that is also the file name.</summary>
    public IReadOnlyDictionary<string, Entitlement> ReadManifest()
    {
        var result = new Dictionary<string, Entitlement>(StringComparer.Ordinal);
        if (!File.Exists(ManifestPath)) return result;
        try
        {
            // Opened shared: Creative Cloud rewrites this file while it syncs.
            using var stream = new FileStream(ManifestPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var doc = XDocument.Load(stream);
            foreach (var font in doc.Descendants("font"))
            {
                string id = (string?)font.Element("id") ?? "";
                var p = font.Element("properties");
                if (id.Length == 0 || p is null) continue;
                result[id] = new Entitlement(id, (string?)p.Element("fullName") ?? "", (string?)p.Element("familyName") ?? "",
                    (string?)p.Element("variationName") ?? "", (string?)p.Element("familyURL") ?? "");
            }
        }
        catch (System.Xml.XmlException) { }
        catch (IOException) { }
        return result;
    }

    /// <summary>Your fonts on fonts.adobe.com, where every synced family can be deactivated.</summary>
    public const string MyFontsPage = "https://fonts.adobe.com/my_fonts";

    /// <summary>
    /// The fonts.adobe.com family pages of the given Adobe fonts, one per family, in order, from Creative Cloud's manifest.
    /// Creative Cloud only lets you deactivate a font there; WBFonts never changes what it syncs. A font whose page isn't
    /// known gets <see cref="MyFontsPage"/>. Only addresses on fonts.adobe.com are returned.
    /// </summary>
    public IReadOnlyList<(string Family, string Url)> FamilyPages(IEnumerable<FaceRow> faces)
    {
        var manifest = ReadManifest();
        var pages = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var face in faces.Where(f => f.Storage == StorageKind.Adobe))
        {
            string url = manifest.TryGetValue(face.SourceId.Length > 0 ? face.SourceId : Path.GetFileName(face.FilePath), out var e)
                         && IsAdobeFontsUrl(e.FamilyUrl) ? e.FamilyUrl : MyFontsPage;
            if (seen.Add(url)) pages.Add((url == MyFontsPage ? "" : face.Family, url));
        }
        return pages;
    }

    /// <summary>Whether an address is a page on fonts.adobe.com, so a changed manifest can't send WBFonts anywhere else.</summary>
    public static bool IsAdobeFontsUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("fonts.adobe.com", StringComparison.OrdinalIgnoreCase) && uri.UserInfo.Length == 0 && uri.IsDefaultPort;

    public SourceRefresh Refresh()
    {
        if (!IsAvailable)
        {
            int cleared = db.RemoveFilesNotIn(StorageKind.Adobe, Array.Empty<string>());
            return new SourceRefresh(0, cleared, 0, 0);
        }
        var library = db.GetOrCreateServiceLibrary(LibraryKind.Adobe, LibraryName);
        var manifest = ReadManifest();
        var known = db.GetFiles(StorageKind.Adobe).ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var present = new List<string>();
        int added = 0, unreadable = 0;
        bool updated = false;

        db.InTransaction(() =>
        {
            foreach (var (folder, active) in new[] { (SystemActiveFolder, true), (AppsOnlyFolder, false) })
            {
                if (!Directory.Exists(folder)) continue;
                foreach (string path in Directory.EnumerateFiles(folder))
                {
                    var info = new FileInfo(path);
                    string modified = info.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture);
                    present.Add(path);
                    if (known.TryGetValue(path, out var existing))
                    {
                        if (existing.Size == info.Length && existing.Modified == modified) continue;
                        updated = true;
                        db.RemoveFile(existing.Id);
                    }
                    try
                    {
                        var faces = FontReader.ReadFile(path);
                        string id = Path.GetFileName(path);
                        // Prefer Adobe's own family and style names so the list matches fonts.adobe.com.
                        if (manifest.TryGetValue(id, out var e) && e.Family.Length > 0 && faces.Count == 1)
                            faces = new[] { faces[0] with { Family = e.Family, Style = e.Variation.Length > 0 ? e.Variation : faces[0].Style } };
                        db.AddFile(library.Id, faces, StorageKind.Adobe, active ? ActivationMode.External : ActivationMode.Inactive,
                            sourceId: id, externalState: active ? ActiveState : AppsOnlyState);
                        added++;
                    }
                    catch (FontParseException) { unreadable++; }
                }
            }
        });
        int removed = db.RemoveFilesNotIn(StorageKind.Adobe, present);
        return new SourceRefresh(added, removed, present.Count, unreadable) { Updated = updated };
    }
}
