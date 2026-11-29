using System.Globalization;
using Microsoft.Data.Sqlite;

namespace WBFonts.Core.Data;

/// <summary>Rows copied out of one catalogue table.</summary>
internal sealed record TableRows(string Table, string[] Columns, List<object?[]> Rows)
{
    public int Index(string column) => Array.IndexOf(Columns, column);
}

/// <summary>
/// Catalogue rows kept from before something was taken out of the catalogue (fonts, a set, a library, a smart set), so
/// <see cref="Database.Restore"/> can put them back. Nothing on disk is kept: a font whose file has since gone comes
/// back marked missing.
/// </summary>
public sealed class CatalogueSnapshot
{
    internal List<TableRows> Tables { get; } = new();
    internal List<(long FaceId, string Tag)> Tags { get; } = new();
    public bool IsEmpty => Tables.All(t => t.Rows.Count == 0);

    internal void Add(TableRows rows) => Tables.Add(rows);
    internal void Add(CatalogueSnapshot other) { Tables.AddRange(other.Tables); Tags.AddRange(other.Tags); }
}

/// <summary>
/// What the user had set on some fonts before a change to it: their library, sets, links, tags, favourite, note and
/// classification. <see cref="Database.Restore(UsageSnapshot)"/> puts it back on the fonts that are still there.
/// </summary>
public sealed class UsageSnapshot
{
    internal List<long> FaceIds { get; } = new();
    internal TableRows Faces { get; init; } = null!;
    internal TableRows SetFaces { get; init; } = null!;
    internal TableRows Links { get; init; } = null!;
    internal List<(long FaceId, string Tag)> Tags { get; } = new();
    internal List<(string Fingerprint, string? Classification)> ClassFixes { get; } = new();
}

/// <summary>What <see cref="Database.Restore(CatalogueSnapshot)"/> put back: the fonts by their ids now, and how each file was active.</summary>
public sealed record PutBackResult(IReadOnlyList<long> FaceIds, IReadOnlyList<(IReadOnlyList<long> FaceIds, ActivationMode Mode)> Active, int Skipped);

// Undo: copies of catalogue rows taken before a change, and putting them back.
public sealed partial class Database
{
    private TableRows Rows(string table, string where, params object?[] args)
    {
        lock (_gate)
        {
            using var cmd = Command($"SELECT * FROM {table} WHERE {where}", args);
            using var reader = cmd.ExecuteReader();
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
            var rows = new List<object?[]>();
            while (reader.Read())
            {
                var values = new object?[columns.Length];
                reader.GetValues(values!);
                for (int i = 0; i < values.Length; i++) if (values[i] is DBNull) values[i] = null;
                rows.Add(values);
            }
            return new TableRows(table, columns, rows);
        }
    }

    private List<(long, string)> TagRows(string faceWhere) =>
        Query($"SELECT ft.face_id, t.name FROM face_tag ft JOIN tag t ON t.id=ft.tag_id WHERE ft.face_id IN ({faceWhere})", r => (r.GetInt64(0), r.GetString(1)));

    /// <summary>Everything the catalogue holds about these font files and their fonts.</summary>
    public CatalogueSnapshot SnapshotFiles(IReadOnlyCollection<long> fileIds)
    {
        var snap = new CatalogueSnapshot();
        if (fileIds.Count == 0) return snap;
        lock (_gate)
        {
            string files = In(fileIds), faces = $"SELECT id FROM face WHERE file_id IN ({files})";
            snap.Add(Rows("font_file", $"id IN ({files})"));
            snap.Add(Rows("face", $"file_id IN ({files})"));
            snap.Add(Rows("set_face", $"face_id IN ({faces})"));
            snap.Add(Rows("library_link", $"face_id IN ({faces})"));
            snap.Add(Rows("face_shape", $"face_id IN ({faces})"));
            snap.Add(Rows("face_alias", $"face_id IN ({faces})"));
            snap.Add(Rows("file_original", $"file_id IN ({files})"));
            snap.Tags.AddRange(TagRows(faces));
        }
        return snap;
    }

    /// <summary>The files behind these fonts, whole (see <see cref="SnapshotFiles"/>).</summary>
    public CatalogueSnapshot SnapshotFacesFiles(IReadOnlyCollection<long> faceIds) => faceIds.Count == 0 ? new CatalogueSnapshot() :
        SnapshotFiles(Query($"SELECT DISTINCT file_id FROM face WHERE id IN ({In(faceIds)})", r => r.GetInt64(0)));

