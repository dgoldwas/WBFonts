using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;

namespace WBFonts.Core.Import;

public sealed record MonotypeImportResult(int Libraries, int Sets, int Files, int Faces, int Favorites, int MissingFiles, int Unreadable);

/// <summary>
/// Brings an existing Monotype Connect / Extensis Connect Fonts / Suitcase Fusion vault into WBFonts:
/// its personal libraries, their sets, the fonts in them and the favourites. The Monotype vault is
/// only read. Its catalogue is opened from a temporary copy so a running Monotype engine is not disturbed.
/// </summary>
public sealed class MonotypeVaultImporter(Database db, LibraryService library)
{
    public const string SourceTag = "monotype";

    /// <summary>Finds the vault folder Monotype Connect is configured to use, if there is one.</summary>
    public static string? FindVault()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Extensis\com.extensis.SuitcaseFusion\Prefs"))
            if (key?.GetValue("vault.path") is string configured && File.Exists(Path.Combine(configured, "SuitcaseFusion.db")))
                return configured;
        string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Extensis", "Suitcase Fusion", "Suitcase Fusion.fontvault");
        return File.Exists(Path.Combine(fallback, "SuitcaseFusion.db")) ? fallback : null;
    }

    private sealed record SourceFace(long FaceId, string PostScriptName, string LocalPath, long WorkgroupId);

    /// <param name="copyToVault">Copy each font into the WBFonts vault (independent of Monotype) or reference it where it is.</param>
    public MonotypeImportResult Import(string vaultFolder, bool copyToVault, IProgress<ImportProgress>? progress = null, CancellationToken cancel = default)
    {
        string source = Path.Combine(vaultFolder, "SuitcaseFusion.db");
        if (!File.Exists(source)) throw new FileNotFoundException("No Monotype catalogue was found in that folder.", source);

        string tempDir = Path.Combine(Path.GetTempPath(), "wbfonts-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string copy = Path.Combine(tempDir, "SuitcaseFusion.db");
            CopyShared(source, copy);
            foreach (string suffix in new[] { "-wal", "-shm" })
                if (File.Exists(source + suffix)) CopyShared(source + suffix, copy + suffix);
            using var src = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString());
            src.Open();
            return ImportFrom(src, vaultFolder, copyToVault, progress, cancel);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static void CopyShared(string from, string to)
    {
        using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = File.Create(to);
        input.CopyTo(output);
    }

    private static List<T> Read<T>(SqliteConnection c, string sql, Func<SqliteDataReader, T> map)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    private MonotypeImportResult ImportFrom(SqliteConnection src, string vaultFolder, bool copyToVault,
        IProgress<ImportProgress>? progress, CancellationToken cancel)
    {
        // Workgroup type 10 is a personal library; the others are Windows, Adobe, temporary and team libraries.
        var workgroups = Read(src, "SELECT id, name, IFNULL(serverType,'') FROM FontWorkgroup WHERE type='10' AND deleted_at IS NULL",
            r => (Id: r.GetInt64(0), Name: CleanName(r.GetString(1)), ServerType: r.GetString(2)));
        // fontLocation 1 is the vault, 2 and 3 are fonts left in place; system and Adobe fonts are not imported.
        var faces = Read(src, """
            SELECT f.id, f.postscript_name, a.local_path, w.FontWorkgroup_id
            FROM FontFace f
            JOIN FontFaceFile ff ON ff.FontFace_id = f.id
            JOIN AssetFile a ON a.id = ff.AssetFile_id
            JOIN FontFaceWorkgroup w ON w.FontFace_id = f.id
            WHERE f.fontLocation IN ('1','2','3') AND a.deleted = 0 AND lower(a.local_path) NOT LIKE '%.pfm'
            """, r => new SourceFace(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3)));

        var libraryIds = new Dictionary<long, long>();
        var existing = db.GetLibraries();
        foreach (var w in workgroups)
        {
            if (!faces.Any(f => f.WorkgroupId == w.Id)) continue;
            if (w.ServerType.Equals("google", StringComparison.OrdinalIgnoreCase))
            {
                libraryIds[w.Id] = db.GetOrCreateServiceLibrary(LibraryKind.Google, Sources.GoogleFontsSource.LibraryName).Id;
                continue;
            }
            var match = existing.FirstOrDefault(l => l.Kind == LibraryKind.Local && l.Name.Equals(w.Name, StringComparison.OrdinalIgnoreCase));
            libraryIds[w.Id] = (match ?? db.CreateLibrary(w.Name)).Id;
        }

        // Each file is catalogued once, in the first library that lists it.
        var byPath = faces.Where(f => libraryIds.ContainsKey(f.WorkgroupId))
            .GroupBy(f => f.LocalPath, StringComparer.OrdinalIgnoreCase).ToList();
        var faceMap = new Dictionary<long, long>(); // Monotype face id -> WBFonts face id
        int files = 0, faceCount = 0, missing = 0, unreadable = 0, done = 0;

        foreach (var batch in byPath.Chunk(200))
        {
            cancel.ThrowIfCancellationRequested();
            db.InTransaction(() =>
            {
                foreach (var group in batch)
                {
                    string path = Path.IsPathRooted(group.Key) ? group.Key : Path.Combine(vaultFolder, group.Key);
                    progress?.Report(new ImportProgress(done++, byPath.Count, path));
                    if (!File.Exists(path)) { missing++; continue; }
                    try
                    {
                        var parsed = FontReader.ReadFile(path);
                        long libraryId = libraryIds[group.First().WorkgroupId];
                        bool google = db.GetLibraries().First(l => l.Id == libraryId).Kind == LibraryKind.Google;
                        var (stored, ids, isNew) = library.AddParsedFile(libraryId, path, parsed, copyToVault,
                            sourceId: google ? parsed[0].Family : SourceTag);
                        if (isNew) { files++; faceCount += stored.Count; }
                        foreach (var sf in group)
                        {
                            int index = stored.ToList().FindIndex(p => p.PostScriptName.Equals(sf.PostScriptName, StringComparison.OrdinalIgnoreCase));
                            faceMap[sf.FaceId] = ids[index >= 0 ? index : 0];
                        }
                    }
                    catch (FontParseException) { unreadable++; }
                    catch (IOException) { unreadable++; }
                    catch (UnauthorizedAccessException) { unreadable++; }
                }
            });
        }
        progress?.Report(new ImportProgress(byPath.Count, byPath.Count, ""));

        int setCount = ImportSets(src, libraryIds, faceMap);
        var favorites = Read(src, "SELECT FontFace_id FROM Favorite WHERE is_favorite=1", r => r.GetInt64(0))
            .Where(faceMap.ContainsKey).Select(id => faceMap[id]).Distinct().ToList();
        db.SetFavorite(favorites, true);
        ImportClassifications(src, faceMap);
        return new MonotypeImportResult(libraryIds.Values.Distinct().Count(), setCount, files, faceCount, favorites.Count, missing, unreadable);
    }

    private int ImportSets(SqliteConnection src, Dictionary<long, long> libraryIds, Dictionary<long, long> faceMap)
    {
        // Set type 0 is an ordinary user set; type 6 groups Windows fonts.
        var sets = Read(src, "SELECT id, parentSet_id, workgroup_id, name, appIdentifier FROM FontSet WHERE type=0",
            r => (Id: r.GetInt64(0), Parent: r.IsDBNull(1) ? (long?)null : r.GetInt64(1), Workgroup: r.GetInt64(2),
                  Name: CleanName(r.GetString(3)), App: r.GetString(4)))
            .Where(s => libraryIds.ContainsKey(s.Workgroup)).ToList();
        var members = Read(src, "SELECT FontSet_id, FontFace_id FROM FontFaceSet", r => (Set: r.GetInt64(0), Face: r.GetInt64(1)))
            .ToLookup(m => m.Set, m => m.Face);
        var setMap = new Dictionary<long, long>();
        int created = 0;
        db.InTransaction(() =>
        {
            // Parents before children; anything whose parent was not imported becomes a top-level set.
            var pending = new Queue<(long Id, long? Parent, long Workgroup, string Name, string App)>(sets.Where(s => s.Parent is null));
            foreach (var orphan in sets.Where(s => s.Parent is not null && sets.All(p => p.Id != s.Parent))) pending.Enqueue(orphan with { Parent = null });
            while (pending.Count > 0)
            {
                var s = pending.Dequeue();
                long libraryId = libraryIds[s.Workgroup];
                long? parent = s.Parent is long p && setMap.TryGetValue(p, out long mapped) ? mapped : null;
                var existingSet = db.GetSets(libraryId).FirstOrDefault(e => e.ParentId == parent && e.Name.Equals(s.Name, StringComparison.OrdinalIgnoreCase));
                var set = existingSet ?? db.CreateSet(libraryId, s.Name, parent, s.App.Length > 0 ? s.App : null);
                if (existingSet is null) created++;
                setMap[s.Id] = set.Id;
                db.AddFacesToSet(set.Id, members[s.Id].Where(faceMap.ContainsKey).Select(f => faceMap[f]).Distinct().ToList());
                foreach (var child in sets.Where(c => c.Parent == s.Id)) pending.Enqueue(child);
            }
        });
        return created;
    }

    private void ImportClassifications(SqliteConnection src, Dictionary<long, long> faceMap)
    {
        var rows = Read(src, """
            SELECT fc.FontFace_id, c.value FROM FontFaceClassification fc
            JOIN FontClassification c ON c.id = fc.FontClassification_id
            WHERE c.value NOT IN ('None','--','')
            """, r => (Face: r.GetInt64(0), Value: r.GetString(1)));
        db.InTransaction(() =>
        {
            foreach (var group in rows.Where(r => faceMap.ContainsKey(r.Face)).GroupBy(r => r.Value))
                db.SetClassification(group.Select(r => faceMap[r.Face]).Distinct().ToList(), group.Key);
        });
    }

    private static string CleanName(string name) => name.Replace(" (LOCALIZE ME)", "").Trim();
}
