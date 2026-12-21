using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Activation;

public enum ActivationProblem
{
    /// <summary>The font is owned by Windows or Adobe; WBFonts does not switch it.</summary>
    ReadOnly,
    /// <summary>The file is no longer where the catalogue says it is.</summary>
    FileMissing,
    /// <summary>A font with the same PostScript name is installed in Windows or active through Adobe.</summary>
    ConflictsWithExternalFont,
    /// <summary>Another catalogued font with the same PostScript name is active.</summary>
    ConflictsWithActiveFont,
    /// <summary>Windows refused to load the file.</summary>
    LoadFailed,
}

public sealed record ActivationIssue(FaceRow Face, ActivationProblem Problem, FaceRow? Other = null)
{
    public string Describe() => Problem switch
    {
        ActivationProblem.ReadOnly => $"{Face.DisplayName} is managed by {(Face.Storage == StorageKind.Adobe ? "Adobe Creative Cloud" : "Windows")}.",
        ActivationProblem.FileMissing => $"{Face.DisplayName}: the file is missing ({Face.FilePath}).",
        ActivationProblem.ConflictsWithExternalFont =>
            $"{Face.DisplayName} has the same PostScript name as a font already active through {(Other?.Storage == StorageKind.Adobe ? "Adobe" : "Windows")}.",
        ActivationProblem.ConflictsWithActiveFont => $"{Face.DisplayName} conflicts with the active font {Other?.DisplayName} ({Other?.Version}).",
        _ => $"{Face.DisplayName}: Windows could not load the font.",
    };
}

public sealed record ActivationResult(int FilesChanged, IReadOnlyList<ActivationIssue> Issues)
{
    public bool Succeeded => Issues.Count == 0;
}

/// <summary>
/// Activates and deactivates catalogued fonts for the current Windows session and keeps the
/// catalogue's record of what is active in step with what was actually loaded.
/// </summary>
public sealed class ActivationService(Database db, IFontLoader loader, ISessionMarker session)
{
    private const int MaxRemovePasses = 16;
    public const string ReapplySetting = "activation.reapply";

    /// <summary>Raised after any change in what WBFonts has active.</summary>
    public event Action? Changed;

    /// <summary>
    /// Raised (on the calling thread) after font files were loaded into or taken out of Windows by
    /// <see cref="Activate"/> or <see cref="Deactivate"/>: one face per file, and whether a plug-in asked for it.
    /// </summary>
    public event Action<FilesSwitched>? FilesSwitched;

    [ThreadStatic] private static bool t_forPlugin;

    /// <summary>Runs <paramref name="work"/> marking the switches it makes as asked for by a plug-in (see <see cref="FilesSwitched"/>).</summary>
    public static T ForPlugin<T>(Func<T> work)
    {
        t_forPlugin = true;
        try { return work(); }
        finally { t_forPlugin = false; }
    }

    private void RaiseSwitched(List<FaceRow> on, List<FaceRow> off)
    {
        if (on.Count + off.Count > 0) FilesSwitched?.Invoke(new FilesSwitched(on, off, t_forPlugin));
    }

    public static string ActivationString(string path, string? companion) =>
        companion is not null && Path.GetExtension(path).Equals(".pfb", StringComparison.OrdinalIgnoreCase)
            ? companion + "|" + path : path;

    // ---- private copies -----------------------------------------------------
    // Windows keeps an active font's file open, so the file can't be replaced, moved or deleted. In a font folder that
    // another program keeps in step with other computers that makes its sync fail, and lets a change made elsewhere pull
    // a font out from under a document. So fonts there are loaded from a copy of their own, outside the font folder.

    /// <summary>Says which font files are loaded from a private copy: those in a shared font folder. Not set: none are.</summary>
    public Func<string, bool>? UsesPrivateCopy { get; set; }

    /// <summary>Where the private copies are kept, a folder for each active file.</summary>
    public string? CopiesFolder { get; set; }

