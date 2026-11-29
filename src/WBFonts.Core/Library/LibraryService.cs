using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Library;

public sealed record ImportProgress(int Done, int Total, string CurrentFile);

public sealed record ImportResult(int FilesAdded, int FacesAdded, int AlreadyPresent, IReadOnlyList<(string Path, string Reason)> Skipped)
{
    public IReadOnlyList<long> FaceIds { get; init; } = Array.Empty<long>();
    /// <summary>Faces that were already in the library, matched by the files that were offered again.</summary>
    public IReadOnlyList<long> ExistingFaceIds { get; init; } = Array.Empty<long>();
}

/// <summary>Adds font files to libraries, either copying them into the vault or leaving them in place.</summary>
/// <summary>What <see cref="LibraryService.Place"/> did: fonts moved from another library, service fonts newly linked, fonts newly added to the set.</summary>
public sealed record PlaceResult(int Moved, int Linked, int AddedToSet)
{
    public bool Changed => Moved + Linked + AddedToSet > 0;
}

/// <summary>What <see cref="LibraryService.DeleteFiles"/> did: the font files moved to the Deleted folder, the fonts they held, and where they went.</summary>
public sealed record DeleteResult(int Files, int Fonts, string? Folder, IReadOnlyList<(string Font, string Reason)> Failed)
{
    /// <summary>Each file moved: where it was, and where it is in the Deleted folder.</summary>
    public IReadOnlyList<(string Original, string Deleted)> Moves { get; init; } = Array.Empty<(string, string)>();
}

public sealed class LibraryService(Database db, string vaultRoot, ActivationService activation)
{
    /// <summary>
    /// The font folder: fonts copied into WBFonts are kept here, in folders by family, and its Deleted folder holds
    /// what WBFonts set aside instead of deleting. Changed with <see cref="Engine.MoveFontFolder"/>.
    /// </summary>
    public string VaultRoot { get; internal set; } = vaultRoot;

    /// <summary>Everything WBFonts sets aside instead of deleting outright. Never read as part of the library.</summary>
    public string DeletedRoot => Path.Combine(VaultRoot, DeletedFolderName);
    /// <summary>Font files deleted with <see cref="DeleteFiles"/>, in a dated folder for each time.</summary>
    public string DeletedFontsRoot => Path.Combine(DeletedRoot, "Deleted fonts");
    /// <summary>PostScript Type 1 files replaced by an OpenType or TrueType font.</summary>
    public string RetiredPostScriptRoot => Path.Combine(DeletedRoot, "Retired PostScript fonts");
    /// <summary>The original of each font file corrected in WBFonts, kept so it can be put back.</summary>
    public string OriginalsRoot => Path.Combine(DeletedRoot, "Originals of corrected fonts");
    public const string DeletedFolderName = "Deleted";

    /// <summary>Whether a path is inside the font folder (or is it).</summary>
    public bool IsInFontFolder(string path) => IsInside(path, VaultRoot);

    internal static bool IsInside(string path, string folder)
    {
        string root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        return (Path.GetFullPath(path).TrimEnd('\\') + "\\").StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Expands files and folders into the font files they contain, leaving out anything under <paramref name="skip"/>.</summary>
    public static List<string> CollectFontFiles(IEnumerable<string> paths, string? skip = null)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        foreach (string p in paths)
        {
            if (Directory.Exists(p))
            {
                foreach (string f in Directory.EnumerateFiles(p, "*", options))
                    if (FontReader.HasFontExtension(f) && (skip is null || !IsInside(f, skip)) && seen.Add(f)) result.Add(f);
            }
            else if (File.Exists(p) && seen.Add(p)) result.Add(p);
        }
        return result;
    }

