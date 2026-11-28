using System.Text.Json;
using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Library;

/// <summary>A PostScript Type 1 font and the OpenType or TrueType font that duplicates it.</summary>
public sealed record PostScriptTwin(FaceRow PostScript, FaceRow Twin);

/// <summary>What a PostScript clean-up would do: retire fonts that have a modern twin, convert the rest.</summary>
public sealed record PostScriptPlan(IReadOnlyList<PostScriptTwin> Twins, IReadOnlyList<FaceRow> ToConvert, int InstalledInWindows);

public sealed record PostScriptResult(int Retired, int Converted, IReadOnlyList<(string Font, string Reason)> Failed, string? BackupFolder);

/// <summary>
/// Retires PostScript Type 1 fonts that have an OpenType or TrueType twin, and converts the others to OpenType, writing
/// the .otf where the .pfb was. Nothing is deleted: the Type 1 files (.pfb, .pfm, .afm, .inf) move to a dated folder
/// under "Retired PostScript fonts" in the data folder, with a manifest of where each came from. Sets, tags, favourites,
/// notes, library links and activation pass to the font that takes each one's place.
/// </summary>
public sealed class PostScriptService(Database db, ActivationService activation, string dataFolder)
{
    public string RetiredRoot => Path.Combine(dataFolder, "Retired PostScript fonts");

    /// <summary>Works out what to do with the PostScript fonts in the user's libraries (or just <paramref name="among"/>).</summary>
    public PostScriptPlan Plan(IReadOnlyCollection<long>? among = null)
    {
        var all = db.GetFaces(new FaceQuery());
        var type1 = all.Where(f => f.Format == FontFormat.PostScriptType1 && (among is null || among.Contains(f.Id))).ToList();
        var managed = type1.Where(f => f.Storage is StorageKind.Vault or StorageKind.InPlace && !f.Missing).ToList();
        var modern = all.Where(f => f.Format != FontFormat.PostScriptType1 && !f.Missing).ToList();
        var byPs = modern.Where(f => f.PostScriptName.Length > 0).GroupBy(f => Key(f.PostScriptName)).ToDictionary(g => g.Key, g => g.ToList());
        var byName = modern.GroupBy(f => Key(f.Family) + "|" + Key(f.Style)).ToDictionary(g => g.Key, g => g.ToList());
        var byFull = modern.GroupBy(f => Key(f.FullName)).ToDictionary(g => g.Key, g => g.ToList());

        var twins = new List<PostScriptTwin>();
        var convert = new List<FaceRow>();
        foreach (var ps in managed)
        {
            var candidates = (byPs.GetValueOrDefault(Key(ps.PostScriptName))
                              ?? byName.GetValueOrDefault(Key(ps.Family) + "|" + Key(ps.Style))
                              ?? byFull.GetValueOrDefault(Key(ps.FullName)))?
                .Where(f => f.IsItalic == ps.IsItalic).ToList();
            // Prefer a twin in the same library, then one of the user's own, then Windows or Adobe.
            var twin = candidates?.OrderBy(f => f.LibraryId == ps.LibraryId ? 0 : f.IsReadOnly ? 2 : 1).FirstOrDefault();
            if (twin is not null) twins.Add(new PostScriptTwin(ps, twin));
            else convert.Add(ps);
        }
        return new PostScriptPlan(twins, convert, type1.Count(f => f.Storage == StorageKind.System));
    }

