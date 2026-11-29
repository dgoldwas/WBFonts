using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Library;

/// <summary>How a correction is carried out.</summary>
public sealed record FixOptions
{
    /// <summary>Move and rename the files to match their new names: a new vault folder, or for fonts kept in place, the family folder and file name when those followed the old names.</summary>
    public bool MoveFiles { get; init; } = true;
    /// <summary>When fonts move into another family, take each one's style from what its old family name added ("Badhouse Light" into "Badhouse" makes it "Light").</summary>
    public bool StylesFromOldFamily { get; init; } = true;
}

/// <summary>One face to be corrected, with the names it will have.</summary>
public sealed record PlannedFix(FaceRow Face, FontEdit Edit, FontNames Names)
{
    public bool RenamesPostScript => !Names.PostScriptName.Equals(Face.PostScriptName, StringComparison.Ordinal);
}

/// <summary>One file to be rewritten: every face in it that changes.</summary>
public sealed record PlannedFile(long FileId, string Path, StorageKind Storage, ActivationMode Activation, IReadOnlyList<PlannedFix> Fixes)
{
    public bool IsActive => Activation is ActivationMode.Temporary or ActivationMode.Permanent;
}

/// <summary>What a correction would do, before anything is written.</summary>
public sealed record FixPlan(IReadOnlyList<PlannedFile> Files, IReadOnlyList<(FaceRow Face, string Reason)> Refused, IReadOnlyList<string> Warnings, FixOptions Options)
{
    public int Fonts => Files.Sum(f => f.Fixes.Count);
    public int ActiveFiles => Files.Count(f => f.IsActive);
    public IReadOnlyList<string> InPlaceFolders => Files.Where(f => f.Storage == StorageKind.InPlace)
        .Select(f => System.IO.Path.GetDirectoryName(f.Path) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

public sealed record FixResult(int Corrected, IReadOnlyList<(string Font, string Reason)> Failed)
{
    public IReadOnlyList<long> FaceIds { get; init; } = Array.Empty<long>();
}

/// <summary>
/// Corrects fonts permanently: the names, weight, width, slope, foundry and classification are written into the font file
/// itself, the file is moved and renamed to match, and the catalogue is updated by reading the file again, so the fonts keep
/// their sets, tags, favourites and notes. Only fonts held in the user's own libraries are changed; Windows, Adobe and Google
/// fonts belong to their services. The first time a file is corrected its original is kept in the font folder's
/// Deleted\Originals of corrected fonts folder, so <see cref="RestoreOriginals"/> can always put the font back as it came. The names a face had before are
/// remembered, so documents that use them still find it.
/// </summary>
public sealed class FontFixService(Database db, LibraryService library, ActivationService activation)
{
    public string OriginalsRoot => library.OriginalsRoot;
    private const string VaultPrefix = "vault:";

    public FixPlan Plan(IReadOnlyCollection<long> faceIds, FontEdit edit, FixOptions? options = null)
    {
        options ??= new FixOptions();
        var kinds = db.GetLibraries().ToDictionary(l => l.Id, l => l.Kind);
        var refused = new List<(FaceRow, string)>();
        var warnings = new List<string>();
        var fixes = new List<PlannedFix>();
        var claimed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var face in db.GetFacesByIds(faceIds).OrderBy(f => f.Family, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Weight))
        {
            if (Refusal(face, kinds, edit) is string reason) { refused.Add((face, reason)); continue; }
            var e = edit;
            if (e.Family is { } family && e.Style is null && options.StylesFromOldFamily)
                e = e with { Style = FaceFixes.SuggestStyle(family, face.Family, face.Style) };
            if (e.ChangePostScriptName && face.Format == FontFormat.OpenTypePS)
            {
                e = e with { ChangePostScriptName = false };
                warnings.Add($"{face.DisplayName} keeps its PostScript name {face.PostScriptName}: an OpenType PS font's outlines carry the name too.");
            }
            e = WithoutNoOps(e, face);
            if (e.IsEmpty) continue;
            var names = FontNaming.Derive(e.Family ?? face.Family, e.Style ?? face.Style, e.Italic ?? face.IsItalic,
                e.ChangePostScriptName ? null : face.PostScriptName);
            if (!names.PostScriptName.Equals(face.PostScriptName, StringComparison.Ordinal))
            {
                if (db.FindByPostScriptName(names.PostScriptName).Any(f => f.FileId != face.FileId) ||
                    (claimed.TryGetValue(names.PostScriptName, out long other) && other != face.Id))
                {
                    refused.Add((face, $"another font is already called {names.PostScriptName}"));
                    continue;
                }
                claimed[names.PostScriptName] = face.Id;
            }
            fixes.Add(new PlannedFix(face, e, names));
        }
        var files = fixes.GroupBy(f => f.Face.FileId)
            .Select(g => new PlannedFile(g.Key, g.First().Face.FilePath, g.First().Face.Storage, g.First().Face.Activation, g.ToList())).ToList();
        foreach (var f in files.Where(f => f.Fixes[0].Face.IsCollection))
            warnings.Add($"{Path.GetFileName(f.Path)} is a collection: the other fonts in it are kept as they are.");
        foreach (var fix in fixes.Where(f => f.RenamesPostScript))
            warnings.Add($"{fix.Face.PostScriptName} becomes {fix.Names.PostScriptName}. Documents that use it still find it in WBFonts, but apps will ask to replace the font.");
        return new FixPlan(files, refused, warnings, options);
    }

    private static string? Refusal(FaceRow face, Dictionary<long, LibraryKind> kinds, FontEdit edit)
    {
        if (face.Storage == StorageKind.System) return "it's a Windows font";
        if (face.Storage == StorageKind.Adobe) return "it's an Adobe font";
        if (kinds.GetValueOrDefault(face.LibraryId) == LibraryKind.Google) return "it's a Google font, which an update would replace; add a copy to one of your libraries to correct it";
        if (face.Missing || !File.Exists(face.FilePath)) return "its file is missing";
        if (face.Format == FontFormat.PostScriptType1) return "it's a PostScript Type 1 font; convert it to OpenType first with Clean up PostScript fonts";
        if (face.IsVariable && (edit.Style is not null || edit.Weight is not null || edit.Width is not null || edit.Italic is not null))
            return "it's a variable font, whose styles are named inside it; only its family and foundry can be corrected";
        return null;
    }

    /// <summary>Leaves out every value that is already what the font says.</summary>
    private static FontEdit WithoutNoOps(FontEdit e, FaceRow f) => e with
    {
        Family = e.Family is { } fam && !fam.Trim().Equals(f.Family, StringComparison.Ordinal) ? fam.Trim() : null,
        Style = e.Style is { } st && !st.Trim().Equals(f.Style, StringComparison.Ordinal) ? st.Trim() : null,
        Weight = e.Weight is { } w && w != f.Weight ? w : null,
        Width = e.Width is { } wd && wd != f.Width ? wd : null,
        Italic = e.Italic is { } it && it != f.IsItalic ? it : null,
        Foundry = e.Foundry is { } fo && !fo.Trim().Equals(f.Foundry, StringComparison.Ordinal) ? fo.Trim() : null,
        Classification = e.Classification is { } c && !c.Equals(f.Classification, StringComparison.Ordinal) ? c : null,
    };

    /// <summary>Rewrites the planned files. A file that can't be changed is left exactly as it was, and reported.</summary>
    public FixResult Run(FixPlan plan, IProgress<ImportProgress>? progress = null)
    {
        var failed = new List<(string, string)>();
        var done = new List<long>();
        int corrected = 0, step = 0;
        foreach (var file in plan.Files)
        {
            progress?.Report(new ImportProgress(step++, plan.Files.Count, file.Path));
            string name = file.Fixes.Count == 1 ? file.Fixes[0].Face.DisplayName : Path.GetFileName(file.Path);
            try
            {
                RewriteFile(file, plan.Options);
                corrected += file.Fixes.Count;
                done.AddRange(file.Fixes.Select(f => f.Face.Id));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add((name, "the file is in use or can't be written. Close the apps using it and try again (" + ex.Message + ")"));
            }
            catch (Exception ex) when (ex is FontParseException or NotSupportedException or InvalidOperationException or ArgumentException)
            {
                failed.Add((name, ex.Message));
            }
        }
        progress?.Report(new ImportProgress(plan.Files.Count, plan.Files.Count, ""));
        if (done.Count > 0) SessionFonts.Forget();
        return new FixResult(corrected, failed) { FaceIds = done };
    }

    private void RewriteFile(PlannedFile plan, FixOptions options)
    {
        var record = db.GetFile(plan.FileId) ?? throw new InvalidOperationException("The font is no longer in the catalogue.");
        var before = db.GetFacesByFile(plan.FileId);
        string oldPath = record.Path;
        byte[] original = File.ReadAllBytes(oldPath);
        byte[] rewritten = FontRewriter.Rewrite(original, plan.Fixes.ToDictionary(f => f.Face.FaceIndex, f => f.Edit));
        var after = FontReader.ReadBytes(rewritten, oldPath);
        string target = options.MoveFiles ? TargetPath(record, before, after) : oldPath;
        if (!SamePath(target, oldPath)) target = FreePath(target);

        var faceIds = before.Select(f => f.Id).ToList();
        var mode = record.Activation;
        bool wasActive = mode is ActivationMode.Temporary or ActivationMode.Permanent;
        if (wasActive) activation.Deactivate(faceIds); // Windows holds a loaded font's file open
        string? written = null, backup = null;
        try
        {
            if (db.GetOriginal(plan.FileId) is null) backup = KeepOriginal(plan.FileId, oldPath, original);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string temp = target + ".wbtmp";
            File.WriteAllBytes(temp, rewritten);
            try { File.Move(temp, target, overwrite: SamePath(target, oldPath)); }
            catch { TryDelete(temp); throw; }
            if (!SamePath(target, oldPath)) written = target;

            db.InTransaction(() =>
            {
                if (backup is not null)
                    db.AddOriginal(plan.FileId, ToStored(oldPath), Path.GetRelativePath(library.VaultRoot, backup), before.Select(f => f.Fingerprint));
                foreach (var fix in plan.Fixes.Where(f => f.Edit.ChangesNames))
                    db.AddAlias(new FaceAlias(fix.Face.Id, fix.Face.PostScriptName, fix.Face.Family, fix.Face.GdiFamily, fix.Face.Style, fix.Face.FullName));
                db.ReplaceFileFaces(plan.FileId, target, after.Select(f => f with { FilePath = target }).ToList());
                foreach (var old in before) db.CarryClassification(old.Fingerprint, after[old.FaceIndex].Fingerprint);
                foreach (var fix in plan.Fixes.Where(f => f.Edit.Classification is not null))
                    db.SetClassification(new[] { fix.Face.Id }, fix.Edit.Classification!);
            });
            written = backup = null;
            if (!SamePath(target, oldPath)) RemoveOld(oldPath, record.Storage);
        }
        catch
        {
            if (written is not null) TryDelete(written);
            if (backup is not null) TryDelete(backup);
            throw;
        }
        finally
        {
            if (wasActive) activation.Activate(faceIds, mode);
        }
    }

    /// <summary>Where a corrected file belongs: its new vault folder, or beside the old one with the folder and file renamed where they followed the old names.</summary>
    private string TargetPath(Database.FileRecord file, IReadOnlyList<FaceRow> before, IReadOnlyList<FontFaceInfo> after)
    {
        string ext = Path.GetExtension(file.Path);
        if (file.Storage == StorageKind.Vault) return library.VaultPathFor(after[0], ext);
        string dir = Path.GetDirectoryName(file.Path)!;
        string stem = Path.GetFileNameWithoutExtension(file.Path);
        var first = before[0];
        bool oneFamily = after.Select(f => f.Family).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
        string folder = Path.GetFileName(dir);
        if (oneFamily && before.All(b => !b.Family.Equals(after[0].Family, StringComparison.OrdinalIgnoreCase))
            && (Same(folder, first.Family) || Same(folder, first.GdiFamily)) && Path.GetDirectoryName(dir) is { } parent)
            dir = Path.Combine(parent, LibraryService.SafeName(after[0].Family));
        if (before.Count == 1)
        {
            if (Same(stem, first.PostScriptName)) stem = LibraryService.SafeName(after[0].PostScriptName);
            else if (Same(stem, first.FullName)) stem = LibraryService.SafeName(after[0].FullName);
            else if (Same(stem, first.DisplayName)) stem = LibraryService.SafeName($"{after[0].Family} {after[0].Style}");
        }
        return Path.Combine(dir, stem + ext);
    }

    private static bool Same(string name, string fontName) =>
        name.Equals(fontName, StringComparison.OrdinalIgnoreCase) || name.Equals(LibraryService.SafeName(fontName), StringComparison.OrdinalIgnoreCase);

    /// <summary>Copies a file as it came into the originals folder, the first time it is corrected. Returns the copy's path.</summary>
    private string KeepOriginal(long fileId, string path, byte[] data)
    {
        // Named for the file's content, not its number in this catalogue: in a font folder shared between computers,
        // two of them correcting different fonts must never pick the same folder.
        string folder = Path.Combine(OriginalsRoot, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data), 0, 6).ToLowerInvariant());
        Directory.CreateDirectory(folder);
        string readMe = Path.Combine(OriginalsRoot, "READ ME.txt");
        if (!File.Exists(readMe))
            File.WriteAllText(readMe, "WBFonts keeps here the original of every font file you corrected, as it was before.\r\n" +
                "To put one back, select the font in WBFonts and choose Put back the original font.\r\n");
        string backup = Path.Combine(folder, Path.GetFileName(path));
        File.WriteAllBytes(backup, data);
        if (new FileInfo(backup).Length != data.Length) throw new IOException("The copy of the original font couldn't be saved.");
        return backup;
    }

    private string ToStored(string path)
    {
        string root = Path.GetFullPath(library.VaultRoot).TrimEnd('\\') + "\\";
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase) ? VaultPrefix + Path.GetRelativePath(root, path) : path;
    }

    private string FromStored(string stored) =>
        stored.StartsWith(VaultPrefix, StringComparison.Ordinal) ? Path.Combine(library.VaultRoot, stored[VaultPrefix.Length..]) : stored;

    private void RemoveOld(string path, StorageKind storage)
    {
        if (storage == StorageKind.Vault) library.DeleteVaultFiles(new[] { path });
        else TryDelete(path);
        // An emptied family folder goes too. Only folders WBFonts just emptied: a folder with anything left in it stays.
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Puts corrected fonts back as they came: the kept original replaces the corrected file, under its original name and folder.</summary>
    public FixResult RestoreOriginals(IReadOnlyCollection<long> faceIds, IProgress<ImportProgress>? progress = null)
    {
        var failed = new List<(string, string)>();
        var done = new List<long>();
        var files = db.GetFacesByIds(faceIds).Where(f => f.Corrected).GroupBy(f => f.FileId).Select(g => g.First()).ToList();
        int restored = 0, step = 0;
        foreach (var face in files)
        {
            progress?.Report(new ImportProgress(step++, files.Count, face.FilePath));
            try { done.AddRange(Restore(face.FileId)); restored++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add((face.DisplayName, "the file is in use or can't be written. Close the apps using it and try again (" + ex.Message + ")"));
            }
            catch (Exception ex) when (ex is FontParseException or InvalidOperationException) { failed.Add((face.DisplayName, ex.Message)); }
        }
        progress?.Report(new ImportProgress(files.Count, files.Count, ""));
        if (done.Count > 0) SessionFonts.Forget();
        return new FixResult(restored, failed) { FaceIds = done };
    }

    private IReadOnlyList<long> Restore(long fileId)
    {
        var record = db.GetFile(fileId) ?? throw new InvalidOperationException("The font is no longer in the catalogue.");
        var original = db.GetOriginal(fileId) ?? throw new InvalidOperationException("This font wasn't corrected in WBFonts.");
        string backup = Path.Combine(library.VaultRoot, original.BackupPath);
        if (!File.Exists(backup)) throw new InvalidOperationException("The original file kept for this font can't be found.");
        var before = db.GetFacesByFile(fileId);
        var restoredFaces = FontReader.ReadFile(backup);
        string target = FromStored(original.OriginalPath);
        if (!Directory.Exists(Path.GetDirectoryName(target)) && record.Storage == StorageKind.InPlace)
            target = Path.Combine(Path.GetDirectoryName(record.Path)!, Path.GetFileName(target));
        if (!SamePath(target, record.Path)) target = FreePath(target);

        var faceIds = before.Select(f => f.Id).ToList();
        var mode = record.Activation;
        bool wasActive = mode is ActivationMode.Temporary or ActivationMode.Permanent;
        if (wasActive) activation.Deactivate(faceIds);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string temp = target + ".wbtmp";
            File.Copy(backup, temp, true);
            try { File.Move(temp, target, overwrite: SamePath(target, record.Path)); }
            catch { TryDelete(temp); throw; }
            db.InTransaction(() =>
            {
                db.ReplaceFileFaces(fileId, target, restoredFaces.Select(f => f with { FilePath = target }).ToList());
                foreach (var old in before) db.CarryClassification(old.Fingerprint, restoredFaces[old.FaceIndex].Fingerprint);
                db.DeleteOriginal(fileId);
            });
            if (!SamePath(target, record.Path)) RemoveOld(record.Path, record.Storage);
            TryDelete(backup);
            try { Directory.Delete(Path.GetDirectoryName(backup)!); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        finally
        {
            if (wasActive) activation.Activate(faceIds, mode);
        }
        return faceIds;
    }

    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static string FreePath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int i = 2; ; i++) { string p = Path.Combine(dir, $"{stem} ({i}){ext}"); if (!File.Exists(p)) return p; }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Suggestions for corrections, used to fill in the dialog and to carry style names across when fonts change family.</summary>
public static class FaceFixes
{
    public static readonly (int Value, string Name)[] Weights =
    {
        (100, "Thin"), (200, "Extra Light"), (300, "Light"), (400, "Regular"), (500, "Medium"),
        (600, "Semibold"), (700, "Bold"), (800, "Extra Bold"), (900, "Black"),
    };

    public static readonly (int Value, string Name)[] Widths =
    {
        (1, "Ultra Condensed"), (2, "Extra Condensed"), (3, "Condensed"), (4, "Semi Condensed"), (5, "Normal"),
        (6, "Semi Expanded"), (7, "Expanded"), (8, "Extra Expanded"), (9, "Ultra Expanded"),
    };

    /// <summary>
    /// What foundries also call each width class. Compressed is usually narrower than Condensed, so it sits at Extra Condensed;
    /// Extended is the same as Expanded.
    /// </summary>
    public static readonly IReadOnlyDictionary<int, string> WidthAliases = new Dictionary<int, string>
    {
        [1] = "Ultra Compressed", [2] = "Compressed", [3] = "Narrow",
        [6] = "Semi Extended", [7] = "Extended, Wide", [8] = "Extra Extended", [9] = "Ultra Extended",
    };

    /// <summary>A width class as the editing list shows it: "7 Expanded · Extended, Wide".</summary>
    public static string WidthLabel(int width) =>
        $"{width} {WidthName(width)}" + (WidthAliases.TryGetValue(width, out var also) ? " · " + also : "");

    public static string WidthName(int width) => Widths.FirstOrDefault(w => w.Value == width).Name ?? width.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The style a font takes when it moves into <paramref name="targetFamily"/>: what its old family name added to the new one.
    /// "Badhouse Light" / Regular into "Badhouse" is "Light"; "Badhouse Light" / Italic is "Light Italic". Otherwise its style is kept.
    /// </summary>
    public static string SuggestStyle(string targetFamily, string fontFamily, string fontStyle)
    {
        targetFamily = targetFamily.Trim();
        if (!fontFamily.StartsWith(targetFamily + " ", StringComparison.OrdinalIgnoreCase)) return fontStyle;
        string extra = fontFamily[targetFamily.Length..].Trim();
        if (extra.Length == 0) return fontStyle;
        string s = fontStyle.Trim();
        if (s.Length == 0 || s is "Regular" or "Roman" or "Book" or "Normal" or "Plain") return extra;
        if (s.StartsWith(extra, StringComparison.OrdinalIgnoreCase)) return s;
        return $"{extra} {s}";
    }

    /// <summary>The weight a style name implies ("Light" 300, "Semibold" 600), or null when it names none.</summary>
    public static int? SuggestWeight(string style)
    {
        int w = FontReader.WeightFromName(style);
        if (w != 400) return w;
        string s = style.ToLowerInvariant();
        return s.Contains("regular") || s.Contains("roman") || s.Contains("book") || s.Contains("normal") ? 400 : null;
    }
}