    /// <summary>Sets (with the sets inside them) and which fonts are in them.</summary>
    public CatalogueSnapshot SnapshotSets(IReadOnlyCollection<long> setIds)
    {
        var snap = new CatalogueSnapshot();
        if (setIds.Count == 0) return snap;
        var all = setIds.Concat(setIds.SelectMany(GetSetDescendants)).Distinct().ToList();
        snap.Add(Rows("font_set", $"id IN ({In(all)})"));
        snap.Add(Rows("set_face", $"set_id IN ({In(all)})"));
        return snap;
    }

    /// <summary>A library: the library, its sets, its fonts and the links into it.</summary>
    public CatalogueSnapshot SnapshotLibrary(long libraryId)
    {
        var snap = new CatalogueSnapshot();
        snap.Add(Rows("library", "id=@p0", libraryId));
        snap.Add(SnapshotSets(Query("SELECT id FROM font_set WHERE library_id=@p0", r => r.GetInt64(0), libraryId)));
        snap.Add(SnapshotFiles(Query("SELECT DISTINCT file_id FROM face WHERE library_id=@p0", r => r.GetInt64(0), libraryId)));
        snap.Add(Rows("library_link", "library_id=@p0", libraryId));
        return snap;
    }

    public CatalogueSnapshot SnapshotSmartSet(long id)
    {
        var snap = new CatalogueSnapshot();
        snap.Add(Rows("smart_set", "id=@p0", id));
        return snap;
    }

    // Which table each id column points at, for tables whose rows are put back.
    private static readonly Dictionary<string, (string Column, string Table)[]> References = new()
    {
        ["library"] = Array.Empty<(string, string)>(),
        ["font_set"] = new[] { ("library_id", "library"), ("parent_id", "font_set") },
        ["font_file"] = Array.Empty<(string, string)>(),
        ["face"] = new[] { ("file_id", "font_file"), ("library_id", "library") },
        ["set_face"] = new[] { ("set_id", "font_set"), ("face_id", "face") },
        ["library_link"] = new[] { ("library_id", "library"), ("face_id", "face") },
        ["face_shape"] = new[] { ("face_id", "face") },
        ["face_alias"] = new[] { ("face_id", "face") },
        ["file_original"] = new[] { ("file_id", "font_file") },
        ["smart_set"] = Array.Empty<(string, string)>(),
    };

    // Tables keyed by their own id, which comes back as it was unless something else has taken it since.
    private static readonly HashSet<string> OwnIds = new() { "library", "font_set", "font_file", "face", "smart_set" };

    /// <summary>
    /// Puts back what a snapshot holds. Rows keep their ids where they are free; a library or set that came back
    /// another way (sharing) is matched by its uid. A font file catalogued again since is left as it is now, and
    /// anything pointing at something that no longer exists (a set deleted since) is skipped. Files come back
    /// inactive; <see cref="PutBackResult.Active"/> says how they were active, for the caller to switch back on.
    /// </summary>
    public PutBackResult Restore(CatalogueSnapshot snapshot)
    {
        var map = OwnIds.Concat(new[] { "face_alias" }).ToDictionary(t => t, _ => new Dictionary<long, long>());
        var skipped = OwnIds.ToDictionary(t => t, _ => new HashSet<long>());
        var faces = new List<long>();
        var active = new List<(IReadOnlyList<long>, ActivationMode)>();
        var fileModes = new Dictionary<long, ActivationMode>();
        int skips = 0;
        string[] order = { "library", "font_set", "font_file", "face", "set_face", "library_link", "face_shape", "face_alias", "file_original", "smart_set" };
        InTransaction(() =>
        {
            foreach (string table in order)
            {
                var rows = snapshot.Tables.Where(t => t.Table == table).ToList();
                if (rows.Count == 0) continue;
                var columns = rows[0].Columns;
                var all = rows.SelectMany(t => t.Rows).ToList();
                int id = Array.IndexOf(columns, "id");
                // A set's parent goes back before it.
                if (table == "font_set") all = ParentsFirst(all, id, Array.IndexOf(columns, "parent_id"));
                foreach (var original in all)
                {
                    var row = (object?[])original.Clone();
                    bool skip = false;
                    foreach (var (column, target) in References[table])
                    {
                        int c = Array.IndexOf(columns, column);
                        if (c < 0 || row[c] is not long key) continue;
                        if (skipped.TryGetValue(target, out var gone) && gone.Contains(key)) { skip = true; break; }
                        if (map[target].TryGetValue(key, out long now)) row[c] = now;
                    }
                    long? oldId = id >= 0 ? (long)row[id]! : null;
                    if (!skip && !TryPutBack(table, columns, row, oldId, map, fileModes)) skip = true;
                    if (skip)
                    {
                        skips++;
                        if (oldId is long o && skipped.TryGetValue(table, out var set)) set.Add(o);
                    }
                }
            }
            foreach (var (faceId, tag) in snapshot.Tags)
            {
                if (!map["face"].TryGetValue(faceId, out long now)) continue;
                Exec("INSERT OR IGNORE INTO tag(name) VALUES(@p0)", tag);
                Exec("INSERT OR IGNORE INTO face_tag(face_id, tag_id) SELECT @p0, id FROM tag WHERE name=@p1", now, tag);
            }
        });
        faces.AddRange(map["face"].Values);
        foreach (var group in fileModes.Where(f => f.Value != ActivationMode.Inactive).GroupBy(f => f.Value))
        {
            var files = group.Select(f => f.Key).ToList();
            var ids = Query($"SELECT id FROM face WHERE file_id IN ({In(files)})", r => r.GetInt64(0));
            if (ids.Count > 0) active.Add((ids, group.Key));
        }
        return new PutBackResult(faces, active, skips);
    }