    private static string Key(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Retires the twins and (when <paramref name="convert"/> is true) converts the rest.</summary>
    public PostScriptResult Run(PostScriptPlan plan, bool convert, IProgress<ImportProgress>? progress = null)
    {
        string stamp = DateTime.Now.ToString("yyyy-MM-dd HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string backup = Path.Combine(RetiredRoot, stamp);
        var manifest = new List<ManifestEntry>();
        var failed = new List<(string, string)>();
        int retired = 0, converted = 0, done = 0, total = plan.Twins.Count + (convert ? plan.ToConvert.Count : 0);
        // One file can hold one Type 1 face; retire each file once.
        foreach (var twin in plan.Twins.GroupBy(t => t.PostScript.FileId).Select(g => g.First()))
        {
            progress?.Report(new ImportProgress(done++, total, twin.PostScript.FilePath));
            try
            {
                var ps = twin.PostScript;
                var mode = ps.Activation;
                if (ps.IsActive) activation.Deactivate(new[] { ps.Id });
                db.TransferUsage(ps.Id, twin.Twin.Id);
                if (mode is ActivationMode.Temporary or ActivationMode.Permanent && !twin.Twin.IsActive && !twin.Twin.IsReadOnly)
                    activation.Activate(new[] { twin.Twin.Id }, mode);
                var moved = MoveToBackup(ps, backup);
                db.RemoveFile(ps.FileId);
                manifest.Add(new ManifestEntry("retired", ps.PostScriptName, ps.FullName, moved, twin.Twin.FilePath));
                retired++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                failed.Add((twin.PostScript.FullName, ex.Message));
            }
        }
        if (convert)
        {
            foreach (var ps in plan.ToConvert.GroupBy(f => f.FileId).Select(g => g.First()))
            {
                progress?.Report(new ImportProgress(done++, total, ps.FilePath));
                string? written = null;
                try
                {
                    var result = Type1Converter.Convert(ps.FilePath);
                    written = FreePath(Path.Combine(Path.GetDirectoryName(ps.FilePath)!, SafeFileName(result.PostScriptName) + ".otf"));
                    File.WriteAllBytes(written, result.Data);
                    var faces = FontReader.ReadFile(written);
                    var mode = ps.Activation;
                    if (ps.IsActive) activation.Deactivate(new[] { ps.Id });
                    var ids = db.AddFile(ps.LibraryId, faces, ps.Storage);
                    db.TransferUsage(ps.Id, ids[0]);
                    var moved = MoveToBackup(ps, backup);
                    db.RemoveFile(ps.FileId);
                    if (mode is ActivationMode.Temporary or ActivationMode.Permanent) activation.Activate(ids, mode);
                    manifest.Add(new ManifestEntry("converted", ps.PostScriptName, ps.FullName, moved, written));
                    written = null; // kept
                    converted++;
                }
                catch (Exception ex) when (ex is FontParseException or IOException or UnauthorizedAccessException or InvalidOperationException
                                               or ArgumentException or IndexOutOfRangeException)
                {
                    failed.Add((ps.FullName, ex.Message));
                    if (written is not null) try { File.Delete(written); } catch (IOException) { }
                }
            }
        }
        if (manifest.Count > 0)
        {
            Directory.CreateDirectory(backup);
            File.WriteAllText(Path.Combine(backup, "manifest.json"), JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(backup, "READ ME.txt"),
                "WBFonts moved these PostScript Type 1 font files here instead of deleting them.\r\n" +
                "manifest.json lists where each file came from, and the font that took its place.\r\n" +
                "To bring one back, move its files back to their original folder and add them to WBFonts again.\r\n");
        }
        progress?.Report(new ImportProgress(total, total, ""));
        return new PostScriptResult(retired, converted, failed, manifest.Count > 0 ? backup : null);
    }

    private sealed record ManifestEntry(string Action, string PostScriptName, string FullName, IReadOnlyList<MovedFile> Files, string Replacement);
    private sealed record MovedFile(string Original, string Backup);

    /// <summary>Moves a Type 1 font's files (.pfb with its .pfm, .afm and .inf) into the backup folder, mirroring where they were.</summary>
    private static List<MovedFile> MoveToBackup(FaceRow ps, string backup)
    {
        var files = new List<string> { ps.FilePath };
        if (ps.CompanionPath is { } companion && File.Exists(companion)) files.Add(companion);
        foreach (string ext in new[] { ".pfm", ".afm", ".inf" })
            if (Type1Converter.Companion(ps.FilePath, ext) is { } f && !files.Contains(f, StringComparer.OrdinalIgnoreCase)) files.Add(f);
        var moved = new List<MovedFile>();
        foreach (string file in files)
        {
            string full = Path.GetFullPath(file);
            string relative = full.Replace(":", "").TrimStart('\\', '/');
            string target = FreePath(Path.Combine(backup, relative));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(full, target);
            moved.Add(new MovedFile(full, target));
        }
        return moved;
    }

    private static string FreePath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int i = 2; ; i++) { string p = Path.Combine(dir, $"{stem} ({i}){ext}"); if (!File.Exists(p)) return p; }
    }

    private static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        string s = new(name.Select(c => bad.Contains(c) ? '-' : c).ToArray());
        return s.Length > 0 ? s : "Converted";
    }
}
