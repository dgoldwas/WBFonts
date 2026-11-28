using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Library;

public sealed record RelinkMatch(long FileId, string Name, string OldPath, string NewPath, string? NewCompanion);

/// <summary>What a folder scan found for a group of catalogued fonts, before anything is changed.</summary>
public sealed record RelinkPlan(
    string Folder, int FilesScanned,
    IReadOnlyList<RelinkMatch> Exact,                 // the very same font data
    IReadOnlyList<RelinkMatch> SameNameAndVersion,    // same name, version, format and glyph count, but not the same bytes
    IReadOnlyList<FaceRow> NotFound, int AlreadyThere);

public sealed record RelinkResult(int Relinked, int VaultCopiesDeleted, IReadOnlyList<(string Name, string Reason)> Skipped);

/// <summary>
/// Re-points catalogued fonts at copies found in a folder the user chooses, searching its subfolders.
/// The fonts keep their place in libraries and sets, their favourites, tags and notes; only where the
/// file lives changes. Fonts are matched by content first, so a renamed or reorganised copy still matches.
/// </summary>
public sealed class RelinkService(Database db, LibraryService library, ActivationService activation)
{
    private static string ContentKey(IEnumerable<string> fingerprints) => string.Join("+", fingerprints);
    // "Same font, different file": the name and version alone are not enough, since a TrueType and an OpenType
    // build of one design often share both. The outline format and glyph count must agree as well.
    private static string NameKey(string psName, string version, FontFormat format, int glyphs) =>
        string.Join('|', psName, version, (int)format, glyphs).ToLowerInvariant();

    public RelinkPlan Plan(IReadOnlyCollection<FaceRow> faces, string folder, IProgress<ImportProgress>? progress = null, CancellationToken cancel = default)
    {
        string vaultRoot = Path.GetFullPath(library.VaultRoot) + Path.DirectorySeparatorChar;
        var candidates = LibraryService.CollectFontFiles(new[] { folder })
            .Where(f => !Path.GetFullPath(f).StartsWith(vaultRoot, StringComparison.OrdinalIgnoreCase)).ToList();
        var byContent = new Dictionary<string, (string Path, string? Companion)>(StringComparer.Ordinal);
        var byName = new Dictionary<string, (string Path, string? Companion)>(StringComparer.Ordinal);
        int done = 0;
        foreach (string file in candidates)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Report(new ImportProgress(done++, candidates.Count, file));
            try
            {
                var parsed = FontReader.ReadFile(file);
                byContent.TryAdd(ContentKey(parsed.Select(p => p.Fingerprint)), (file, parsed[0].CompanionPath));
                byName.TryAdd(NameKey(parsed[0].PostScriptName, parsed[0].Version, parsed[0].Format, parsed[0].GlyphCount), (file, parsed[0].CompanionPath));
            }
            catch (FontParseException) { }
        }
        progress?.Report(new ImportProgress(candidates.Count, candidates.Count, ""));

        var exact = new List<RelinkMatch>();
        var loose = new List<RelinkMatch>();
        var notFound = new List<FaceRow>();
        int alreadyThere = 0;
        foreach (var group in faces.Where(f => !f.IsReadOnly).GroupBy(f => f.FileId))
        {
            var all = db.GetFacesByFile(group.Key);
            var first = all[0];
            if (byContent.TryGetValue(ContentKey(all.Select(f => f.Fingerprint)), out var hit))
            {
                if (string.Equals(hit.Path, first.FilePath, StringComparison.OrdinalIgnoreCase)) alreadyThere++;
                else exact.Add(new RelinkMatch(first.FileId, first.DisplayName, first.FilePath, hit.Path, hit.Companion));
            }
            // A corrected font's name and version still match its uncorrected original, which would undo the correction.
            else if (!first.Corrected && byName.TryGetValue(NameKey(first.PostScriptName, first.Version, first.Format, first.GlyphCount), out hit))
            {
                if (string.Equals(hit.Path, first.FilePath, StringComparison.OrdinalIgnoreCase)) alreadyThere++;
                else loose.Add(new RelinkMatch(first.FileId, first.DisplayName, first.FilePath, hit.Path, hit.Companion));
            }
            else notFound.Add(first);
        }
        return new RelinkPlan(folder, candidates.Count, exact, loose, notFound, alreadyThere);
    }

    /// <summary>
    /// Applies a plan. Active fonts are switched over to the new file. A copy WBFonts held in its own
    /// vault is deleted once the font points elsewhere; files that were only referenced are left alone.
    /// </summary>
    public RelinkResult Apply(RelinkPlan plan, bool includeSameNameAndVersion)
    {
        var matches = includeSameNameAndVersion ? plan.Exact.Concat(plan.SameNameAndVersion) : plan.Exact;
        var skipped = new List<(string, string)>();
        int relinked = 0, deleted = 0;
        foreach (var m in matches)
        {
            var file = db.GetFile(m.FileId);
            if (file is null) continue;
            if (!File.Exists(m.NewPath)) { skipped.Add((m.Name, "the file found earlier is no longer there")); continue; }
            if (db.FindFileId(m.NewPath) is long other && other != m.FileId)
            {
                skipped.Add((m.Name, "that file is already in the catalogue as a separate font"));
                continue;
            }
            var faceIds = db.GetFacesByFile(m.FileId).Select(f => f.Id).ToList();
            var mode = file.Activation;
            bool wasActive = mode is ActivationMode.Temporary or ActivationMode.Permanent;
            if (wasActive) activation.Deactivate(faceIds);
            db.RelinkFile(m.FileId, m.NewPath, m.NewCompanion, StorageKind.InPlace);
            if (wasActive) activation.Activate(faceIds, mode);
            if (file.Storage == StorageKind.Vault)
            {
                library.DeleteVaultFiles(file.CompanionPath is null ? new[] { file.Path } : new[] { file.Path, file.CompanionPath });
                if (!File.Exists(file.Path)) deleted++;
            }
            relinked++;
        }
        return new RelinkResult(relinked, deleted, skipped);
    }
}
