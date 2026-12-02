using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Library;

/// <summary>What Verify database or Verify font folder found wrong with one file or record.</summary>
public enum VerifyProblem
{
    Missing,            // the catalogue's file is gone, and no copy turned up in the font folder
    Moved,              // the catalogue's file is gone, and the same font is elsewhere in the font folder
    Changed,            // the file is a different font from the one catalogued
    Unreadable,         // the file can't be read as a font
    Damaged,            // the file reads, but something inside it is wrong
    WindowsRejects,     // Windows refused to load the file
    MissingCompanion,   // a PostScript font without its .pfm
    OutsideFontFolder,  // catalogued as a copy in the font folder, but it is somewhere else
    NotInLibrary,       // a font file in the font folder that no library holds
    Duplicate,          // the same font, byte for byte, in two files
    Junk,               // a file that isn't a font and has no business in the font folder
    MissingOriginal,    // the kept original of a corrected font is gone
    OrphanRecord,       // a file record with no fonts
    DatabaseDamage,     // SQLite's own checks failed
}

public sealed record VerifyIssue(VerifyProblem Problem, CheckSeverity Severity, string Path, string Font, string Detail)
{
    public long? FileId { get; init; }
    /// <summary>For <see cref="VerifyProblem.Moved"/>: where the font is now.</summary>
    public string? FoundAt { get; init; }
    public string? FoundCompanion { get; init; }

    /// <summary>Whether <see cref="VerifyService.Fix"/> can put this right (adding a font to a library is left to the caller).</summary>
    public bool CanFix => Problem is VerifyProblem.Moved or VerifyProblem.Changed or VerifyProblem.Junk or VerifyProblem.MissingOriginal
        or VerifyProblem.OrphanRecord or VerifyProblem.NotInLibrary;

    public string FixText => Problem switch
    {
        VerifyProblem.Moved => "Point the library at the new place",
        VerifyProblem.Changed => "Read the font again",
        VerifyProblem.Junk => "Move to the Deleted folder",
        VerifyProblem.MissingOriginal => "Forget the original",
        VerifyProblem.OrphanRecord => "Remove the record",
        VerifyProblem.NotInLibrary => "Add to the library",
        _ => "",
    };
}

public sealed record VerifyReport(string Title, int Checked, IReadOnlyList<VerifyIssue> Issues, TimeSpan Took)
{
    public int Errors => Issues.Count(i => i.Severity == CheckSeverity.Error);
    public int Warnings => Issues.Count(i => i.Severity == CheckSeverity.Warning);
}

