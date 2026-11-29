using System.Net.Http;
using System.Text.Json;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;

namespace WBFonts.Core.Sources;

/// <summary>
/// Google Fonts as a library: a searchable catalogue of every family, with families downloaded into
/// the vault on demand. Only the family name is ever sent to Google.
/// </summary>
public sealed class GoogleFontsSource
{
    public const string LibraryName = "Google Fonts";
    private const string CatalogueUrl = "https://fonts.google.com/metadata/fonts";
    private const string DownloadListUrl = "https://fonts.google.com/download/list?family=";
    private static readonly string[] AllowedDownloadHosts = { "fonts.gstatic.com" };
    private const long MaxFontBytes = 64L * 1024 * 1024;

    private readonly Database _db;
    private readonly LibraryService _library;
    private readonly HttpClient _http;

    /// <param name="folder">Where downloaded families are kept. It is outside the font folder, so a font folder shared between computers never carries them.</param>
    public GoogleFontsSource(Database db, LibraryService library, HttpMessageHandler? handler = null, string? folder = null)
    {
        _db = db;
        _library = library;
        Folder = folder ?? Path.Combine(library.VaultRoot, "Google Fonts");
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(60);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("WBFonts/1.0");
    }

    /// <summary>The folder holding a folder for each downloaded family.</summary>
    public string Folder { get; }

    public string FamilyFolder(string family) => Path.Combine(Folder, LibraryService.SafeName(family));

    /// <summary>Google prefixes its JSON with an anti-hijacking line; drop it before parsing.</summary>
    internal static string StripJsonGuard(string body)
    {
        if (!body.StartsWith(")]}'", StringComparison.Ordinal)) return body;
        int newline = body.IndexOf('\n');
        return newline < 0 ? "" : body[(newline + 1)..];
    }