    private bool TryPutBack(string table, string[] columns, object?[] row, long? oldId, Dictionary<string, Dictionary<long, long>> map,
        Dictionary<long, ActivationMode> fileModes)
    {
        var cols = columns.ToList();
        var values = row.ToList();
        void Set(string column, object? value) { int i = cols.IndexOf(column); if (i >= 0) values[i] = value; }
        object? Get(string column) { int i = cols.IndexOf(column); return i >= 0 ? values[i] : null; }

        if (table is "library" or "font_set" && Get("uid") is string { Length: > 0 } uid &&
            Scalar<long?>($"SELECT id FROM {table} WHERE uid=@p0", uid) is long same)
        {
            map[table][oldId!.Value] = same; // it came back already, through sharing
            return true;
        }
        if (table == "font_file")
        {
            string path = (string)Get("path")!;
            if (FindFileId(path) is not null) return false; // catalogued again since: leave it as it is now
            fileModes[oldId!.Value] = (ActivationMode)Convert.ToInt32(Get("activation") ?? 0L, CultureInfo.InvariantCulture);
            Set("activation", (long)ActivationMode.Inactive);
            Set("loaded_path", null);
            Set("missing", File.Exists(path) ? 0L : 1L);
        }
        if (table == "face_alias" || oldId is long taken && Scalar<long>($"SELECT COUNT(*) FROM {table} WHERE id=@p0", taken) > 0)
        {
            int i = cols.IndexOf("id");
            cols.RemoveAt(i); values.RemoveAt(i);
        }
        string sql = $"INSERT INTO {table}({string.Join(",", cols)}) VALUES({string.Join(",", cols.Select((_, i) => "@p" + i))})" +
                     (cols.Contains("id") || !columns.Contains("id") ? "" : " RETURNING id");
        try
        {
            if (sql.EndsWith(" RETURNING id", StringComparison.Ordinal))
            {
                long now = Scalar<long>(sql, values.ToArray());
                if (oldId is long o) map[table][o] = now;
                if (table == "font_file" && now != oldId) { fileModes[now] = fileModes[oldId!.Value]; fileModes.Remove(oldId!.Value); }
            }
            else
            {
                Exec(sql, values.ToArray());
                if (oldId is long o) map[table][o] = o;
            }
            return true;
        }
        catch (SqliteException) { return false; } // points at something gone since, or is already there
    }

    private static List<object?[]> ParentsFirst(List<object?[]> rows, int id, int parent)
    {
        var ids = rows.Select(r => (long)r[id]!).ToHashSet();
        var done = new HashSet<long>();
        var result = new List<object?[]>();
        var left = rows.ToList();
        while (left.Count > 0)
        {
            var ready = left.Where(r => r[parent] is not long p || !ids.Contains(p) || done.Contains(p)).ToList();
            if (ready.Count == 0) ready = left; // a loop cannot happen, but never spin
            foreach (var r in ready) { result.Add(r); done.Add((long)r[id]!); left.Remove(r); }
        }
        return result;
    }