    /// <summary>
    /// Imports font files into a library. With <paramref name="copyToVault"/> each file is copied into
    /// the vault and the original is left untouched; otherwise the catalogue points at the original.
    /// A font whose exact content is already in the library is counted as already present, not added twice.
    /// </summary>
    /// <summary>
    /// Puts fonts in one of the user's libraries, or in a set of it. The user's own fonts move to that library (a set
    /// holds only its own library's fonts). Windows, Adobe and Google fonts are linked instead: they stay where they
    /// are, nothing is copied, and the library and set refer to them. With <paramref name="copy"/>, the user's fonts
    /// from another library are linked too, so they also stay where they are (a drag with Ctrl held).
    /// </summary>
    public PlaceResult Place(IReadOnlyCollection<long> faceIds, long libraryId, long? setId = null, bool copy = false)
    {
        var local = db.GetLibraries().Where(l => l.Kind == LibraryKind.Local).Select(l => l.Id).ToHashSet();
        if (!local.Contains(libraryId)) throw new ArgumentException("Fonts can only be placed in one of your own libraries.", nameof(libraryId));
        if (setId is long set && db.GetSets(libraryId).All(s => s.Id != set)) throw new ArgumentException("The set is not in that library.", nameof(setId));
        var faces = db.GetFacesByIds(faceIds);
        var otherLibrary = faces.Where(f => local.Contains(f.LibraryId) && f.LibraryId != libraryId).Select(f => f.Id).ToList();
        var moving = copy ? new List<long>() : otherLibrary;
        var linkable = faces.Where(f => !local.Contains(f.LibraryId)).Select(f => f.Id).Concat(copy ? otherLibrary : Enumerable.Empty<long>()).ToList();
        var linking = linkable.Except(db.GetLinkedFaces(libraryId, linkable)).ToList();
        int joined = 0;
        db.InTransaction(() =>
        {
            if (moving.Count > 0) db.MoveFacesToLibrary(moving, libraryId);
            if (linking.Count > 0) db.LinkFaces(linking, libraryId);
            if (setId is long s)
            {
                var already = db.GetFaces(new FaceQuery { SetId = s, IncludeChildSets = false }).Select(f => f.Id).ToHashSet();
                var adding = faces.Select(f => f.Id).Where(id => !already.Contains(id)).ToList();
                db.AddFacesToSet(s, adding);
                joined = adding.Count;
            }
        });
        return new PlaceResult(moving.Count, linking.Count, joined);
    }

    public ImportResult Import(long libraryId, IEnumerable<string> paths, bool copyToVault,
        IProgress<ImportProgress>? progress = null, CancellationToken cancel = default,
        StorageKind? storageOverride = null, string sourceId = "")
    {
        var files = CollectFontFiles(paths, DeletedRoot);
        var skipped = new List<(string, string)>();
        var faceIds = new List<long>();
        var existing = new List<long>();
        int added = 0, faces = 0, present = 0, done = 0;
        var known = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var f in db.GetFaces(new FaceQuery { LibraryId = libraryId }))
            if (f.Fingerprint.Length > 0) known.TryAdd(f.Fingerprint, f.Id);
        // The original of a font corrected in this library is that font, not a new one.
        var inLibrary = known.Values.ToHashSet();
        foreach (var (print, faceId) in db.GetOriginalFingerprints())
            if (inLibrary.Contains(faceId)) known.TryAdd(print, faceId);