    internal static List<GoogleFamily> ParseCatalogue(string json)
    {
        using var doc = JsonDocument.Parse(StripJsonGuard(json));
        var list = new List<GoogleFamily>();
        foreach (var f in doc.RootElement.GetProperty("familyMetadataList").EnumerateArray())
        {
            string family = f.GetProperty("family").GetString() ?? "";
            if (family.Length == 0) continue;
            int styles = f.TryGetProperty("fonts", out var fonts) && fonts.ValueKind == JsonValueKind.Object ? fonts.EnumerateObject().Count() : 0;
            string subsets = f.TryGetProperty("subsets", out var s) && s.ValueKind == JsonValueKind.Array
                ? string.Join(", ", s.EnumerateArray().Select(x => x.GetString()).Where(x => x is not null && x != "menu")) : "";
            bool variable = f.TryGetProperty("axes", out var axes) && axes.ValueKind == JsonValueKind.Array && axes.GetArrayLength() > 0;
            // Styles as Google names them, upright before italic within each weight: "400,400i,700".
            var styleKeys = fonts.ValueKind == JsonValueKind.Object ? fonts.EnumerateObject().Select(x => x.Name).ToList() : new List<string>();
            styleKeys = styleKeys.OrderBy(k => int.TryParse(k.TrimEnd('i'), out int w) ? w : 400).ThenBy(k => k.EndsWith('i')).ToList();
            string designers = f.TryGetProperty("designers", out var d) && d.ValueKind == JsonValueKind.Array
                ? string.Join(", ", d.EnumerateArray().Select(x => x.GetString()).Where(x => !string.IsNullOrWhiteSpace(x))) : "";
            string axisText = variable
                ? string.Join(", ", axes.EnumerateArray().Select(a => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} {1:0.##}–{2:0.##}",
                    a.TryGetProperty("tag", out var tag) ? tag.GetString() : "?",
                    a.TryGetProperty("min", out var min) && min.TryGetDouble(out double mn) ? mn : 0,
                    a.TryGetProperty("max", out var max) && max.TryGetDouble(out double mx) ? mx : 0)))
                : "";
            list.Add(new GoogleFamily(family,
                f.TryGetProperty("category", out var c) ? c.GetString() ?? "" : "",
                styles, subsets,
                f.TryGetProperty("popularity", out var p) && p.TryGetInt32(out int pop) ? pop : int.MaxValue,
                f.TryGetProperty("lastModified", out var lm) ? lm.GetString() ?? "" : "",
                variable, false, string.Join(",", styleKeys), designers, axisText,
                f.TryGetProperty("dateAdded", out var da) ? da.GetString() ?? "" : ""));
        }
        return list;
    }

    /// <summary>Downloads the list of every Google Fonts family. Returns the number of families.</summary>
    public async Task<int> RefreshCatalogueAsync(CancellationToken cancel = default)
    {
        string body = await _http.GetStringAsync(CatalogueUrl, cancel).ConfigureAwait(false);
        var families = ParseCatalogue(body);
        if (families.Count == 0) throw new InvalidDataException("Google returned an empty font catalogue.");
        _db.ReplaceGoogleCatalogue(families);
        _db.SetSetting("google.catalogue.refreshed", DateTime.UtcNow.ToString("o"));
        return families.Count;
    }

    public sealed record DownloadFile(string FileName, string Url);

    /// <summary>
    /// Picks the files to download from Google's manifest for a family. Static instances are preferred
    /// when Google offers them, because every application understands them; otherwise the variable fonts are used.
    /// </summary>
    internal static List<DownloadFile> ParseDownloadList(string json, out string licenseName, out string licenseText)
    {
        licenseName = ""; licenseText = "";
        using var doc = JsonDocument.Parse(StripJsonGuard(json));
        var manifest = doc.RootElement.GetProperty("manifest");
        if (manifest.TryGetProperty("files", out var files))
            foreach (var f in files.EnumerateArray())
            {
                string name = f.GetProperty("filename").GetString() ?? "";
                if (name is "OFL.txt" or "LICENSE.txt" or "UFL.txt")
                {
                    licenseName = name;
                    licenseText = f.TryGetProperty("contents", out var c) ? c.GetString() ?? "" : "";
                }
            }
        var all = new List<DownloadFile>();
        foreach (var r in manifest.GetProperty("fileRefs").EnumerateArray())
        {
            string name = r.GetProperty("filename").GetString() ?? "";
            string url = r.GetProperty("url").GetString() ?? "";
            if (FontReader.HasFontExtension(name) && IsAllowedUrl(url)) all.Add(new DownloadFile(name, url));
        }
        var statics = all.Where(f => f.FileName.StartsWith("static/", StringComparison.OrdinalIgnoreCase)).ToList();
        return statics.Count > 0 ? statics : all;
    }

    internal static bool IsAllowedUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && AllowedDownloadHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    /// <summary>Downloads a family and catalogues it in the Google Fonts library.</summary>
    public async Task<ImportResult> InstallFamilyAsync(string family, IProgress<ImportProgress>? progress = null, CancellationToken cancel = default)
    {
        var library = _db.GetOrCreateServiceLibrary(LibraryKind.Google, LibraryName);
        string listJson = await _http.GetStringAsync(DownloadListUrl + Uri.EscapeDataString(family), cancel).ConfigureAwait(false);
        var files = ParseDownloadList(listJson, out string licenseName, out string licenseText);
        if (files.Count == 0) throw new InvalidDataException($"Google offered no font files for {family}.");

        string folder = FamilyFolder(family);
        Directory.CreateDirectory(folder);
        if (licenseName.Length > 0 && licenseText.Length > 0)
            await File.WriteAllTextAsync(Path.Combine(folder, licenseName), licenseText, cancel).ConfigureAwait(false);

        var local = new List<string>();
        int done = 0;
        foreach (var file in files)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Report(new ImportProgress(done++, files.Count, file.FileName));
            string target = Path.Combine(folder, Path.GetFileName(file.FileName)); // never trust a path from the manifest
            if (!File.Exists(target))
            {
                using var response = await _http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > MaxFontBytes) continue;
                string temp = target + ".part";
                await using (var output = File.Create(temp))
                    await response.Content.CopyToAsync(output, cancel).ConfigureAwait(false);
                File.Move(temp, target, true);
            }
            local.Add(target);
        }
        progress?.Report(new ImportProgress(files.Count, files.Count, ""));
        // The files are where they stay, so catalogue them there, marked as WBFonts' own to delete.
        return _library.Import(library.Id, local, copyToVault: false, cancel: cancel, storageOverride: StorageKind.Vault, sourceId: family);
    }

    /// <summary>Removes a downloaded family: deactivates it, forgets it and deletes the downloaded files.</summary>
    public int UninstallFamily(string family)
    {
        var library = _db.GetOrCreateServiceLibrary(LibraryKind.Google, LibraryName);
        int removed = _library.Remove(_db.GetFaceIdsBySource(library.Id, family), deleteDownloads: true);
        RemoveEmptyFamilyFolder(FamilyFolder(family));
        return removed;
    }

    /// <summary>
    /// Deletes the downloaded files of the given Google fonts (others in <paramref name="faceIds"/> are ignored): they are
    /// deactivated and leave the catalogue, and a family folder left with no fonts goes with its licence. Google fonts are
    /// downloaded again in one click, so nothing is kept. Returns how many font files were deleted.
    /// </summary>
    public int RemoveFonts(IReadOnlyCollection<long> faceIds)
    {
        var google = _db.GetLibraries().Where(l => l.Kind == LibraryKind.Google).Select(l => l.Id).ToHashSet();
        if (google.Count == 0 || faceIds.Count == 0) return 0;
        var faces = _db.GetFacesByIds(faceIds).Where(f => google.Contains(f.LibraryId)).ToList();
        if (faces.Count == 0) return 0;
        var folders = faces.Select(f => Path.GetDirectoryName(f.FilePath)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        int removed = _library.Remove(faces.Select(f => f.Id).ToList(), deleteDownloads: true);
        string root = Folder;
        foreach (string folder in folders)
            if (LibraryService.IsInside(folder, root) && !LibraryService.IsInside(root, folder)) RemoveEmptyFamilyFolder(folder);
        return removed;
    }

    /// <summary>Deletes a family's folder, with its licence file, once no font files are left in it.</summary>
    private static void RemoveEmptyFamilyFolder(string folder)
    {
        try { if (Directory.Exists(folder) && !Directory.EnumerateFiles(folder, "*.?t?").Any()) Directory.Delete(folder, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
