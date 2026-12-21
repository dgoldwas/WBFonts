using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Data;

/// <summary>
/// The WBFonts catalogue: one SQLite file holding libraries, font files, faces, sets, tags and settings.
/// All access goes through one connection guarded by a lock, so it is safe to call from any thread.
/// </summary>
public sealed partial class Database : IDisposable
{
    public const int SchemaVersion = 7;
    private readonly SqliteConnection _db;
    private readonly object _gate = new();

    public string Path { get; }

    public Database(string path)
    {
        Path = path;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = false }.ToString());
        _db.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
        Migrate();
    }

    public void Dispose() { lock (_gate) _db.Dispose(); }

    /// <summary>
    /// True when the file is a WBFonts catalogue. Checked without writing to it, so opening some other
    /// SQLite file by mistake never adds WBFonts tables to it.
    /// </summary>
    public static bool IsCatalogue(string path)
    {
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('library','font_file','face','font_set')";
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 4;
        }
        catch (SqliteException) { return false; }
    }

    private void Migrate()
    {
        long version = Scalar<long>("PRAGMA user_version");
        if (version > SchemaVersion)
            throw new InvalidOperationException($"This catalog was written by a newer WBFonts (schema {version}).");
        if (version == SchemaVersion) return;
        Exec("""
            CREATE TABLE IF NOT EXISTS library(
                id INTEGER PRIMARY KEY, name TEXT NOT NULL, kind TEXT NOT NULL, created TEXT NOT NULL, uid TEXT NOT NULL DEFAULT '');
            CREATE TABLE IF NOT EXISTS font_file(
                id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE COLLATE NOCASE, companion_path TEXT,
                size INTEGER NOT NULL DEFAULT 0, modified TEXT NOT NULL DEFAULT '', storage TEXT NOT NULL,
                activation INTEGER NOT NULL DEFAULT 0, missing INTEGER NOT NULL DEFAULT 0, loaded_path TEXT);
            CREATE TABLE IF NOT EXISTS face(
                id INTEGER PRIMARY KEY,
                file_id INTEGER NOT NULL REFERENCES font_file(id) ON DELETE CASCADE,
                face_index INTEGER NOT NULL DEFAULT 0, face_count INTEGER NOT NULL DEFAULT 1,
                library_id INTEGER NOT NULL REFERENCES library(id) ON DELETE CASCADE,
                ps_name TEXT NOT NULL, family TEXT NOT NULL, style TEXT NOT NULL, full_name TEXT NOT NULL,
                gdi_family TEXT NOT NULL DEFAULT '', version TEXT NOT NULL DEFAULT '', foundry TEXT NOT NULL DEFAULT '',
                designer TEXT NOT NULL DEFAULT '', copyright TEXT NOT NULL DEFAULT '', format INTEGER NOT NULL DEFAULT 0,
                is_variable INTEGER NOT NULL DEFAULT 0, is_italic INTEGER NOT NULL DEFAULT 0,
                is_monospace INTEGER NOT NULL DEFAULT 0, is_symbol INTEGER NOT NULL DEFAULT 0,
                weight INTEGER NOT NULL DEFAULT 400, width INTEGER NOT NULL DEFAULT 5,
                glyph_count INTEGER NOT NULL DEFAULT 0, fingerprint TEXT NOT NULL DEFAULT '',
                classification TEXT NOT NULL DEFAULT '', favorite INTEGER NOT NULL DEFAULT 0,
                comment TEXT NOT NULL DEFAULT '', date_added TEXT NOT NULL,
                source_id TEXT NOT NULL DEFAULT '', external_state TEXT NOT NULL DEFAULT '',
                UNIQUE(file_id, face_index));
            CREATE INDEX IF NOT EXISTS face_library_idx ON face(library_id);
            CREATE INDEX IF NOT EXISTS face_ps_idx ON face(ps_name COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS face_fingerprint_idx ON face(fingerprint);
            CREATE TABLE IF NOT EXISTS font_set(
                id INTEGER PRIMARY KEY, library_id INTEGER NOT NULL REFERENCES library(id) ON DELETE CASCADE,
                parent_id INTEGER REFERENCES font_set(id) ON DELETE CASCADE, name TEXT NOT NULL,
                app_path TEXT, created TEXT NOT NULL, uid TEXT NOT NULL DEFAULT '');
            CREATE TABLE IF NOT EXISTS set_face(
                set_id INTEGER NOT NULL REFERENCES font_set(id) ON DELETE CASCADE,
                face_id INTEGER NOT NULL REFERENCES face(id) ON DELETE CASCADE,
                PRIMARY KEY(set_id, face_id)) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS set_face_face_idx ON set_face(face_id);
            CREATE TABLE IF NOT EXISTS tag(id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS face_tag(
                face_id INTEGER NOT NULL REFERENCES face(id) ON DELETE CASCADE,
                tag_id INTEGER NOT NULL REFERENCES tag(id) ON DELETE CASCADE,
                PRIMARY KEY(face_id, tag_id)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS smart_set(
                id INTEGER PRIMARY KEY, name TEXT NOT NULL, query TEXT NOT NULL, builtin INTEGER NOT NULL DEFAULT 0, uid TEXT NOT NULL DEFAULT '');
            CREATE TABLE IF NOT EXISTS setting(key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS library_link(
                library_id INTEGER NOT NULL REFERENCES library(id) ON DELETE CASCADE,
                face_id INTEGER NOT NULL REFERENCES face(id) ON DELETE CASCADE,
                PRIMARY KEY(library_id, face_id)) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS library_link_face_idx ON library_link(face_id);
            CREATE TABLE IF NOT EXISTS face_shape(
                face_id INTEGER PRIMARY KEY REFERENCES face(id) ON DELETE CASCADE, features BLOB NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS google_family(
                family TEXT PRIMARY KEY COLLATE NOCASE, category TEXT NOT NULL, style_count INTEGER NOT NULL,
                subsets TEXT NOT NULL, popularity INTEGER NOT NULL, last_modified TEXT NOT NULL,
                is_variable INTEGER NOT NULL DEFAULT 0, styles TEXT NOT NULL DEFAULT '', designers TEXT NOT NULL DEFAULT '',
                axes TEXT NOT NULL DEFAULT '', date_added TEXT NOT NULL DEFAULT '') WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS file_original(
                file_id INTEGER PRIMARY KEY REFERENCES font_file(id) ON DELETE CASCADE,
                original_path TEXT NOT NULL, backup_path TEXT NOT NULL, original_fingerprints TEXT NOT NULL, made TEXT NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS face_alias(
                id INTEGER PRIMARY KEY, face_id INTEGER NOT NULL REFERENCES face(id) ON DELETE CASCADE,
                ps_name TEXT NOT NULL, family TEXT NOT NULL, gdi_family TEXT NOT NULL, style TEXT NOT NULL, full_name TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS face_alias_face_idx ON face_alias(face_id);
            CREATE TABLE IF NOT EXISTS class_fix(fingerprint TEXT PRIMARY KEY, classification TEXT NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS sync_fact(
                kind TEXT NOT NULL, a TEXT NOT NULL, b TEXT NOT NULL DEFAULT '', value TEXT, stamp TEXT NOT NULL,
                hint TEXT NOT NULL DEFAULT '', applied INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(kind, a, b)) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS sync_fact_a_idx ON sync_fact(a);
            CREATE TABLE IF NOT EXISTS folder_file(
                path TEXT PRIMARY KEY COLLATE NOCASE, size INTEGER NOT NULL, modified TEXT NOT NULL,
                prints TEXT NOT NULL DEFAULT '', names TEXT NOT NULL DEFAULT '') WITHOUT ROWID;
            """);
        if (version < 7) UpgradeToVersion7();
        if (Scalar<long>("SELECT COUNT(*) FROM smart_set") == 0)
        {
            // Built-in smart sets span the libraries and the font services (Windows, Adobe, Google).
            AddSmartSet("Active fonts", new FaceQuery { Active = true }, true);
            AddSmartSet("Favorites", new FaceQuery { Favorite = true }, true);
            AddSmartSet("Recently added", new FaceQuery { AddedWithinDays = 30 }, true);
            AddSmartSet("Duplicates", new FaceQuery { DuplicatesOnly = true }, true);
            AddSmartSet("Problem fonts", new FaceQuery { ProblemsOnly = true }, true);
            AddSmartSet("Corrected fonts", new FaceQuery { CorrectedOnly = true }, true);
        }
        else
        {
            if (version < 3) UpgradeToVersion3();
            if (version < 5) AddSmartSet("Corrected fonts", new FaceQuery { CorrectedOnly = true }, true);
            if (version < 6)
            {
                // Each Google family's styles, designers and axes: fetched with the catalogue, so fetch it again.
                var columns = Query("SELECT name FROM pragma_table_info('google_family')", r => r.GetString(0)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (string column in new[] { "styles", "designers", "axes", "date_added" }.Where(c => !columns.Contains(c)))
                    Exec($"ALTER TABLE google_family ADD COLUMN {column} TEXT NOT NULL DEFAULT ''");
                Exec("DELETE FROM setting WHERE key='google.catalogue.refreshed'");
            }
        }
        Exec($"PRAGMA user_version={SchemaVersion}");
    }

    /// <summary>
    /// Version 7 gives libraries, sets and smart sets an id that is the same on every computer sharing the library, and
    /// records where an active font was loaded from when that is a private copy. The first library a catalogue made is
    /// "main" everywhere, so two computers that each started with "My Fonts" end up with one library, not two.
    /// </summary>
    private void UpgradeToVersion7()
    {
        void AddColumn(string table, string column, string type)
        {
            bool has = Query($"SELECT name FROM pragma_table_info('{table}')", r => r.GetString(0)).Contains(column, StringComparer.OrdinalIgnoreCase);
            if (!has) Exec($"ALTER TABLE {table} ADD COLUMN {column} {type}");
        }
        AddColumn("library", "uid", "TEXT NOT NULL DEFAULT ''");
        AddColumn("font_set", "uid", "TEXT NOT NULL DEFAULT ''");
        AddColumn("smart_set", "uid", "TEXT NOT NULL DEFAULT ''");
        AddColumn("font_file", "loaded_path", "TEXT");
        // Windows, Adobe and Google each have one library, known by its kind on every computer.
        Exec("UPDATE library SET uid=lower(kind) WHERE uid='' AND kind<>'Local'");
        Exec($"UPDATE library SET uid='{MainLibraryUid}' WHERE uid='' AND id=(SELECT MIN(id) FROM library WHERE kind='Local')");
        Exec("UPDATE library SET uid=lower(hex(randomblob(16))) WHERE uid=''");
        Exec("UPDATE font_set SET uid=lower(hex(randomblob(16))) WHERE uid=''");
        Exec("UPDATE smart_set SET uid='builtin:' || name WHERE uid='' AND builtin=1");
        Exec("UPDATE smart_set SET uid=lower(hex(randomblob(16))) WHERE uid=''");
        Exec("CREATE UNIQUE INDEX IF NOT EXISTS library_uid_idx ON library(uid)");
        Exec("CREATE UNIQUE INDEX IF NOT EXISTS font_set_uid_idx ON font_set(uid)");
    }

    /// <summary>The id of the first library a catalogue makes, the same on every computer.</summary>
    public const string MainLibraryUid = "main";

    private static string NewUid() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// Version 3 widens the built-in smart sets from the libraries to the font services too, and dates
    /// Windows and Adobe fonts by when their files arrived on this PC rather than when WBFonts first read them.
    /// </summary>
    private void UpgradeToVersion3()
    {
        foreach (var s in GetSmartSets().Where(s => s.BuiltIn && s.Query.ManagedOnly))
            Exec("UPDATE smart_set SET query=@p1 WHERE id=@p0", s.Id, JsonSerializer.Serialize(s.Query with { ManagedOnly = false }, Json));
        var files = Query("SELECT id, path FROM font_file WHERE storage IN ('System','Adobe')", r => (r.GetInt64(0), r.GetString(1)));
        InTransaction(() =>
        {
            foreach (var (id, path) in files)
                if (ServiceDateAdded(path) is string added) Exec("UPDATE face SET date_added=@p1 WHERE file_id=@p0", id, added);
        });
    }

    /// <summary>When a Windows or Adobe font file arrived on this PC, or null when the file cannot be read.</summary>
    private static string? ServiceDateAdded(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            // Copying a font keeps its modified time but gets a new creation time; the earlier of the two is the safer "added".
            var created = info.CreationTimeUtc < info.LastWriteTimeUtc ? info.CreationTimeUtc : info.LastWriteTimeUtc;
            return created.ToString("o", CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- plumbing -----------------------------------------------------------

    private long _writes;

    /// <summary>Goes up with every statement that may have changed the catalogue; sharing watches it to know when to look again.</summary>
    public long WriteVersion => Interlocked.Read(ref _writes);

    private SqliteCommand Command(string sql, params object?[] args)
    {
        var head = sql.AsSpan().TrimStart();
        if (!head.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) && !head.StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase)
            && !head.StartsWith("WITH", StringComparison.OrdinalIgnoreCase)) Interlocked.Increment(ref _writes);
        var cmd = _db.CreateCommand();
        cmd.Transaction = _tx;
        cmd.CommandText = sql;
        for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("@p" + i, args[i] ?? DBNull.Value);
        return cmd;
    }

    private int Exec(string sql, params object?[] args)
    {
        lock (_gate) { using var cmd = Command(sql, args); return cmd.ExecuteNonQuery(); }
    }

    private T Scalar<T>(string sql, params object?[] args)
    {
        lock (_gate)
        {
            using var cmd = Command(sql, args);
            var value = cmd.ExecuteScalar();
            if (value is null or DBNull) return default!;
            return (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), CultureInfo.InvariantCulture);
        }
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params object?[] args)
    {
        lock (_gate)
        {
            using var cmd = Command(sql, args);
            using var reader = cmd.ExecuteReader();
            var list = new List<T>();
            while (reader.Read()) list.Add(map(reader));
            return list;
        }
    }

    private SqliteTransaction? _tx;

    /// <summary>Runs several writes as one transaction. Nested calls join the outer transaction.</summary>
    public void InTransaction(Action action)
    {
        lock (_gate)
        {
            if (_tx is not null) { action(); return; }
            _tx = _db.BeginTransaction();
            try { action(); _tx.Commit(); }
            catch { _tx.Rollback(); throw; }
            finally { _tx.Dispose(); _tx = null; }
        }
    }

    private static string Now() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
    private static string In(IEnumerable<long> ids) => string.Join(",", ids.Select(i => i.ToString(CultureInfo.InvariantCulture)));

    // ---- settings -----------------------------------------------------------

    public string? GetSetting(string key) => Scalar<string?>("SELECT value FROM setting WHERE key=@p0", key);

    public void SetSetting(string key, string value) =>
        Exec("INSERT INTO setting(key,value) VALUES(@p0,@p1) ON CONFLICT(key) DO UPDATE SET value=excluded.value", key, value);

    public void RemoveSetting(string key) => Exec("DELETE FROM setting WHERE key=@p0", key);

    public IReadOnlyDictionary<string, string> GetSettings() =>
        Query("SELECT key, value FROM setting", r => (r.GetString(0), r.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>
    /// Writes everything waiting in the write-ahead log into the database file itself. Every change is
    /// already saved as it is made; this only leaves the file complete on its own, ready to copy.
    /// </summary>
    public void Checkpoint() => Exec("PRAGMA wal_checkpoint(TRUNCATE)");

    // ---- libraries ----------------------------------------------------------

    public IReadOnlyList<Library> GetLibraries() => Query("""
        SELECT l.id, l.name, l.kind,
               (SELECT COUNT(*) FROM face f WHERE f.library_id = l.id) + (SELECT COUNT(*) FROM library_link k WHERE k.library_id = l.id), l.uid
        FROM library l ORDER BY CASE l.kind WHEN 'Local' THEN 0 WHEN 'Google' THEN 1 WHEN 'Adobe' THEN 2 ELSE 3 END, l.name COLLATE NOCASE
        """, r => new Library(r.GetInt64(0), r.GetString(1), Enum.Parse<LibraryKind>(r.GetString(2)), r.GetInt32(3)) { Uid = r.GetString(4) });

    /// <param name="uid">The library's id on every computer sharing it; a new one is made when none is given.</param>
    public Library CreateLibrary(string name, LibraryKind kind = LibraryKind.Local, string? uid = null)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("A library needs a name.");
        uid ??= kind == LibraryKind.Local ? NewUid() : kind.ToString().ToLowerInvariant();
        long id = Scalar<long>("INSERT INTO library(name,kind,created,uid) VALUES(@p0,@p1,@p2,@p3) RETURNING id", name, kind.ToString(), Now(), uid);
        return new Library(id, name, kind) { Uid = uid };
    }

    /// <summary>Returns the single library of a service kind (System, Adobe, Google), creating it on first use.</summary>
    public Library GetOrCreateServiceLibrary(LibraryKind kind, string name)
    {
        var existing = GetLibraries().FirstOrDefault(l => l.Kind == kind);
        return existing ?? CreateLibrary(name, kind);
    }

    public void RenameLibrary(long id, string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("A library needs a name.");
        Exec("UPDATE library SET name=@p1 WHERE id=@p0", id, name);
    }

    /// <summary>Deletes a library and its catalogue entries. Returns the vault files that are no longer referenced.</summary>
    public IReadOnlyList<string> DeleteLibrary(long id)
    {
        var orphans = new List<string>();
        InTransaction(() =>
        {
            var fileIds = Query("SELECT DISTINCT file_id FROM face WHERE library_id=@p0", r => r.GetInt64(0), id);
            Exec("DELETE FROM library WHERE id=@p0", id);
            orphans.AddRange(RemoveOrphanFiles(fileIds));
        });
        return orphans;
    }

    // ---- files and faces ----------------------------------------------------

    public long? FindFileId(string path) => Scalar<long?>("SELECT id FROM font_file WHERE path=@p0", path);

    /// <summary>Every catalogued file's path, compared ignoring case.</summary>
    public HashSet<string> GetAllFilePaths() =>
        Query("SELECT path FROM font_file", r => r.GetString(0)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds a font file and its faces, or returns the existing face ids when the path is already catalogued.</summary>
    public IReadOnlyList<long> AddFile(long libraryId, IReadOnlyList<FontFaceInfo> faces, StorageKind storage,
        ActivationMode activation = ActivationMode.Inactive, string sourceId = "", string externalState = "")
    {
        if (faces.Count == 0) return Array.Empty<long>();
        string path = faces[0].FilePath;
        var ids = new List<long>();
        InTransaction(() =>
        {
            long? existing = FindFileId(path);
            if (existing is long fid)
            {
                ids.AddRange(Query("SELECT id FROM face WHERE file_id=@p0 ORDER BY face_index", r => r.GetInt64(0), fid));
                return;
            }
            Exec("DELETE FROM folder_file WHERE path=@p0", path); // no longer a file the catalogue doesn't know
            var info = new FileInfo(path);
            long fileId = Scalar<long>("""
                INSERT INTO font_file(path, companion_path, size, modified, storage, activation)
                VALUES(@p0,@p1,@p2,@p3,@p4,@p5) RETURNING id
                """, path, faces[0].CompanionPath, info.Exists ? info.Length : 0,
                info.Exists ? info.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture) : "", storage.ToString(), (int)activation);
            // Windows and Adobe fonts are dated by when they arrived on this PC, so "Recently added" is not
            // flooded with every installed font the first time WBFonts reads them.
            string now = storage is StorageKind.System or StorageKind.Adobe ? ServiceDateAdded(path) ?? Now() : Now();
            foreach (var f in faces)
            {
                ids.Add(Scalar<long>("""
                    INSERT INTO face(file_id, face_index, face_count, library_id, ps_name, family, style, full_name, gdi_family,
                        version, foundry, designer, copyright, format, is_variable, is_italic, is_monospace, is_symbol, weight, width,
                        glyph_count, fingerprint, classification, date_added, source_id, external_state)
                    VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14,@p15,@p16,@p17,@p18,@p19,@p20,@p21,@p22,@p23,@p24,@p25)
                    RETURNING id
                    """, fileId, f.FaceIndex, f.FaceCount, libraryId, f.PostScriptName, f.Family, f.Style, f.FullName, f.GdiFamily,
                    f.Version, f.Foundry, Truncate(f.Designer, 200), Truncate(f.Copyright, 500), (int)f.Format, f.IsVariable, f.IsItalic,
                    f.IsMonospace, f.IsSymbol, f.Weight, f.Width, f.GlyphCount, f.Fingerprint, ClassificationFor(f), now, sourceId, externalState));
            }
            // What is shared about these fonts (favourite, tags, sets) hasn't been given to the new rows yet.
            ForgetApplied(faces.Select(f => f.Fingerprint));
        });
        return ids;
    }

    /// <summary>A classification the user chose for this font's content, or the first guess from its names.</summary>
    private string ClassificationFor(FontFaceInfo f) =>
        (f.Fingerprint.Length > 0 ? Scalar<string?>("SELECT classification FROM class_fix WHERE fingerprint=@p0", f.Fingerprint) : null)
        ?? Classifier.Classify(f);

    /// <summary>
    /// Re-reads a file's faces after the file was rewritten (and perhaps moved): the path and every value read from the font are
    /// replaced, while each face keeps its id, library, sets, tags, favourite, note, classification and activation.
    /// </summary>
    public void ReplaceFileFaces(long fileId, string newPath, IReadOnlyList<FontFaceInfo> faces)
    {
        InTransaction(() =>
        {
            int count = Scalar<int>("SELECT COUNT(*) FROM face WHERE file_id=@p0", fileId);
            if (count != faces.Count) throw new InvalidOperationException("The corrected file holds a different number of fonts.");
            var old = Query("SELECT face_index, fingerprint FROM face WHERE file_id=@p0", r => (r.GetInt32(0), r.GetString(1)), fileId).ToDictionary(x => x.Item1, x => x.Item2);
            foreach (var f in faces)
                if (old.TryGetValue(f.FaceIndex, out string? was) && was != f.Fingerprint) RecordSuccessor(was, f.Fingerprint);
            var info = new FileInfo(newPath);
            Exec("UPDATE font_file SET path=@p1, size=@p2, modified=@p3, missing=0 WHERE id=@p0", fileId, newPath,
                info.Exists ? info.Length : 0, info.Exists ? info.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture) : "");
            foreach (var f in faces)
                Exec("""
                    UPDATE face SET ps_name=@p2, family=@p3, style=@p4, full_name=@p5, gdi_family=@p6, version=@p7, foundry=@p8,
                        designer=@p9, copyright=@p10, format=@p11, is_variable=@p12, is_italic=@p13, is_monospace=@p14, is_symbol=@p15,
                        weight=@p16, width=@p17, glyph_count=@p18, fingerprint=@p19
                    WHERE file_id=@p0 AND face_index=@p1
                    """, fileId, f.FaceIndex, f.PostScriptName, f.Family, f.Style, f.FullName, f.GdiFamily, f.Version, f.Foundry,
                    Truncate(f.Designer, 200), Truncate(f.Copyright, 500), (int)f.Format, f.IsVariable, f.IsItalic, f.IsMonospace, f.IsSymbol,
                    f.Weight, f.Width, f.GlyphCount, f.Fingerprint);
        });
    }

    // ---- corrected files ------------------------------------------------------

    public FileOriginal? GetOriginal(long fileId) => Query(
        "SELECT file_id, original_path, backup_path, original_fingerprints, made FROM file_original WHERE file_id=@p0",
        r => new FileOriginal(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3).Split('+', StringSplitOptions.RemoveEmptyEntries),
            DateTime.Parse(r.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)), fileId).FirstOrDefault();

    public void AddOriginal(long fileId, string originalPath, string backupPath, IEnumerable<string> fingerprints) =>
        Exec("INSERT OR IGNORE INTO file_original(file_id, original_path, backup_path, original_fingerprints, made) VALUES(@p0,@p1,@p2,@p3,@p4)",
            fileId, originalPath, backupPath, string.Join("+", fingerprints), Now());

    public void DeleteOriginal(long fileId) => InTransaction(() =>
    {
        Exec("DELETE FROM file_original WHERE file_id=@p0", fileId);
        Exec("DELETE FROM face_alias WHERE face_id IN (SELECT id FROM face WHERE file_id=@p0)", fileId);
    });

    /// <summary>Remembers the names a face had before a correction. A name already remembered for it is not added twice.</summary>
    public void AddAlias(FaceAlias a) => Exec("""
        INSERT INTO face_alias(face_id, ps_name, family, gdi_family, style, full_name)
        SELECT @p0,@p1,@p2,@p3,@p4,@p5 WHERE NOT EXISTS (
            SELECT 1 FROM face_alias WHERE face_id=@p0 AND ps_name=@p1 AND family=@p2 AND gdi_family=@p3 AND style=@p4)
        """, a.FaceId, a.PostScriptName, a.Family, a.GdiFamily, a.Style, a.FullName);

    public IReadOnlyList<FaceAlias> GetAliases() => Query("SELECT face_id, ps_name, family, gdi_family, style, full_name FROM face_alias",
        r => new FaceAlias(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)));

    /// <summary>The content fingerprints corrected files had before they were corrected, with the face now holding each.</summary>
    public IReadOnlyDictionary<string, long> GetOriginalFingerprints()
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (fileId, prints) in Query("SELECT file_id, original_fingerprints FROM file_original", r => (r.GetInt64(0), r.GetString(1))))
        {
            var faces = Query("SELECT id FROM face WHERE file_id=@p0 ORDER BY face_index", r => r.GetInt64(0), fileId);
            var list = prints.Split('+', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < list.Length && i < faces.Count; i++) result.TryAdd(list[i], faces[i]);
        }
        return result;
    }

    /// <summary>Moves a hand-set classification from a font's old content to its new content, after the file was rewritten.</summary>
    public void CarryClassification(string oldFingerprint, string newFingerprint)
    {
        if (oldFingerprint.Length == 0 || newFingerprint.Length == 0 || oldFingerprint == newFingerprint) return;
        Exec("INSERT OR REPLACE INTO class_fix(fingerprint, classification) SELECT @p1, classification FROM class_fix WHERE fingerprint=@p0",
            oldFingerprint, newFingerprint);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>Removes faces from the catalogue. Returns vault files that are no longer referenced by any face.</summary>
    public IReadOnlyList<string> RemoveFaces(IReadOnlyCollection<long> faceIds)
    {
        var orphans = new List<string>();
        if (faceIds.Count == 0) return orphans;
        InTransaction(() =>
        {
            var fileIds = Query($"SELECT DISTINCT file_id FROM face WHERE id IN ({In(faceIds)})", r => r.GetInt64(0));
            // A collection file is one unit on disk, so removing any of its faces removes all of them.
            Exec($"DELETE FROM face WHERE file_id IN ({In(fileIds)})");
            orphans.AddRange(RemoveOrphanFiles(fileIds));
        });
        return orphans;
    }

    private List<string> RemoveOrphanFiles(IReadOnlyCollection<long> fileIds)
    {
        var vaultPaths = new List<string>();
        if (fileIds.Count == 0) return vaultPaths;
        var orphans = Query($"""
            SELECT id, path, companion_path, storage FROM font_file
            WHERE id IN ({In(fileIds)}) AND NOT EXISTS (SELECT 1 FROM face WHERE face.file_id = font_file.id)
            """, r => (Id: r.GetInt64(0), Path: r.GetString(1), Companion: r.IsDBNull(2) ? null : r.GetString(2), Storage: r.GetString(3)));
        foreach (var o in orphans)
        {
            if (o.Storage == nameof(StorageKind.Vault))
            {
                vaultPaths.Add(o.Path);
                if (o.Companion is not null) vaultPaths.Add(o.Companion);
            }
            Exec("DELETE FROM font_file WHERE id=@p0", o.Id);
        }
        return vaultPaths;
    }

    /// <summary>Drops every file of a storage kind that is not in <paramref name="keepPaths"/>; used when re-scanning system and Adobe fonts.</summary>
    public int RemoveFilesNotIn(StorageKind storage, IReadOnlyCollection<string> keepPaths)
    {
        var keep = new HashSet<string>(keepPaths, StringComparer.OrdinalIgnoreCase);
        var stale = Query("SELECT id, path FROM font_file WHERE storage=@p0", r => (Id: r.GetInt64(0), Path: r.GetString(1)), storage.ToString())
            .Where(f => !keep.Contains(f.Path)).ToList();
        InTransaction(() => { foreach (var f in stale) Exec("DELETE FROM font_file WHERE id=@p0", f.Id); });
        return stale.Count;
    }

    /// <summary>Removes one file record and its faces from the catalogue. The file on disk is not touched.</summary>
    public void RemoveFile(long fileId) => Exec("DELETE FROM font_file WHERE id=@p0", fileId);

    /// <summary>Records a file's activation. Turning it off also forgets the private copy it was loaded from.</summary>
    public void SetFileActivation(long fileId, ActivationMode mode) =>
        Exec(mode == ActivationMode.Inactive ? "UPDATE font_file SET activation=@p1, loaded_path=NULL WHERE id=@p0" : "UPDATE font_file SET activation=@p1 WHERE id=@p0",
            fileId, (int)mode);

    /// <summary>Records a file as active, and the private copy Windows loaded it from (null: loaded where it is).</summary>
    public void SetFileLoaded(long fileId, ActivationMode mode, string? loadedPath) =>
        Exec("UPDATE font_file SET activation=@p1, loaded_path=@p2 WHERE id=@p0", fileId, (int)mode, loadedPath);

    public void SetFileExternalState(long fileId, ActivationMode mode, string externalState) => InTransaction(() =>
    {
        Exec("UPDATE font_file SET activation=@p1 WHERE id=@p0", fileId, (int)mode);
        Exec("UPDATE face SET external_state=@p1 WHERE file_id=@p0", fileId, externalState);
    });

    public void SetFileMissing(long fileId, bool missing) => Exec("UPDATE font_file SET missing=@p1 WHERE id=@p0", fileId, missing);

    public void SetFavorite(IReadOnlyCollection<long> faceIds, bool favorite)
    {
        if (faceIds.Count > 0) Exec($"UPDATE face SET favorite=@p0 WHERE id IN ({In(faceIds)})", favorite);
    }

    public void SetComment(long faceId, string comment) => Exec("UPDATE face SET comment=@p1 WHERE id=@p0", faceId, comment);

    /// <summary>
    /// Sets the classification of faces. With <paramref name="remember"/> it is also kept by the fonts' content, so it
    /// survives the font being read again (an updated Windows or Adobe font, removing and adding it, a correction).
    /// </summary>
    public void SetClassification(IReadOnlyCollection<long> faceIds, string classification, bool remember = true)
    {
        if (faceIds.Count == 0) return;
        InTransaction(() =>
        {
            Exec($"UPDATE face SET classification=@p0 WHERE id IN ({In(faceIds)})", classification);
            if (remember)
                Exec($"INSERT OR REPLACE INTO class_fix(fingerprint, classification) SELECT DISTINCT fingerprint, @p0 FROM face WHERE id IN ({In(faceIds)}) AND fingerprint<>''",
                    classification);
        });
    }

    public void MoveFacesToLibrary(IReadOnlyCollection<long> faceIds, long libraryId)
    {
        if (faceIds.Count == 0) return;
        // Faces of one file stay together, and set membership does not cross libraries.
        InTransaction(() =>
        {
            string files = $"SELECT file_id FROM face WHERE id IN ({In(faceIds)})";
            Exec($"DELETE FROM set_face WHERE face_id IN (SELECT id FROM face WHERE file_id IN ({files}) AND library_id<>@p0)", libraryId);
            Exec($"UPDATE face SET library_id=@p0 WHERE file_id IN ({files})", libraryId);
        });
    }

    private const string FaceColumns = """
        f.id, f.file_id, f.library_id, ff.path, ff.companion_path, f.face_index, ff.storage, ff.activation, ff.missing,
        f.ps_name, f.family, f.style, f.full_name, f.gdi_family, f.version, f.foundry, f.designer, f.copyright, f.format,
        f.face_count, f.is_variable, f.is_italic, f.is_monospace, f.is_symbol, f.weight, f.width, f.glyph_count,
        f.fingerprint, f.classification, f.favorite, f.comment, f.date_added, f.source_id, f.external_state,
        EXISTS(SELECT 1 FROM file_original o WHERE o.file_id=f.file_id)
        """;

    private static FaceRow MapFace(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0), FileId = r.GetInt64(1), LibraryId = r.GetInt64(2), FilePath = r.GetString(3),
        CompanionPath = r.IsDBNull(4) ? null : r.GetString(4), FaceIndex = r.GetInt32(5),
        Storage = Enum.Parse<StorageKind>(r.GetString(6)), Activation = (ActivationMode)r.GetInt32(7), Missing = r.GetBoolean(8),
        PostScriptName = r.GetString(9), Family = r.GetString(10), Style = r.GetString(11), FullName = r.GetString(12),
        GdiFamily = r.GetString(13), Version = r.GetString(14), Foundry = r.GetString(15), Designer = r.GetString(16),
        Copyright = r.GetString(17), Format = (FontFormat)r.GetInt32(18), IsCollection = r.GetInt32(19) > 1,
        IsVariable = r.GetBoolean(20), IsItalic = r.GetBoolean(21), IsMonospace = r.GetBoolean(22), IsSymbol = r.GetBoolean(23),
        Weight = r.GetInt32(24), Width = r.GetInt32(25), GlyphCount = r.GetInt32(26), Fingerprint = r.GetString(27),
        Classification = r.GetString(28), Favorite = r.GetBoolean(29), Comment = r.GetString(30),
        DateAdded = DateTime.Parse(r.GetString(31), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        SourceId = r.GetString(32), ExternalState = r.GetString(33), Corrected = r.GetBoolean(34),
    };

    public FaceRow? GetFace(long id) =>
        Query($"SELECT {FaceColumns} FROM face f JOIN font_file ff ON ff.id=f.file_id WHERE f.id=@p0", MapFace, id).FirstOrDefault();

    public IReadOnlyList<FaceRow> GetFacesByIds(IReadOnlyCollection<long> ids) => ids.Count == 0 ? Array.Empty<FaceRow>() :
        Query($"SELECT {FaceColumns} FROM face f JOIN font_file ff ON ff.id=f.file_id WHERE f.id IN ({In(ids)})", MapFace);

    public IReadOnlyList<FaceRow> GetFacesByFile(long fileId) =>
        Query($"SELECT {FaceColumns} FROM face f JOIN font_file ff ON ff.id=f.file_id WHERE f.file_id=@p0 ORDER BY f.face_index", MapFace, fileId);

    public IReadOnlyList<FaceRow> FindByPostScriptName(string psName) =>
        Query($"SELECT {FaceColumns} FROM face f JOIN font_file ff ON ff.id=f.file_id WHERE f.ps_name=@p0 COLLATE NOCASE", MapFace, psName);

    /// <summary>Lists faces matching a query, sorted by family, then weight, width and slope.</summary>
    public IReadOnlyList<FaceRow> GetFaces(FaceQuery q) => GetFaces(q, null, SearchField.All);

    public IReadOnlyList<FaceRow> GetFaces(FaceQuery q, string? additionalText, SearchField additionalField)
    {
        var where = new List<string>();
        var args = new List<object?>();
        string P(object? v) { args.Add(v); return "@p" + (args.Count - 1); }

        if (q.LibraryId is long lib)
            where.Add(q.IncludeLinks ? $"(f.library_id={P(lib)} OR f.id IN (SELECT face_id FROM library_link WHERE library_id={P(lib)}))" : $"f.library_id={P(lib)}");
        if (q.LibraryKind is LibraryKind kind) where.Add($"f.library_id IN (SELECT id FROM library WHERE kind={P(kind.ToString())})");
        if (q.ManagedOnly) where.Add("ff.storage IN ('Vault','InPlace')");
        if (q.SetId is long set)
        {
            where.Add(q.IncludeChildSets
                ? $"""
                   f.id IN (WITH RECURSIVE tree(id) AS (SELECT {P(set)} UNION ALL SELECT s.id FROM font_set s JOIN tree t ON s.parent_id=t.id)
                            SELECT face_id FROM set_face WHERE set_id IN (SELECT id FROM tree))
                   """
                : $"f.id IN (SELECT face_id FROM set_face WHERE set_id={P(set)})");
        }
        if (q.Active is bool active) where.Add(active ? "ff.activation<>0" : "ff.activation=0");
        if (q.Favorite is bool fav) where.Add($"f.favorite={(fav ? 1 : 0)}");
        if (q.Format is FontFormat fmt) where.Add($"f.format={(int)fmt}");
        if (q.Variable is bool var) where.Add($"f.is_variable={(var ? 1 : 0)}");
        if (q.Monospace is bool mono) where.Add($"f.is_monospace={(mono ? 1 : 0)}");
        if (!string.IsNullOrWhiteSpace(q.Classification)) where.Add($"f.classification={P(q.Classification)} COLLATE NOCASE");
        if (!string.IsNullOrWhiteSpace(q.Foundry)) where.Add($"f.foundry LIKE {P("%" + EscapeLike(q.Foundry!) + "%")} ESCAPE '\\'");
        if (!string.IsNullOrWhiteSpace(q.Tag))
            where.Add($"f.id IN (SELECT ft.face_id FROM face_tag ft JOIN tag t ON t.id=ft.tag_id WHERE t.name={P(q.Tag)} COLLATE NOCASE)");
        if (q.AddedWithinDays is int days)
            where.Add($"f.date_added>={P(DateTime.UtcNow.AddDays(-days).ToString("o", CultureInfo.InvariantCulture))}");
        if (q.ProblemsOnly) where.Add("ff.missing=1");
        if (q.CorrectedOnly) where.Add("f.file_id IN (SELECT file_id FROM file_original)");
        if (q.DuplicatesOnly)
            where.Add($"""
                f.ps_name COLLATE NOCASE IN (
                    SELECT d.ps_name COLLATE NOCASE FROM face d JOIN font_file df ON df.id=d.file_id
                    {(q.ManagedOnly ? "WHERE df.storage IN ('Vault','InPlace')" : "")} GROUP BY d.ps_name COLLATE NOCASE HAVING COUNT(*)>1)
                """);
        AddSearch(q.Text, q.SearchIn);
        AddSearch(additionalText, additionalField);

        void AddSearch(string? text, SearchField field)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (string term in text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string p = P("%" + EscapeLike(term) + "%");
                string Like(string column) => $"{column} LIKE {p} ESCAPE '\\'";
                string tags = $"f.id IN (SELECT ft.face_id FROM face_tag ft JOIN tag t ON t.id=ft.tag_id WHERE {Like("t.name")})";
                string[] fields = field switch
                {
                    SearchField.Name => [Like("f.full_name"), Like("f.family"), Like("f.style")],
                    SearchField.PostScriptName => [Like("f.ps_name")],
                    SearchField.Family => [Like("f.family")],
                    SearchField.Style => [Like("f.style")],
                    SearchField.Foundry => [Like("f.foundry")],
                    SearchField.Classification => [Like("f.classification")],
                    SearchField.Type => [Like(TypeText)],
                    SearchField.Tags => [tags],
                    SearchField.Notes => [Like("f.comment")],
                    _ => [Like("f.family"), Like("f.style"), Like("f.ps_name"), Like("f.full_name"), Like("f.foundry"),
                          Like("f.classification"), Like(TypeText), Like("f.comment"), tags],
                };
                where.Add("(" + string.Join(" OR ", fields) + ")");
            }
        }
        var sql = new StringBuilder($"SELECT {FaceColumns} FROM face f JOIN font_file ff ON ff.id=f.file_id");
        if (where.Count > 0) sql.Append(" WHERE ").Append(string.Join(" AND ", where));
        sql.Append(" ORDER BY f.family COLLATE NOCASE, f.width, f.weight, f.is_italic, f.style COLLATE NOCASE, f.id");
        return Query(sql.ToString(), MapFace, args.ToArray());
    }

    /// <summary>The words a font's type is found by: what the Type column shows, and the usual other names for it.</summary>
    private const string TypeText = """
        (CASE f.format WHEN 1 THEN 'TrueType' WHEN 2 THEN 'OpenType TT TrueType' WHEN 3 THEN 'OpenType PS PostScript CFF'
                       WHEN 4 THEN 'PostScript Type 1' ELSE '' END || CASE WHEN f.is_variable=1 THEN ' variable' ELSE '' END)
        """;

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    /// <summary>File records of a storage kind, for re-scanning service libraries.</summary>
    public IReadOnlyList<(long Id, string Path, long Size, string Modified, ActivationMode Activation)> GetFiles(StorageKind storage) =>
        Query("SELECT id, path, size, modified, activation FROM font_file WHERE storage=@p0",
            r => (r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetString(3), (ActivationMode)r.GetInt32(4)), storage.ToString());

    /// <summary>Files WBFonts itself has active, for re-applying at sign-in and for clean-up.</summary>
    public IReadOnlyList<(long Id, string Path, string? Companion, ActivationMode Activation, string? Loaded)> GetManagedActiveFiles() =>
        GetManagedActiveFiles(restoring: false, keepTemporary: false);

    internal IReadOnlyList<(long Id, string Path, string? Companion, ActivationMode Activation, string? Loaded)>
        GetManagedActiveFiles(bool restoring, bool keepTemporary)
    {
        // Skip orphans when loading fonts, but still expire temporary activations at sign-in.
        string filter = restoring
            ? " AND (" + (keepTemporary ? "" : "activation=1 OR ") + "EXISTS(SELECT 1 FROM face WHERE file_id=font_file.id))"
            : "";
        return Query("SELECT id, path, companion_path, activation, loaded_path FROM font_file WHERE activation IN (1,2)" + filter,
            r => (r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), (ActivationMode)r.GetInt32(3), r.IsDBNull(4) ? null : r.GetString(4)));
    }

    /// <summary>
    /// Counts fonts held in the libraries (the default), or with <paramref name="managedOnly"/> false, every font
    /// WBFonts knows, Windows and Adobe included; "active" then also counts fonts Windows or Adobe made active.
    /// Faces, families and active count fonts (faces); Files counts font files.
    /// </summary>
    public (int Faces, int Families, int Files, int Active) GetCounts(bool managedOnly = true)
    {
        string managed = managedOnly ? "WHERE ff.storage IN ('Vault','InPlace')" : "";
        return (
            managedOnly ? Scalar<int>($"SELECT COUNT(*) FROM face f JOIN font_file ff ON ff.id=f.file_id {managed}")
                        : Scalar<int>("SELECT COUNT(*) FROM face"),
            managedOnly ? Scalar<int>($"SELECT COUNT(DISTINCT f.family COLLATE NOCASE) FROM face f JOIN font_file ff ON ff.id=f.file_id {managed}")
                        : Scalar<int>("SELECT COUNT(DISTINCT family COLLATE NOCASE) FROM face"),
            Scalar<int>($"SELECT COUNT(*) FROM font_file ff {managed}"),
            Scalar<int>($"SELECT COUNT(*) FROM face f JOIN font_file ff ON ff.id=f.file_id WHERE {(managedOnly ? "ff.activation IN (1,2)" : "ff.activation<>0")}"));
    }

    // ---- sets ---------------------------------------------------------------

    public IReadOnlyList<FontSet> GetSets(long? libraryId = null) => Query($"""
        SELECT s.id, s.library_id, s.parent_id, s.name, s.app_path, (SELECT COUNT(*) FROM set_face sf WHERE sf.set_id=s.id), s.uid
        FROM font_set s {(libraryId is null ? "" : "WHERE s.library_id=@p0")} ORDER BY s.name COLLATE NOCASE
        """, r => new FontSet(r.GetInt64(0), r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt64(2), r.GetString(3),
            r.IsDBNull(4) ? null : r.GetString(4), r.GetInt32(5)) { Uid = r.GetString(6) }, libraryId is null ? Array.Empty<object?>() : new object?[] { libraryId });

    public FontSet CreateSet(long libraryId, string name, long? parentId = null, string? appPath = null, string? uid = null)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("A set needs a name.");
        uid ??= NewUid();
        long id = Scalar<long>("INSERT INTO font_set(library_id,parent_id,name,app_path,created,uid) VALUES(@p0,@p1,@p2,@p3,@p4,@p5) RETURNING id",
            libraryId, parentId, name, appPath, Now(), uid);
        return new FontSet(id, libraryId, parentId, name, appPath) { Uid = uid };
    }

    public void RenameSet(long id, string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("A set needs a name.");
        Exec("UPDATE font_set SET name=@p1 WHERE id=@p0", id, name);
    }

    /// <summary>The ids of a set's sets, their sets, and so on (not the set itself).</summary>
    public IReadOnlyList<long> GetSetDescendants(long setId) => Query("""
        WITH RECURSIVE d(id) AS (SELECT id FROM font_set WHERE parent_id=@p0 UNION ALL SELECT s.id FROM font_set s JOIN d ON s.parent_id=d.id)
        SELECT id FROM d
        """, r => r.GetInt64(0), setId);

    /// <summary>
    /// Moves a set, with everything inside it, under another set of the same library, or to the top of
    /// its library when <paramref name="newParentId"/> is null. A set cannot move into itself or its own sets.
    /// </summary>
    public void MoveSet(long setId, long? newParentId)
    {
        InTransaction(() =>
        {
            long library = Scalar<long?>("SELECT library_id FROM font_set WHERE id=@p0", setId) ?? throw new ArgumentException("That set no longer exists.");
            if (newParentId is long parent)
            {
                if (parent == setId || GetSetDescendants(setId).Contains(parent)) throw new ArgumentException("A set cannot go inside itself or one of its own sets.");
                long? parentLibrary = Scalar<long?>("SELECT library_id FROM font_set WHERE id=@p0", parent);
                if (parentLibrary is null) throw new ArgumentException("The set to move into no longer exists.");
                if (parentLibrary != library) throw new ArgumentException("Sets can only move within their own library.");
            }
            Exec("UPDATE font_set SET parent_id=@p1 WHERE id=@p0", setId, newParentId);
        });
    }
    public void SetSetApp(long id, string? appPath) => Exec("UPDATE font_set SET app_path=@p1 WHERE id=@p0", id, appPath);
    public void DeleteSet(long id) => Exec("DELETE FROM font_set WHERE id=@p0", id);

    // ---- links ----------------------------------------------------------------

    /// <summary>
    /// Shows Windows, Adobe or Google fonts in one of the user's libraries without moving or copying them: the font
    /// stays in its service, and the library (and its sets) refer to it.
    /// </summary>
    public void LinkFaces(IReadOnlyCollection<long> faceIds, long libraryId) => InTransaction(() =>
    {
        foreach (long id in faceIds) Exec("INSERT OR IGNORE INTO library_link(library_id, face_id) VALUES(@p0,@p1)", libraryId, id);
    });

    /// <summary>Takes links out of a library, and out of its sets with them. The fonts themselves are untouched.</summary>
    public int UnlinkFaces(IReadOnlyCollection<long> faceIds, long libraryId)
    {
        if (faceIds.Count == 0) return 0;
        int removed = 0;
        InTransaction(() =>
        {
            Exec($"DELETE FROM set_face WHERE face_id IN ({In(faceIds)}) AND set_id IN (SELECT id FROM font_set WHERE library_id=@p0)", libraryId);
            removed = Exec($"DELETE FROM library_link WHERE library_id=@p0 AND face_id IN ({In(faceIds)})", libraryId);
        });
        return removed;
    }

    /// <summary>
    /// Gives a replacement font everything the user set up on another: its sets, tags, favourite, note and library links.
    /// Wherever the replacement would sit in a set or library it is not held by, it is linked there (a set holds only its
    /// library's fonts). Used when a PostScript font is retired for, or converted into, another font.
    /// </summary>
    public void TransferUsage(long fromFaceId, long toFaceId)
    {
        if (fromFaceId == toFaceId) return;
        InTransaction(() =>
        {
            long toLibrary = Scalar<long>("SELECT library_id FROM face WHERE id=@p0", toFaceId);
            // Libraries the old font belonged to: its own, the ones it was linked into, and those of its sets.
            var libraries = Query("""
                SELECT library_id FROM face WHERE id=@p0
                UNION SELECT library_id FROM library_link WHERE face_id=@p0
                UNION SELECT s.library_id FROM set_face sf JOIN font_set s ON s.id=sf.set_id WHERE sf.face_id=@p0
                """, r => r.GetInt64(0), fromFaceId);
            foreach (long library in libraries.Where(l => l != toLibrary))
                if (Scalar<string>("SELECT kind FROM library WHERE id=@p0", library) == nameof(LibraryKind.Local))
                    Exec("INSERT OR IGNORE INTO library_link(library_id, face_id) VALUES(@p0,@p1)", library, toFaceId);
            Exec("INSERT OR IGNORE INTO set_face(set_id, face_id) SELECT set_id, @p1 FROM set_face WHERE face_id=@p0", fromFaceId, toFaceId);
            Exec("INSERT OR IGNORE INTO face_tag(face_id, tag_id) SELECT @p1, tag_id FROM face_tag WHERE face_id=@p0", fromFaceId, toFaceId);
            Exec("UPDATE face SET favorite=1 WHERE id=@p1 AND (SELECT favorite FROM face WHERE id=@p0)=1", fromFaceId, toFaceId);
            Exec("UPDATE face SET comment=(SELECT comment FROM face WHERE id=@p0) WHERE id=@p1 AND comment=''", fromFaceId, toFaceId);
            string from = Scalar<string?>("SELECT fingerprint FROM face WHERE id=@p0", fromFaceId) ?? "", to = Scalar<string?>("SELECT fingerprint FROM face WHERE id=@p0", toFaceId) ?? "";
            RecordSuccessor(from, to);
        });
    }

    /// <summary>Which of these fonts a library links to, rather than holds.</summary>
    public HashSet<long> GetLinkedFaces(long libraryId, IReadOnlyCollection<long> faceIds) => faceIds.Count == 0 ? new() :
        Query($"SELECT face_id FROM library_link WHERE library_id=@p0 AND face_id IN ({In(faceIds)})", r => r.GetInt64(0), libraryId).ToHashSet();

    public void AddFacesToSet(long setId, IReadOnlyCollection<long> faceIds) => InTransaction(() =>
    {
        foreach (long f in faceIds) Exec("INSERT OR IGNORE INTO set_face(set_id,face_id) VALUES(@p0,@p1)", setId, f);
    });

    public void RemoveFacesFromSet(long setId, IReadOnlyCollection<long> faceIds)
    {
        if (faceIds.Count > 0) Exec($"DELETE FROM set_face WHERE set_id=@p0 AND face_id IN ({In(faceIds)})", setId);
    }

    // ---- tags ---------------------------------------------------------------

    public IReadOnlyList<Tag> GetTags() => Query("SELECT id, name FROM tag ORDER BY name COLLATE NOCASE", r => new Tag(r.GetInt64(0), r.GetString(1)));

    public IReadOnlyList<string> GetTagsForFace(long faceId) => Query(
        "SELECT t.name FROM tag t JOIN face_tag ft ON ft.tag_id=t.id WHERE ft.face_id=@p0 ORDER BY t.name COLLATE NOCASE", r => r.GetString(0), faceId);

    public IReadOnlyList<string> GetCommonTags(IReadOnlyCollection<long> faceIds)
    {
        if (faceIds.Count == 0) return Array.Empty<string>();
        if (faceIds.Count == 1) return GetTagsForFace(faceIds.First());
        var ids = faceIds.Distinct().ToArray();
        return Query($"""
            SELECT t.name FROM face_tag ft JOIN tag t ON t.id=ft.tag_id
            WHERE ft.face_id IN ({In(ids)}) GROUP BY ft.tag_id HAVING COUNT(*)=@p0
            ORDER BY t.name COLLATE NOCASE
            """, r => r.GetString(0), ids.Length);
    }

    public void AddTag(IReadOnlyCollection<long> faceIds, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || faceIds.Count == 0) return;
        InTransaction(() =>
        {
            Exec("INSERT OR IGNORE INTO tag(name) VALUES(@p0)", name);
            long tagId = Scalar<long>("SELECT id FROM tag WHERE name=@p0", name);
            foreach (long f in faceIds) Exec("INSERT OR IGNORE INTO face_tag(face_id,tag_id) VALUES(@p0,@p1)", f, tagId);
        });
    }

    public void RemoveTag(IReadOnlyCollection<long> faceIds, string name)
    {
        if (faceIds.Count == 0) return;
        Exec($"DELETE FROM face_tag WHERE tag_id=(SELECT id FROM tag WHERE name=@p0) AND face_id IN ({In(faceIds)})", name.Trim());
        Exec("DELETE FROM tag WHERE NOT EXISTS (SELECT 1 FROM face_tag ft WHERE ft.tag_id=tag.id)");
    }

    // ---- smart sets ---------------------------------------------------------

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault };

    public IReadOnlyList<SmartSet> GetSmartSets() => Query("SELECT id, name, query, builtin, uid FROM smart_set ORDER BY builtin DESC, id",
        r => new SmartSet(r.GetInt64(0), r.GetString(1), JsonSerializer.Deserialize<FaceQuery>(r.GetString(2), Json) ?? new FaceQuery(), r.GetBoolean(3)) { Uid = r.GetString(4) });

    public SmartSet AddSmartSet(string name, FaceQuery query, bool builtIn = false, string? uid = null)
    {
        uid ??= builtIn ? "builtin:" + name.Trim() : NewUid();
        long id = Scalar<long>("INSERT INTO smart_set(name,query,builtin,uid) VALUES(@p0,@p1,@p2,@p3) RETURNING id",
            name.Trim(), JsonSerializer.Serialize(query, Json), builtIn, uid);
        return new SmartSet(id, name.Trim(), query, builtIn) { Uid = uid };
    }

    /// <summary>Replaces what a saved search looks for, keeping its place in the sidebar.</summary>
    public void UpdateSmartSet(long id, string name, FaceQuery query) =>
        Exec("UPDATE smart_set SET name=@p1, query=@p2 WHERE id=@p0 AND builtin=0", id, name.Trim(), JsonSerializer.Serialize(query, Json));

    public void DeleteSmartSet(long id) => Exec("DELETE FROM smart_set WHERE id=@p0 AND builtin=0", id);

    public void RenameSmartSet(long id, string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("A smart set needs a name.");
        Exec("UPDATE smart_set SET name=@p1 WHERE id=@p0 AND builtin=0", id, name);
    }

    // ---- Google catalogue ---------------------------------------------------

    public void ReplaceGoogleCatalogue(IReadOnlyCollection<GoogleFamily> families) => InTransaction(() =>
    {
        Exec("DELETE FROM google_family");
        foreach (var f in families)
            Exec("""
                INSERT OR REPLACE INTO google_family(family,category,style_count,subsets,popularity,last_modified,is_variable,styles,designers,axes,date_added)
                VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10)
                """, f.Family, f.Category, f.StyleCount, f.Subsets, f.Popularity, f.LastModified, f.IsVariable, f.Styles, f.Designers, f.Axes, f.DateAdded);
    });

    public int GoogleCatalogueCount() => Scalar<int>("SELECT COUNT(*) FROM google_family");

    // Build the downloaded family lookup once per query, instead of scanning faces for every family.
    private const string GoogleInstalled = """
        g.family COLLATE NOCASE IN (SELECT f.source_id FROM face f JOIN library l ON l.id=f.library_id WHERE l.kind='Google')
        """;

    public int CountAvailableGoogleFamilies(string text) =>
        Scalar<int>($"SELECT COUNT(*) FROM google_family g WHERE g.family LIKE @p0 ESCAPE '\\' AND NOT ({GoogleInstalled})",
            "%" + EscapeLike(text.Trim()) + "%");

    public IReadOnlyList<GoogleFamily> GetGoogleCatalogue(string? text = null, string? category = null, bool installedOnly = false)
    {
        var where = new List<string>();
        var args = new List<object?>();
        if (!string.IsNullOrWhiteSpace(text)) { args.Add("%" + EscapeLike(text!.Trim()) + "%"); where.Add($"g.family LIKE @p{args.Count - 1} ESCAPE '\\'"); }
        if (!string.IsNullOrWhiteSpace(category)) { args.Add(category); where.Add($"g.category=@p{args.Count - 1} COLLATE NOCASE"); }
        if (installedOnly) where.Add(GoogleInstalled);
        return Query($"""
            SELECT g.family, g.category, g.style_count, g.subsets, g.popularity, g.last_modified, g.is_variable, {GoogleInstalled},
                   g.styles, g.designers, g.axes, g.date_added
            FROM google_family g {(where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "")}
            ORDER BY g.popularity, g.family COLLATE NOCASE
            """, r => new GoogleFamily(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetInt32(4), r.GetString(5),
                r.GetBoolean(6), r.GetBoolean(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11)), args.ToArray());
    }

    public IReadOnlyList<string> GetGoogleCategories() =>
        Query("SELECT DISTINCT category FROM google_family ORDER BY category", r => r.GetString(0));

    public IReadOnlyList<string> GetClassifications() =>
        Query("SELECT DISTINCT classification FROM face WHERE classification<>'' ORDER BY classification COLLATE NOCASE", r => r.GetString(0));

    /// <summary>Face ids in a library that were added for one source item (an Adobe font id or a Google family).</summary>
    public IReadOnlyList<long> GetFaceIdsBySource(long libraryId, string sourceId) =>
        Query("SELECT id FROM face WHERE library_id=@p0 AND source_id=@p1 COLLATE NOCASE", r => r.GetInt64(0), libraryId, sourceId);

    public void SetSourceId(IReadOnlyCollection<long> faceIds, string sourceId)
    {
        if (faceIds.Count > 0) Exec($"UPDATE face SET source_id=@p0 WHERE id IN ({In(faceIds)})", sourceId);
    }

    // ---- relinking, shapes, archives ----------------------------------------

    /// <param name="LoadedPath">The private copy Windows loaded an active font from, or null when it was loaded where it is.</param>
    public sealed record FileRecord(long Id, string Path, string? CompanionPath, StorageKind Storage, ActivationMode Activation, string? LoadedPath = null);

    public FileRecord? GetFile(long id) => Query("SELECT id, path, companion_path, storage, activation, loaded_path FROM font_file WHERE id=@p0",
        r => new FileRecord(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), Enum.Parse<StorageKind>(r.GetString(3)),
            (ActivationMode)r.GetInt32(4), r.IsDBNull(5) ? null : r.GetString(5)), id).FirstOrDefault();

    /// <summary>Points a catalogued file at a new location. Its faces, sets, favourites and tags are untouched.</summary>
    public void RelinkFile(long fileId, string newPath, string? companionPath, StorageKind storage)
    {
        Exec("DELETE FROM folder_file WHERE path=@p0", newPath);
        var info = new FileInfo(newPath);
        Exec("UPDATE font_file SET path=@p1, companion_path=@p2, storage=@p3, size=@p4, modified=@p5, missing=0 WHERE id=@p0",
            fileId, newPath, companionPath, storage.ToString(), info.Exists ? info.Length : 0,
            info.Exists ? info.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture) : "");
    }

    /// <summary>Replaces a leading folder in every stored path; used when a restored vault lands somewhere new.</summary>
    public int RebasePaths(string oldRoot, string newRoot)
    {
        if (string.Equals(oldRoot, newRoot, StringComparison.OrdinalIgnoreCase)) return 0;
        const string match = "lower(substr({0}, 1, length(@p0))) = lower(@p0)";
        int n = Exec($"UPDATE font_file SET path = @p1 || substr(path, length(@p0) + 1) WHERE {string.Format(match, "path")}", oldRoot, newRoot);
        Exec($"UPDATE font_file SET companion_path = @p1 || substr(companion_path, length(@p0) + 1) WHERE companion_path IS NOT NULL AND {string.Format(match, "companion_path")}", oldRoot, newRoot);
        return n;
    }

    /// <summary>Points the one file stored at <paramref name="oldPath"/> (or using it as its companion) at <paramref name="newPath"/>.</summary>
    public void ReplaceFilePath(string oldPath, string newPath)
    {
        Exec("UPDATE font_file SET path=@p1 WHERE lower(path)=lower(@p0)", oldPath, newPath);
        Exec("UPDATE font_file SET companion_path=@p1 WHERE lower(companion_path)=lower(@p0)", oldPath, newPath);
    }

    /// <summary>Changes the start of the kept originals' paths, which are stored relative to the font folder.</summary>
    public int RebaseOriginalBackups(string oldPrefix, string newPrefix) =>
        Exec("UPDATE file_original SET backup_path = @p1 || substr(backup_path, length(@p0) + 1) WHERE lower(substr(backup_path, 1, length(@p0))) = lower(@p0)",
            oldPrefix, newPrefix);

    /// <summary>Marks everything inactive; used on a catalogue that was copied from another session or machine.</summary>
    public void ClearManagedActivation(bool keepPermanent) =>
        Exec(keepPermanent ? "UPDATE font_file SET activation=0 WHERE activation=1" : "UPDATE font_file SET activation=0 WHERE activation IN (1,2)");

    /// <summary>Writes a consistent copy of the catalogue to another file while it stays open here.</summary>
    public void BackupTo(string path)
    {
        lock (_gate)
        {
            using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            target.Open();
            _db.BackupDatabase(target);
        }
    }

    /// <summary>Shape features per face. An empty array means the face was examined and has no usable Latin letters.</summary>
    public Dictionary<long, byte[]> GetShapes() =>
        Query("SELECT face_id, features FROM face_shape", r => (Id: r.GetInt64(0), Data: (byte[])r[1])).ToDictionary(x => x.Id, x => x.Data);

    public IReadOnlyList<long> GetFaceIdsWithoutShape() =>
        Query("SELECT f.id FROM face f WHERE NOT EXISTS (SELECT 1 FROM face_shape s WHERE s.face_id = f.id) ORDER BY f.id", r => r.GetInt64(0));

    public void SaveShapes(IReadOnlyCollection<(long FaceId, byte[] Features)> shapes) => InTransaction(() =>
    {
        foreach (var (id, features) in shapes)
            Exec("INSERT OR REPLACE INTO face_shape(face_id, features) SELECT @p0, @p1 WHERE EXISTS (SELECT 1 FROM face WHERE id=@p0)", id, features);
    });
}