        foreach (var batch in files.Chunk(200))
        {
            cancel.ThrowIfCancellationRequested();
            db.InTransaction(() =>
            {
                foreach (string source in batch)
                {
                    progress?.Report(new ImportProgress(done++, files.Count, source));
                    try
                    {
                        var parsed = FontReader.ReadFile(source);
                        if (parsed.All(f => known.ContainsKey(f.Fingerprint)) || db.FindFileId(source) is not null)
                        {
                            present++;
                            existing.AddRange(parsed.Select(f => known.GetValueOrDefault(f.Fingerprint)).Where(id => id != 0));
                            continue;
                        }
                        var (stored, ids, isNew) = AddParsedFile(libraryId, source, parsed, copyToVault, storageOverride, sourceId);
                        if (!isNew) { present++; continue; }
                        faceIds.AddRange(ids);
                        for (int i = 0; i < stored.Count; i++) known.TryAdd(stored[i].Fingerprint, i < ids.Count ? ids[i] : 0);
                        added++;
                        faces += stored.Count;
                    }
                    catch (FontParseException ex) { skipped.Add((source, ex.Message)); }
                    catch (IOException ex) { skipped.Add((source, ex.Message)); }
                    catch (UnauthorizedAccessException ex) { skipped.Add((source, ex.Message)); }
                }
            });
        }
        progress?.Report(new ImportProgress(files.Count, files.Count, ""));
        return new ImportResult(added, faces, present, skipped) { FaceIds = faceIds, ExistingFaceIds = existing.Distinct().ToList() };
    }

    /// <summary>
    /// Catalogues one already-parsed file, copying it into the vault when asked. Returns the faces as stored,
    /// their ids, and whether the file was new to the catalogue.
    /// </summary>
    public (IReadOnlyList<FontFaceInfo> Faces, IReadOnlyList<long> Ids, bool IsNew) AddParsedFile(long libraryId, string source,
        IReadOnlyList<FontFaceInfo> parsed, bool copyToVault, StorageKind? storageOverride = null, string sourceId = "")
    {
        // A font already somewhere in the font folder is in the right place: it's added where it is, not copied beside itself.
        bool copy = copyToVault && !IsInFontFolder(source);
        string target = copy ? CopyIntoVault(source, parsed[0]) : source;
        if (!string.Equals(target, source, StringComparison.OrdinalIgnoreCase))
        {
            string? companion = parsed[0].CompanionPath is null ? null : Path.ChangeExtension(target, ".pfm");
            parsed = parsed.Select(f => f with { FilePath = target, CompanionPath = companion }).ToList();
        }
        bool isNew = db.FindFileId(target) is null;
        var ids = db.AddFile(libraryId, parsed, storageOverride ?? (copy ? StorageKind.Vault : StorageKind.InPlace), sourceId: sourceId);
        return (parsed, ids, isNew);
    }

    /// <summary>Vault path for a font: Vault\F\Family\PostScriptName-fingerprint.ext.</summary>
    public string VaultPathFor(FontFaceInfo face, string extension)
    {
        string family = SafeName(face.Family);
        string bucket = char.IsLetterOrDigit(family[0]) ? char.ToUpperInvariant(family[0]).ToString() : "_";
        string file = $"{SafeName(face.PostScriptName)}-{face.Fingerprint[..Math.Min(8, face.Fingerprint.Length)]}{extension.ToLowerInvariant()}";
        return Path.Combine(VaultRoot, bucket, family, file);
    }

    private string CopyIntoVault(string source, FontFaceInfo first)
    {
        string target = VaultPathFor(first, Path.GetExtension(source));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (!File.Exists(target)) File.Copy(source, target);
        if (first.CompanionPath is not null)
        {
            string companionTarget = Path.ChangeExtension(target, ".pfm");
            if (!File.Exists(companionTarget)) File.Copy(first.CompanionPath, companionTarget);
        }
        return target;
    }

    internal static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(name.Select(c => invalid.Contains(c) || c == '.' ? '_' : c).ToArray()).Trim();
        if (cleaned.Length > 60) cleaned = cleaned[..60].Trim();
        return cleaned.Length == 0 ? "Unnamed" : cleaned;
    }

    /// <summary>
    /// Removes faces from the catalogue, deactivating them first. Their files are never touched, copies in the font
    /// folder included: removing is undone by <see cref="Restore"/>, and only <see cref="DeleteFiles"/> moves files.
    /// <paramref name="deleteDownloads"/> also deletes files WBFonts downloaded itself (Google Fonts), for uninstalling them.
    /// </summary>
    public int Remove(IReadOnlyCollection<long> faceIds, bool deleteDownloads = false)
    {
        var rows = db.GetFacesByIds(faceIds).Where(f => !f.IsReadOnly).ToList();
        if (rows.Count == 0) return 0;
        var ids = rows.Select(f => f.Id).ToList();
        activation.Deactivate(ids);
        var orphans = db.RemoveFaces(ids);
        if (deleteDownloads) DeleteVaultFiles(orphans);
        return rows.Select(r => r.FileId).Distinct().Count();
    }

    /// <summary>Puts back catalogue rows taken out by a removal or a deletion, and switches fonts back on as they were.</summary>
    public PutBackResult Restore(CatalogueSnapshot snapshot)
    {
        var result = db.Restore(snapshot);
        foreach (var (ids, mode) in result.Active)
            if (mode is ActivationMode.Temporary or ActivationMode.Permanent) activation.Activate(ids, mode);
        return result;
    }

    /// <summary>
    /// Undoes <see cref="DeleteFiles"/>: moves the files back from the Deleted folder to where they were (a file whose
    /// place has been taken since stays in the Deleted folder), then puts back the catalogue rows. Returns the files moved back.
    /// </summary>
    public int UndoDelete(DeleteResult deleted, CatalogueSnapshot snapshot)
    {
        int back = 0;
        foreach (var (original, moved) in deleted.Moves)
        {
            try
            {
                if (!File.Exists(moved) || File.Exists(original)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                File.Move(moved, original);
                back++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        Restore(snapshot);
        // The dated folder goes when nothing but its notes is left in it.
        if (deleted.Folder is { } folder && Directory.Exists(folder) && IsInside(folder, DeletedFontsRoot))
        {
            try
            {
                var left = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                    .Where(f => Path.GetFileName(f) is not ("manifest.json" or "READ ME.txt")).Any();
                if (!left) Directory.Delete(folder, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return back;
    }

    /// <summary>
    /// Deletes the font files behind the given fonts: each file (with a PostScript font's .pfm, .afm and .inf) moves to a
    /// dated folder under <see cref="DeletedFontsRoot"/>, mirroring where it was, and leaves the catalogue with its sets,
    /// tags and favourites. A collection file goes as a whole. Windows, Adobe and Google fonts are never deleted here.
    /// </summary>
    public DeleteResult DeleteFiles(IReadOnlyCollection<long> faceIds, IProgress<ImportProgress>? progress = null)
    {
        var google = db.GetLibraries().Where(l => l.Kind == LibraryKind.Google).Select(l => l.Id).ToHashSet();
        var files = db.GetFacesByIds(faceIds).Where(f => CanDelete(f, google)).GroupBy(f => f.FileId).Select(g => g.First()).ToList();
        string stamp = DateTime.Now.ToString("yyyy-MM-dd HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string folder = Path.Combine(DeletedFontsRoot, stamp);
        var manifest = new List<DeletedEntry>();
        var moves = new List<(string, string)>();
        var failed = new List<(string, string)>();
        int fonts = 0, step = 0;
        foreach (var face in files)
        {
            progress?.Report(new ImportProgress(step++, files.Count, face.FilePath));
            var all = db.GetFacesByFile(face.FileId);
            var ids = all.Select(f => f.Id).ToList();
            var mode = face.Activation;
            bool wasActive = mode is ActivationMode.Temporary or ActivationMode.Permanent;
            try
            {
                if (wasActive) activation.Deactivate(ids); // Windows holds a loaded font's file open
                var moved = File.Exists(face.FilePath) ? MoveAside(face, folder) : new List<MovedFile>();
                db.RemoveFile(face.FileId);
                moves.AddRange(moved.Select(m => (m.Original, m.Deleted)));
                manifest.Add(new DeletedEntry(face.Family, all.Select(f => f.Style).ToList(), all.Select(f => f.PostScriptName).ToList(), moved));
                fonts += all.Count;
                wasActive = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add((face.DisplayName, "the file is in use or can't be moved. Close the apps using it and try again (" + ex.Message + ")"));
            }
            finally
            {
                if (wasActive) activation.Activate(ids, mode);
            }
        }
        if (manifest.Count > 0)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "manifest.json"),
                System.Text.Json.JsonSerializer.Serialize(manifest, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(folder, "READ ME.txt"),
                "WBFonts moved these font files here when you deleted them, instead of deleting them for good.\r\n" +
                "manifest.json lists each font and where its files were.\r\n" +
                "To bring one back, move its files back to where they were (or anywhere) and add them to WBFonts again.\r\n" +
                "To free the space, delete this folder.\r\n");
        }
        progress?.Report(new ImportProgress(files.Count, files.Count, ""));
        return new DeleteResult(manifest.Count, fonts, manifest.Count > 0 ? folder : null, failed) { Moves = moves };
    }

    /// <summary>Whether <see cref="DeleteFiles"/> deletes this font's file: the user's own fonts, not Windows, Adobe or Google ones.</summary>
    public static bool CanDelete(FaceRow face, IReadOnlySet<long> googleLibraries) =>
        !face.IsReadOnly && !googleLibraries.Contains(face.LibraryId) && face.Storage is StorageKind.Vault or StorageKind.InPlace;

    private sealed record DeletedEntry(string Family, IReadOnlyList<string> Styles, IReadOnlyList<string> PostScriptNames, IReadOnlyList<MovedFile> Files);
    private sealed record MovedFile(string Original, string Deleted);

    /// <summary>
    /// Moves a font's files into <paramref name="folder"/>: a file from the font folder keeps its place below it
    /// (A\Family\file.otf), any other mirrors its full path (D\Fonts\file.otf), so nothing collides.
    /// </summary>
    private List<MovedFile> MoveAside(FaceRow face, string folder)
    {
        var files = new List<string> { face.FilePath };
        if (face.CompanionPath is { } companion && File.Exists(companion)) files.Add(companion);
        if (face.Format == FontFormat.PostScriptType1)
            foreach (string ext in new[] { ".pfm", ".afm", ".inf" })
                if (Type1Converter.Companion(face.FilePath, ext) is { } f && !files.Contains(f, StringComparer.OrdinalIgnoreCase)) files.Add(f);
        var moved = new List<MovedFile>();
        try
        {
            foreach (string file in files)
            {
                string full = Path.GetFullPath(file);
                string relative = IsInFontFolder(full) ? Path.GetRelativePath(VaultRoot, full) : full.Replace(":", "").TrimStart('\\', '/');
                string target = FreePath(Path.Combine(folder, relative));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(full, target);
                moved.Add(new MovedFile(full, target));
            }
        }
        catch
        {
            // All of a font's files go, or none: put back the ones already moved.
            foreach (var m in moved) try { File.Move(m.Deleted, m.Original); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        if (face.Storage == StorageKind.Vault) RemoveEmptyFolder(Path.GetDirectoryName(face.FilePath));
        return moved;
    }

    /// <summary>Deletes a family folder WBFonts just emptied inside the font folder; a folder with anything left in it stays.</summary>
    private void RemoveEmptyFolder(string? dir)
    {
        try
        {
            if (dir is not null && IsInFontFolder(dir) && !IsInside(VaultRoot, dir) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static string FreePath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int i = 2; ; i++) { string p = Path.Combine(dir, $"{stem} ({i}){ext}"); if (!File.Exists(p)) return p; }
    }

    public void DeleteLibrary(long libraryId)
    {
        var ids = db.GetFaces(new FaceQuery { LibraryId = libraryId }).Select(f => f.Id).ToList();
        activation.Deactivate(ids);
        db.DeleteLibrary(libraryId); // its fonts' files stay, as when removing fonts
    }

    /// <summary>Folders outside the font folder whose files are WBFonts' own to delete: Google Fonts downloads.</summary>
    internal List<string> OwnedFolders { get; } = new();

    internal void DeleteVaultFiles(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            // Only ever delete inside the font folder or WBFonts' own download folder, whatever the catalogue says.
            if (!IsInFontFolder(path) && !OwnedFolders.Any(f => IsInside(path, f))) continue;
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Checks that every managed file still exists and flags the ones that do not. Returns the number missing.</summary>
    public int VerifyFiles()
    {
        int missing = 0;
        foreach (var storage in new[] { StorageKind.Vault, StorageKind.InPlace })
            foreach (var file in db.GetFiles(storage))
            {
                bool gone = !File.Exists(file.Path);
                db.SetFileMissing(file.Id, gone);
                if (gone) missing++;
            }
        return missing;
    }

    /// <summary>Copies the font files behind the given faces into a folder, for handing to a printer or colleague.</summary>
    public int Export(IReadOnlyCollection<long> faceIds, string folder)
    {
        Directory.CreateDirectory(folder);
        int copied = 0;
        foreach (var group in db.GetFacesByIds(faceIds).Where(f => f.Storage != StorageKind.Adobe).GroupBy(f => f.FileId))
        {
            var face = group.First();
            foreach (string? source in new[] { face.FilePath, face.CompanionPath })
            {
                if (source is null || !File.Exists(source)) continue;
                string ext = Path.GetExtension(source);
                string name = face.Storage == StorageKind.Vault ? SafeName(face.PostScriptName) + ext : Path.GetFileName(source);
                string target = Path.Combine(folder, name);
                if (!File.Exists(target)) { File.Copy(source, target); copied++; }
            }
        }
        return copied;
    }

    public sealed record CollectResult(string Location, int FilesCopied, int FontsListed, int AdobeLeftOut, int Missing);

    /// <summary>
    /// Collects the font files behind the given faces for handing to a printer or colleague: a folder (or
    /// a zip of it) holding the files under readable names and a text report listing every font.
    /// Adobe fonts are listed in the report but never copied; their licence keeps them inside Creative Cloud.
    /// </summary>
    public CollectResult Collect(IReadOnlyCollection<long> faceIds, string parentFolder, string name, bool zip)
    {
        string folder = Path.Combine(parentFolder, SafeName(name));
        for (int n = 2; Directory.Exists(folder) || File.Exists(folder + ".zip"); n++) folder = Path.Combine(parentFolder, $"{SafeName(name)} ({n})");
        Directory.CreateDirectory(folder);
        var faces = db.GetFacesByIds(faceIds).OrderBy(f => f.Family, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Weight).ThenBy(f => f.Style).ToList();
        var report = new System.Text.StringBuilder();
        report.AppendLine($"{name} — fonts collected by WBFonts on {DateTime.Now:yyyy-MM-dd HH:mm}").AppendLine();
        int copied = 0, adobe = 0, missing = 0;
        var done = new HashSet<long>();
        foreach (var family in faces.GroupBy(f => f.Family, StringComparer.OrdinalIgnoreCase))
        {
            report.AppendLine(family.Key);
            foreach (var face in family)
            {
                string note;
                if (face.Storage == StorageKind.Adobe) { adobe++; note = "not included: activate it through Adobe Fonts"; }
                else if (!File.Exists(face.FilePath)) { missing++; note = "not included: the file is missing"; }
                else
                {
                    string target = Path.Combine(folder, SafeName(family.Key), Path.GetFileName(face.FilePath));
                    if (face.Storage == StorageKind.Vault)
                        target = Path.Combine(folder, SafeName(family.Key), SafeName(face.PostScriptName) + Path.GetExtension(face.FilePath));
                    if (done.Add(face.FileId))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(face.FilePath, target, true);
                        copied++;
                        if (face.CompanionPath is not null && File.Exists(face.CompanionPath))
                        { File.Copy(face.CompanionPath, Path.ChangeExtension(target, ".pfm"), true); copied++; }
                    }
                    note = Path.GetFileName(target);
                }
                report.AppendLine($"    {face.Style,-24} {face.PostScriptName,-40} {face.Version,-10} {note}");
            }
            report.AppendLine();
        }
        report.AppendLine("Check each font's licence before passing it on.");
        File.WriteAllText(Path.Combine(folder, "Fonts in this collection.txt"), report.ToString());
        if (!zip) return new CollectResult(folder, copied, faces.Count, adobe, missing);
        string archive = folder + ".zip";
        System.IO.Compression.ZipFile.CreateFromDirectory(folder, archive, System.IO.Compression.CompressionLevel.Optimal, false);
        Directory.Delete(folder, true);
        return new CollectResult(archive, copied, faces.Count, adobe, missing);
    }
}