    /// <summary>What the user had set on these fonts, and the other fonts of their files (which move with them).</summary>
    public UsageSnapshot SnapshotUsage(IReadOnlyCollection<long> faceIds)
    {
        lock (_gate)
        {
            string faces = faceIds.Count == 0 ? "-1" : $"SELECT id FROM face WHERE file_id IN (SELECT file_id FROM face WHERE id IN ({In(faceIds)}))";
            var snap = new UsageSnapshot
            {
                Faces = Rows("face", $"id IN ({faces})"),
                SetFaces = Rows("set_face", $"face_id IN ({faces})"),
                Links = Rows("library_link", $"face_id IN ({faces})"),
            };
            int id = snap.Faces.Index("id"), print = snap.Faces.Index("fingerprint");
            snap.FaceIds.AddRange(snap.Faces.Rows.Select(r => (long)r[id]!));
            snap.Tags.AddRange(TagRows(faces));
            foreach (string fingerprint in snap.Faces.Rows.Select(r => (string)r[print]!).Where(p => p.Length > 0).Distinct())
                snap.ClassFixes.Add((fingerprint, Scalar<string?>("SELECT classification FROM class_fix WHERE fingerprint=@p0", fingerprint)));
            return snap;
        }
    }

    /// <summary>Puts back what a <see cref="UsageSnapshot"/> holds, on those of its fonts still in the catalogue.</summary>
    public void Restore(UsageSnapshot snapshot)
    {
        if (snapshot.FaceIds.Count == 0) return;
        InTransaction(() =>
        {
            var there = Query($"SELECT id FROM face WHERE id IN ({In(snapshot.FaceIds)})", r => r.GetInt64(0)).ToHashSet();
            if (there.Count == 0) return;
            var f = snapshot.Faces;
            int id = f.Index("id"), lib = f.Index("library_id"), cls = f.Index("classification"), fav = f.Index("favorite"), note = f.Index("comment");
            foreach (var row in f.Rows.Where(r => there.Contains((long)r[id]!)))
            {
                Exec("UPDATE face SET classification=@p1, favorite=@p2, comment=@p3 WHERE id=@p0", row[id], row[cls], row[fav], row[note]);
                Exec("UPDATE face SET library_id=@p1 WHERE id=@p0 AND EXISTS (SELECT 1 FROM library WHERE id=@p1)", row[id], row[lib]);
            }
            string list = In(there);
            Exec($"DELETE FROM set_face WHERE face_id IN ({list})");
            Exec($"DELETE FROM library_link WHERE face_id IN ({list})");
            Exec($"DELETE FROM face_tag WHERE face_id IN ({list})");
            foreach (var row in snapshot.SetFaces.Rows.Where(r => there.Contains((long)r[snapshot.SetFaces.Index("face_id")]!)))
                Exec("INSERT OR IGNORE INTO set_face(set_id, face_id) SELECT @p0, @p1 WHERE EXISTS (SELECT 1 FROM font_set WHERE id=@p0)",
                    row[snapshot.SetFaces.Index("set_id")], row[snapshot.SetFaces.Index("face_id")]);
            foreach (var row in snapshot.Links.Rows.Where(r => there.Contains((long)r[snapshot.Links.Index("face_id")]!)))
                Exec("INSERT OR IGNORE INTO library_link(library_id, face_id) SELECT @p0, @p1 WHERE EXISTS (SELECT 1 FROM library WHERE id=@p0)",
                    row[snapshot.Links.Index("library_id")], row[snapshot.Links.Index("face_id")]);
            foreach (var (faceId, tag) in snapshot.Tags.Where(t => there.Contains(t.FaceId)))
            {
                Exec("INSERT OR IGNORE INTO tag(name) VALUES(@p0)", tag);
                Exec("INSERT OR IGNORE INTO face_tag(face_id, tag_id) SELECT @p0, id FROM tag WHERE name=@p1", faceId, tag);
            }
            Exec("DELETE FROM tag WHERE NOT EXISTS (SELECT 1 FROM face_tag ft WHERE ft.tag_id=tag.id)");
            foreach (var (fingerprint, classification) in snapshot.ClassFixes)
                if (classification is null) Exec("DELETE FROM class_fix WHERE fingerprint=@p0", fingerprint);
                else Exec("INSERT OR REPLACE INTO class_fix(fingerprint, classification) VALUES(@p0,@p1)", fingerprint, classification);
        });
    }

    /// <summary>A set's name and the set it sits in, for undoing a rename or a move; null when it no longer exists.</summary>
    public (string Name, long? ParentId)? GetSetPlace(long setId)
    {
        var found = Query("SELECT name, parent_id FROM font_set WHERE id=@p0", r => (r.GetString(0), r.IsDBNull(1) ? (long?)null : r.GetInt64(1)), setId);
        return found.Count == 0 ? null : found[0];
    }
}