    /// <summary>The activation string for a file as loaded: from its private copy when it has one.</summary>
    private static string LoadedString(string path, string? companion, string? loaded) =>
        loaded is null ? ActivationString(path, companion)
            : ActivationString(loaded, companion is null ? null : Path.Combine(Path.GetDirectoryName(loaded)!, Path.GetFileName(companion)));

    /// <summary>Copies a font file (and a Type 1 font's .pfm) to its own folder for loading. Null when the file loads where it is.</summary>
    private string? MakeCopy(long fileId, string path, string? companion)
    {
        if (CopiesFolder is null || UsesPrivateCopy?.Invoke(path) != true) return null;
        string name = "f" + fileId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (string folder in new[] { Path.Combine(CopiesFolder, name), Path.Combine(CopiesFolder, name + "-" + Guid.NewGuid().ToString("N")[..8]) })
        {
            try
            {
                Directory.CreateDirectory(folder);
                string copy = Path.Combine(folder, Path.GetFileName(path));
                File.Copy(path, copy, true);
                if (companion is not null && File.Exists(companion)) File.Copy(companion, Path.Combine(folder, Path.GetFileName(companion)), true);
                return copy;
            }
            // An earlier copy still held by Windows: use a folder of its own rather than load old data.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null; // couldn't copy: load it where it is
    }

    private void DeleteCopy(string? loaded)
    {
        if (loaded is null || CopiesFolder is null || Path.GetDirectoryName(loaded) is not { } folder || !Library.LibraryService.IsInside(folder, CopiesFolder)
            || Library.LibraryService.IsInside(CopiesFolder, folder)) return;
        try { Directory.Delete(folder, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Deletes copies no active font uses any more (left by a crash, or by an app that still held the file).</summary>
    private void SweepCopies()
    {
        if (CopiesFolder is null || !Directory.Exists(CopiesFolder)) return;
        var used = db.GetManagedActiveFiles().Where(f => f.Loaded is not null).Select(f => Path.GetDirectoryName(f.Loaded!)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string folder in Directory.GetDirectories(CopiesFolder))
                if (!used.Contains(folder)) DeleteCopy(Path.Combine(folder, "x"));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Activates the files behind the given faces. Fonts that clash with an active font of the same
    /// PostScript name are skipped unless <paramref name="replaceConflicts"/> is set, in which case the
    /// clashing catalogued font is deactivated first. Clashes with Windows or Adobe fonts are never overridden.
    /// </summary>
    public ActivationResult Activate(IReadOnlyCollection<long> faceIds, ActivationMode mode, bool replaceConflicts = false)
    {
        if (mode is not (ActivationMode.Temporary or ActivationMode.Permanent))
            throw new ArgumentException("Fonts can be activated temporarily or permanently.", nameof(mode));
        var issues = new List<ActivationIssue>();
        var on = new List<FaceRow>();
        var off = new List<FaceRow>();
        int changed = 0;
        foreach (var group in db.GetFacesByIds(faceIds).GroupBy(f => f.FileId))
        {
            var first = group.First();
            if (first.IsReadOnly) { issues.Add(new(first, ActivationProblem.ReadOnly)); continue; }
            var faces = db.GetFacesByFile(first.FileId); // every face in the file becomes active together
            if (first.Activation is ActivationMode.Temporary or ActivationMode.Permanent)
            {
                if (first.Activation != mode) { db.SetFileActivation(first.FileId, mode); changed++; }
                continue;
            }
            if (!File.Exists(first.FilePath))
            {
                db.SetFileMissing(first.FileId, true);
                issues.Add(new(first, ActivationProblem.FileMissing));
                continue;
            }
            if (first.Missing) db.SetFileMissing(first.FileId, false);

            var conflict = FindConflict(faces);
            if (conflict is not null)
            {
                bool external = conflict.Value.Other.Activation == ActivationMode.External;
                if (external || !replaceConflicts)
                {
                    issues.Add(new(conflict.Value.Face,
                        external ? ActivationProblem.ConflictsWithExternalFont : ActivationProblem.ConflictsWithActiveFont, conflict.Value.Other));
                    continue;
                }
                // Clear every clashing catalogued font, not just the first one found.
                var blockers = faces.SelectMany(f => db.FindByPostScriptName(f.PostScriptName))
                    .Where(o => o.FileId != first.FileId && (o.Activation is ActivationMode.Temporary or ActivationMode.Permanent))
                    .GroupBy(o => o.FileId).Select(g => g.First()).ToList();
                foreach (var b in blockers) { Unload(b); off.Add(b); changed++; }
            }

            string? copy = MakeCopy(first.FileId, first.FilePath, first.CompanionPath);
            if (loader.Add(LoadedString(first.FilePath, first.CompanionPath, copy)) > 0)
            {
                db.SetFileLoaded(first.FileId, mode, copy);
                on.Add(first);
                changed++;
            }
            else
            {
                DeleteCopy(copy);
                issues.Add(new(first, ActivationProblem.LoadFailed));
            }
        }
        Finish(changed);
        RaiseSwitched(on, off);
        return new ActivationResult(changed, issues);
    }

    private (FaceRow Face, FaceRow Other)? FindConflict(IReadOnlyList<FaceRow> faces)
    {
        (FaceRow, FaceRow)? managed = null;
        foreach (var face in faces)
        {
            foreach (var other in db.FindByPostScriptName(face.PostScriptName))
            {
                if (other.FileId == face.FileId || !other.IsActive) continue;
                if (other.Activation == ActivationMode.External) return (face, other); // cannot be overridden: report first
                managed ??= (face, other);
            }
        }
        return managed;
    }

    public ActivationResult Deactivate(IReadOnlyCollection<long> faceIds)
    {
        var issues = new List<ActivationIssue>();
        var off = new List<FaceRow>();
        int changed = 0;
        foreach (var group in db.GetFacesByIds(faceIds).GroupBy(f => f.FileId))
        {
            var first = group.First();
            if (first.IsReadOnly) { issues.Add(new(first, ActivationProblem.ReadOnly)); continue; }
            if (first.Activation is not (ActivationMode.Temporary or ActivationMode.Permanent)) continue;
            Unload(first);
            off.Add(first);
            changed++;
        }
        Finish(changed);
        RaiseSwitched(new List<FaceRow>(), off);
        return new ActivationResult(changed, issues);
    }

    public ActivationResult DeactivateAll() =>
        Deactivate(db.GetFaces(new FaceQuery { Active = true, ManagedOnly = true }).Select(f => f.Id).ToList());

    private void Unload(FaceRow face)
    {
        string? loaded = db.GetFile(face.FileId)?.LoadedPath;
        string name = LoadedString(face.FilePath, face.CompanionPath, loaded);
        // A file can have been loaded more than once (for example by an earlier run); drop every reference.
        for (int i = 0; i < MaxRemovePasses && loader.Remove(name); i++) { }
        db.SetFileActivation(face.FileId, ActivationMode.Inactive);
        DeleteCopy(loaded);
    }

    /// <summary>Set in a catalogue when it is closed or swapped out: the session its fonts were unloaded in.</summary>
    public const string UnloadedSetting = "activation.unloadedIn";

    /// <summary>The current sign-in session's token, or "" when it is not known.</summary>
    public string SessionToken => session.Token ?? "";

    /// <summary>
    /// Takes every font this catalogue has active out of Windows, for closing the catalogue or switching
    /// to another. What was active stays recorded, so <see cref="RestoreSession"/> puts it back when the
    /// catalogue is opened again: everything, if that is in the same sign-in session; otherwise the fonts
    /// kept active after restart.
    /// </summary>
    public int UnloadAll()
    {
        int unloaded = 0;
        foreach (var file in db.GetManagedActiveFiles())
        {
            string name = LoadedString(file.Path, file.Companion, file.Loaded);
            bool any = false;
            for (int i = 0; i < MaxRemovePasses && loader.Remove(name); i++) any = true;
            if (any) unloaded++;
        }
        db.SetSetting(UnloadedSetting, SessionToken);
        if (unloaded > 0) loader.BroadcastChange();
        Changed?.Invoke();
        return unloaded;
    }

    /// <summary>
    /// Call once when a catalogue is opened. In a new sign-in session nothing loaded earlier survives, so
    /// temporary activations are cleared and permanent ones are loaded again. Later starts in the same
    /// session change nothing, except for a catalogue that was closed earlier in this session, whose fonts
    /// are all loaded again.
    /// </summary>
    public ActivationResult RestoreSession()
    {
        // A catalogue restored from an archive asks for one reload even though the session is already marked.
        bool reapply = db.GetSetting(ReapplySetting) == "true";
        if (reapply) db.SetSetting(ReapplySetting, "false");
        bool keepTemporary = false;
        if (db.GetSetting(UnloadedSetting) is { } unloadedIn)
        {
            db.RemoveSetting(UnloadedSetting);
            // Closed earlier in this same session: everything it had active comes back. From an earlier session: as after a restart.
            keepTemporary = session.IsMarked && unloadedIn.Length > 0 && unloadedIn == SessionToken;
            reapply = true;
        }
        if (session.IsMarked && !reapply) return new ActivationResult(0, Array.Empty<ActivationIssue>());
        var issues = new List<ActivationIssue>();
        int changed = 0;
        foreach (var file in db.GetManagedActiveFiles(restoring: true, keepTemporary))
        {
            if (file.Activation == ActivationMode.Temporary && !keepTemporary)
            {
                db.SetFileActivation(file.Id, ActivationMode.Inactive);
                DeleteCopy(file.Loaded);
                changed++;
                continue;
            }
            // Only failures need a face for the issue report.
            void Report(ActivationProblem problem)
            {
                if (db.GetFacesByFile(file.Id).FirstOrDefault() is { } face) issues.Add(new(face, problem));
            }
            string? loaded = file.Loaded;
            if (File.Exists(file.Path))
            {
                // Nothing is loaded now, so the private copy can be brought up to date with the file.
                string? copy = MakeCopy(file.Id, file.Path, file.Companion);
                if (!string.Equals(copy, loaded, StringComparison.OrdinalIgnoreCase)) DeleteCopy(loaded);
                loaded = copy;
            }
            else if (loaded is null || !File.Exists(loaded))
            {
                Report(ActivationProblem.FileMissing);
                db.SetFileMissing(file.Id, true);
                db.SetFileActivation(file.Id, ActivationMode.Inactive);
                continue;
            }
            // else: the font folder isn't there just now (a drive not connected), but the font's own copy is: it stays active.
            if (loader.Add(LoadedString(file.Path, file.Companion, loaded)) > 0)
            {
                if (!string.Equals(file.Loaded, loaded, StringComparison.Ordinal))
                    db.SetFileLoaded(file.Id, file.Activation, loaded);
                changed++;
            }
            else
            {
                Report(ActivationProblem.LoadFailed);
                db.SetFileActivation(file.Id, ActivationMode.Inactive);
                DeleteCopy(loaded);
            }
        }
        SweepCopies();
        session.Mark();
        Finish(changed);
        return new ActivationResult(changed, issues);
    }

    private void Finish(int changed)
    {
        if (changed == 0) return;
        loader.BroadcastChange();
        Changed?.Invoke();
    }
}

/// <summary>Font files just loaded into (<see cref="On"/>) or taken out of (<see cref="Off"/>) Windows, one face each.</summary>
public sealed record FilesSwitched(IReadOnlyList<FaceRow> On, IReadOnlyList<FaceRow> Off, bool ForPlugin);