/// <summary>
/// Verify database: checks every font the catalogue holds against its file, reading the font folder only to find where a
/// missing file went. Verify font folder: checks every file in the font folder is a sound font, and finds the ones no
/// library holds. Nothing is changed while checking, except that missing files are marked missing (as the
/// old Check for missing font files did) so Problem fonts shows them; <see cref="Fix"/> makes the changes the user picks.
/// </summary>
public sealed class VerifyService(Database db, LibraryService library, ActivationService activation, Func<string, bool>? windowsCanLoad = null)
{
    private static readonly HashSet<string> Harmless = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".pdf", ".md", ".html", ".htm", ".rtf", ".json", ".afm", ".inf", ".pfm", ".pfa", ".png", ".jpg", ".jpeg", ".gif", ".svg", ".css", ".woff", ".woff2", ".eot", ".zip", ".url", ".lnk" };
    private static readonly HashSet<string> JunkNames = new(StringComparer.OrdinalIgnoreCase) { ".DS_Store", "Thumbs.db", "desktop.ini", ".localized", "Icon\r" };

    /// <summary>Every file under the font folder, leaving out its Deleted folder and sharing's .wbfonts folder.</summary>
    private List<string> FontFolderFiles()
    {
        if (!Directory.Exists(library.VaultRoot)) return new();
        string deleted = library.DeletedRoot;
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(library.VaultRoot);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            try
            {
                foreach (string sub in Directory.EnumerateDirectories(dir))
                    if (!LibraryService.IsInside(sub, deleted) && !Path.GetFileName(sub).Equals(".wbfonts", StringComparison.OrdinalIgnoreCase)) pending.Push(sub);
                files.AddRange(Directory.EnumerateFiles(dir));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return files;
    }

    private static bool IsFont(string path) => FontReader.HasFontExtension(path);

    public VerifyReport VerifyDatabase(IProgress<ImportProgress>? progress = null, CancellationToken cancel = default)
    {
        var started = DateTime.UtcNow;
        var issues = new List<VerifyIssue>();
        foreach (string problem in db.IntegrityProblems())
            issues.Add(new VerifyIssue(VerifyProblem.DatabaseDamage, CheckSeverity.Error, db.Path, "", problem));
        foreach (var (id, path) in db.GetFilesWithoutFaces())
            issues.Add(new VerifyIssue(VerifyProblem.OrphanRecord, CheckSeverity.Info, path, "", "A file record with no fonts in it, left behind by an earlier version.") { FileId = id });

        var files = new[] { StorageKind.Vault, StorageKind.InPlace }.SelectMany(s => db.GetFiles(s).Select(f => (f.Id, f.Path, f.Size, f.Modified, f.Activation, Storage: s))).ToList();
        var catalogued = new HashSet<string>(files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        var faces = db.GetFaces(new FaceQuery { ManagedOnly = true }).ToLookup(f => f.FileId);

        int total = files.Count, done = 0;

        // Where a missing file went: only font files in the font folder that no library holds and that are the same size
        // as the missing one are read, and only once a file is found missing, so a big font folder costs nothing here.
        ILookup<long, string>? looseBySize = null;
        var looseRead = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        (string Path, string? Companion)? FindMoved(long size, string key)
        {
            looseBySize ??= FontFolderFiles().Where(f => IsFont(f) && !catalogued.Contains(f))
                .Select(f => { try { return (Path: f, Size: new FileInfo(f).Length); } catch (IOException) { return (Path: f, Size: -1L); } })
                .ToLookup(f => f.Size, f => f.Path);
            foreach (string candidate in looseBySize[size])
            {
                cancel.ThrowIfCancellationRequested();
                if (!looseRead.TryGetValue(candidate, out string? print))
                {
                    try { var parsed = FontReader.ReadFile(candidate); print = string.Join("+", parsed.Select(p => p.Fingerprint)) + "|" + parsed[0].CompanionPath; }
                    catch (FontParseException) { print = ""; }
                    looseRead[candidate] = print;
                }
                int bar = print.IndexOf('|');
                if (bar > 0 && print[..bar] == key) return (candidate, bar + 1 < print.Length ? print[(bar + 1)..] : null);
            }
            return null;
        }

        var originalsToCheck = db.GetOriginals();
        foreach (var file in files)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Report(new ImportProgress(done++, total, file.Path));
            var its = faces[file.Id].OrderBy(f => f.FaceIndex).ToList();
            if (its.Count == 0) continue;
            string font = its.Count == 1 ? its[0].DisplayName : $"{its[0].Family} ({its.Count} fonts)";
            string active = file.Activation is ActivationMode.Temporary or ActivationMode.Permanent ? " It was active." : "";
            var info = new FileInfo(file.Path);
            if (!info.Exists)
            {
                string key = string.Join("+", its.Select(f => f.Fingerprint));
                var claimedAlready = issues.Where(i => i.FoundAt is not null).Select(i => i.FoundAt!);
                if (FindMoved(file.Size, key) is { } found && !claimedAlready.Contains(found.Path, StringComparer.OrdinalIgnoreCase))
                    issues.Add(new VerifyIssue(VerifyProblem.Moved, CheckSeverity.Warning, file.Path, font,
                        $"The file isn't there, but the same font is at {found.Path}.{active}") { FileId = file.Id, FoundAt = found.Path, FoundCompanion = found.Companion });
                else
                    issues.Add(new VerifyIssue(VerifyProblem.Missing, CheckSeverity.Error, file.Path, font,
                        "The file isn't there. Relink fonts to a folder can look for it elsewhere." + active) { FileId = file.Id });
                db.SetFileMissing(file.Id, true);
                continue;
            }
            if (its.Any(f => f.Missing)) db.SetFileMissing(file.Id, false);
            if (file.Storage == StorageKind.Vault && !library.IsInFontFolder(file.Path) && !library.OwnedFolders.Any(o => LibraryService.IsInside(file.Path, o)))
                issues.Add(new VerifyIssue(VerifyProblem.OutsideFontFolder, CheckSeverity.Info, file.Path, font,
                    "Kept as a copy WBFonts owns, but it isn't in the font folder. It works; it just won't move with the font folder.") { FileId = file.Id });
            if (its[0].Format == FontFormat.PostScriptType1 && (its[0].CompanionPath is not { } pfm || !File.Exists(pfm)))
                issues.Add(new VerifyIssue(VerifyProblem.MissingCompanion, CheckSeverity.Error, file.Path, font,
                    "The PostScript font's .pfm file is missing; Windows needs it to load the font.") { FileId = file.Id });

            // Only a file that looks different from when it was catalogued is read again.
            string modified = info.LastWriteTimeUtc.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
            if (info.Length == file.Size && modified == file.Modified) continue;
            try
            {
                var parsed = FontReader.ReadFile(file.Path);
                bool same = parsed.Count == its.Count && parsed.Zip(its).All(p => p.First.Fingerprint == p.Second.Fingerprint);
                if (same) db.UpdateFileStamp(file.Id);
                else issues.Add(new VerifyIssue(VerifyProblem.Changed, CheckSeverity.Warning, file.Path, font,
                    parsed.Count == its.Count
                        ? $"The file was replaced or edited since it was added; it now holds {Describe(parsed)}."
                        : $"The file now holds {parsed.Count} font(s) instead of {its.Count}; remove it and add it again.") { FileId = file.Id });
            }
            catch (FontParseException ex)
            {
                issues.Add(new VerifyIssue(VerifyProblem.Unreadable, CheckSeverity.Error, file.Path, font, "The file can't be read as a font any more: " + ex.Message) { FileId = file.Id });
            }
        }

        foreach (var (fileId, _, backup, _) in originalsToCheck)
            if (!File.Exists(backup))
                issues.Add(new VerifyIssue(VerifyProblem.MissingOriginal, CheckSeverity.Info, backup,
                    faces[fileId].FirstOrDefault()?.DisplayName ?? "", "The original kept from before Correct details is gone, so it can't be put back.") { FileId = fileId });

        progress?.Report(new ImportProgress(total, total, ""));
        return new VerifyReport("Verify database", files.Count, Order(issues), DateTime.UtcNow - started);
    }

    public VerifyReport VerifyFontFolder(IProgress<ImportProgress>? progress = null, CancellationToken cancel = default)
    {
        var started = DateTime.UtcNow;
        var issues = new List<VerifyIssue>();
        var all = FontFolderFiles();
        var byPrint = new Dictionary<string, string>(StringComparer.Ordinal);
        var known = db.GetFaces(new FaceQuery()).GroupBy(f => f.FilePath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().DisplayName, StringComparer.OrdinalIgnoreCase);
        var allPrints = db.GetFaces(new FaceQuery()).Where(f => f.Fingerprint.Length > 0).GroupBy(f => f.Fingerprint).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var unheld = new List<(string Path, IReadOnlyList<FontFaceInfo> Parsed)>();
        int done = 0, fonts = 0;
        foreach (string file in all)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Report(new ImportProgress(done++, all.Count, file));
            string name = Path.GetFileName(file);
            if (JunkNames.Contains(name) || name.StartsWith("._", StringComparison.Ordinal) || name.StartsWith("~$", StringComparison.Ordinal))
            {
                issues.Add(new VerifyIssue(VerifyProblem.Junk, CheckSeverity.Info, file, "", "Left by a Mac, Explorer or an editor; not a font."));
                continue;
            }
            string ext = Path.GetExtension(file);
            if (!IsFont(file))
            {
                if (ext.Equals(".pfm", StringComparison.OrdinalIgnoreCase) && !File.Exists(Path.ChangeExtension(file, ".pfb")))
                    issues.Add(new VerifyIssue(VerifyProblem.Junk, CheckSeverity.Info, file, "", "A PostScript metrics file whose font (.pfb) isn't beside it."));
                else if (!Harmless.Contains(ext) && ext.Length > 0)
                    issues.Add(new VerifyIssue(VerifyProblem.Junk, CheckSeverity.Info, file, "", $"Not a font file ({ext})."));
                continue;
            }
            fonts++;
            string font = known.GetValueOrDefault(file, "");
            FileInfo info;
            try { info = new FileInfo(file); if (info.Length == 0) { issues.Add(new VerifyIssue(VerifyProblem.Unreadable, CheckSeverity.Error, file, font, "The file is empty.")); continue; } }
            catch (IOException) { continue; }
            IReadOnlyList<FontFaceInfo> parsed;
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(file);
                parsed = FontReader.ReadBytes(bytes, file);
            }
            catch (FontParseException ex) { issues.Add(new VerifyIssue(VerifyProblem.Unreadable, CheckSeverity.Error, file, font, ex.Message)); continue; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { issues.Add(new VerifyIssue(VerifyProblem.Unreadable, CheckSeverity.Error, file, font, "The file can't be opened: " + ex.Message)); continue; }
            if (font.Length == 0) font = Describe(parsed);

            if (parsed[0].Format == FontFormat.PostScriptType1)
            {
                if (parsed[0].CompanionPath is null)
                    issues.Add(new VerifyIssue(VerifyProblem.MissingCompanion, CheckSeverity.Error, file, font, "The .pfm file is missing; Windows needs it to load the font."));
            }
            else
                foreach (var problem in FontCheck.Check(bytes))
                    issues.Add(new VerifyIssue(VerifyProblem.Damaged, problem.Severity, file, font, problem.Text));

            string print = string.Join("+", parsed.Select(p => p.Fingerprint));
            if (byPrint.TryGetValue(print, out string? first))
            {
                // The copy the library uses is the original; the other one is the duplicate.
                bool firstKnown = known.ContainsKey(first), thisKnown = known.ContainsKey(file);
                var (extra, kept) = thisKnown && !firstKnown ? (first, file) : (file, first);
                issues.Add(new VerifyIssue(VerifyProblem.Duplicate, CheckSeverity.Info, extra, extra == file ? font : known.GetValueOrDefault(kept, font), $"The same font as {kept}."));
                if (extra == first) byPrint[print] = file;
            }
            else byPrint[print] = file;

            if (!known.ContainsKey(file)) unheld.Add((file, parsed));

            if (windowsCanLoad is not null && (parsed[0].Format != FontFormat.PostScriptType1 || parsed[0].CompanionPath is not null)
                && !windowsCanLoad(ActivationService.ActivationString(file, parsed[0].CompanionPath)))
                issues.Add(new VerifyIssue(VerifyProblem.WindowsRejects, CheckSeverity.Error, file, font, "Windows refused to load this font, so it can't be activated."));
        }

        // Font files no library holds: another copy of a font WBFonts has, or one to add.
        var reported = issues.Where(i => i.Problem == VerifyProblem.Duplicate).Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, parsed) in unheld.Where(u => !reported.Contains(u.Path)))
        {
            if (parsed.All(p => allPrints.ContainsKey(p.Fingerprint)))
            {
                var twin = allPrints[parsed[0].Fingerprint];
                issues.Add(new VerifyIssue(VerifyProblem.Duplicate, CheckSeverity.Info, path, twin.DisplayName,
                    $"Another copy of a font WBFonts already has, at {twin.FilePath}."));
            }
            else
                issues.Add(new VerifyIssue(VerifyProblem.NotInLibrary, CheckSeverity.Info, path, Describe(parsed),
                    "In the font folder but not in any library: removed earlier, or put there by hand or by a sync program."));
        }
        progress?.Report(new ImportProgress(all.Count, all.Count, ""));
        return new VerifyReport("Verify font folder", fonts, Order(issues), DateTime.UtcNow - started);
    }

    private static string Describe(IReadOnlyList<FontFaceInfo> parsed) =>
        parsed.Count == 1 ? $"{parsed[0].Family} {parsed[0].Style}".Trim() : $"{parsed[0].Family} ({parsed.Count} fonts)";

    private static List<VerifyIssue> Order(List<VerifyIssue> issues) =>
        issues.OrderByDescending(i => i.Severity).ThenBy(i => i.Problem).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Puts right the issues given that can be (see <see cref="VerifyIssue.CanFix"/>), except adding fonts to a library,
    /// which the caller does with its usual import. Returns how many were fixed and what couldn't be, with why.
    /// </summary>
    public (int Fixed, IReadOnlyList<(VerifyIssue Issue, string Reason)> Failed) Fix(IReadOnlyCollection<VerifyIssue> issues)
    {
        int fixedCount = 0;
        var failed = new List<(VerifyIssue, string)>();
        string junkFolder = Path.Combine(library.DeletedFontsRoot, DateTime.Now.ToString("yyyy-MM-dd HHmmss", System.Globalization.CultureInfo.InvariantCulture) + " not fonts");
        foreach (var issue in issues.Where(i => i.CanFix && i.Problem != VerifyProblem.NotInLibrary))
        {
            try
            {
                switch (issue.Problem)
                {
                    case VerifyProblem.Moved when issue.FileId is long id && issue.FoundAt is { } at:
                    {
                        if (db.FindFileId(at) is not null) { failed.Add((issue, "that file is already in the library")); continue; }
                        var record = db.GetFile(id);
                        if (record is null) { failed.Add((issue, "it is no longer in the library")); continue; }
                        var faceIds = db.GetFacesByFile(id).Select(f => f.Id).ToList();
                        bool wasActive = record.Activation is ActivationMode.Temporary or ActivationMode.Permanent;
                        if (wasActive) activation.Deactivate(faceIds);
                        db.RelinkFile(id, at, issue.FoundCompanion, library.IsInFontFolder(at) ? StorageKind.Vault : StorageKind.InPlace);
                        if (wasActive) activation.Activate(faceIds, record.Activation);
                        break;
                    }
                    case VerifyProblem.Changed when issue.FileId is long id:
                    {
                        var parsed = FontReader.ReadFile(issue.Path);
                        var record = db.GetFile(id);
                        bool wasActive = record?.Activation is ActivationMode.Temporary or ActivationMode.Permanent;
                        var faceIds = db.GetFacesByFile(id).Select(f => f.Id).ToList();
                        if (wasActive) activation.Deactivate(faceIds);
                        db.ReplaceFileFaces(id, issue.Path, parsed);
                        if (wasActive) activation.Activate(faceIds, record!.Activation);
                        break;
                    }
                    case VerifyProblem.Junk:
                    {
                        if (!File.Exists(issue.Path)) continue;
                        string relative = Path.GetRelativePath(library.VaultRoot, issue.Path);
                        string target = LibraryService.FreePath(Path.Combine(junkFolder, relative));
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Move(issue.Path, target);
                        break;
                    }
                    case VerifyProblem.MissingOriginal when issue.FileId is long id:
                        db.ForgetOriginalRecord(id);
                        break;
                    case VerifyProblem.OrphanRecord when issue.FileId is long id:
                        db.RemoveFile(id);
                        break;
                    default:
                        continue;
                }
                fixedCount++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FontParseException or InvalidOperationException)
            {
                failed.Add((issue, ex.Message));
            }
        }
        return (fixedCount, failed);
    }
}
