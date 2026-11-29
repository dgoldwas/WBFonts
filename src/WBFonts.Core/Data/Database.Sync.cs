using System.Globalization;

namespace WBFonts.Core.Data;

/// <summary>
/// One thing known about the shared library: that a font is in a library, is a favourite, is in a set, and so on.
/// <see cref="Value"/> null means "not so" (removed, not a favourite). The newest <see cref="Stamp"/> wins when two
/// computers disagree. <see cref="Applied"/> says whether this catalogue already matches the fact; it never travels.
/// <see cref="Hint"/> is extra detail for people and for finding the font (names, where its file is); it is never compared.
/// </summary>
public sealed record SyncFact(string Kind, string A, string B, string? Value, string Stamp, string Hint = "", bool Applied = false)
{
    public (string, string, string) Key => (Kind, A, B);
}

/// <summary>A font file in the font folder that is not in the catalogue, as last read.</summary>
public sealed record FolderFile(string Path, long Size, string Modified, string Prints, string Names)
{
    public IReadOnlyList<string> Fingerprints => Prints.Split('+', StringSplitOptions.RemoveEmptyEntries);
    /// <summary>The file could not be read as a font.</summary>
    public bool Unreadable => Prints.Length == 0;
}

// The catalogue's side of sharing a library between computers: the facts table, the clock that stamps them, and the
// plain reads and writes WBFonts.Core.Sharing.SharedLibrary needs. No decisions are made here.
public sealed partial class Database
{
    public const string DeviceIdSetting = "sync.deviceId", DeviceHostSetting = "sync.deviceHost", ClockSetting = "sync.clock";

    /// <summary>The kinds of fact that describe a font by its content, so they apply to whichever rows hold that font.</summary>
    public static readonly string[] FaceFactKinds = { "fav", "note", "tag", "member", "link", "alias", "orig" };

    private string? _deviceId;
    private long _clock;

    /// <summary>
    /// This catalogue's id among the computers sharing a library. A catalogue copied to another computer gets a new one,
    /// so two computers never write the same state file.
    /// </summary>
    public string DeviceId
    {
        get
        {
            if (_deviceId is not null) return _deviceId;
            lock (_gate)
            {
                string host = Environment.MachineName;
                string? id = GetSetting(DeviceIdSetting);
                if (string.IsNullOrEmpty(id) || !string.Equals(GetSetting(DeviceHostSetting), host, StringComparison.OrdinalIgnoreCase))
                {
                    id = Guid.NewGuid().ToString("N");
                    SetSetting(DeviceIdSetting, id);
                    SetSetting(DeviceHostSetting, host);
                }
                return _deviceId = id;
            }
        }
    }

    /// <summary>
    /// A stamp later than every stamp this catalogue has made or seen: the time, or one tick past the last stamp when the
    /// clock has not moved (or was set back). Stamps sort as text.
    /// </summary>
    public string NextStamp()
    {
        lock (_gate)
        {
            if (_clock == 0) _clock = long.TryParse(GetSetting(ClockSetting), NumberStyles.Integer, CultureInfo.InvariantCulture, out long saved) ? saved : 0;
            _clock = Math.Max(DateTime.UtcNow.Ticks, _clock + 1);
            return FormatStamp(_clock, DeviceId);
        }
    }

    public static string FormatStamp(long ticks, string deviceId) =>
        ticks.ToString("x16", CultureInfo.InvariantCulture) + "-" + (deviceId.Length > 8 ? deviceId[..8] : deviceId);

    /// <summary>When a stamp was made.</summary>
    public static DateTime StampTime(string stamp) =>
        stamp.Length >= 16 && long.TryParse(stamp.AsSpan(0, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long ticks)
            && ticks > 0 && ticks < DateTime.MaxValue.Ticks ? new DateTime(ticks, DateTimeKind.Utc) : DateTime.MinValue;

    /// <summary>Keeps this catalogue's clock ahead of a stamp another computer made, so a later change here sorts later.</summary>
    public void ObserveStamp(string stamp)
    {
        if (stamp.Length < 16 || !long.TryParse(stamp.AsSpan(0, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long ticks)) return;
        lock (_gate) { if (ticks > _clock) _clock = ticks; }
    }

    /// <summary>Saves the clock, so stamps keep rising after a restart even if the PC's clock was set back.</summary>
    public void SaveClock()
    {
        long clock;
        lock (_gate) clock = _clock;
        if (clock > 0) SetSetting(ClockSetting, clock.ToString(CultureInfo.InvariantCulture));
    }

    // ---- facts --------------------------------------------------------------

    public List<SyncFact> GetFacts() => Query("SELECT kind, a, b, value, stamp, hint, applied FROM sync_fact",
        r => new SyncFact(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetString(4), r.GetString(5), r.GetBoolean(6)));

    public int FactCount() => Scalar<int>("SELECT COUNT(*) FROM sync_fact");

    public bool HasFact(string kind, string a, string b = "") =>
        Scalar<int>("SELECT COUNT(*) FROM sync_fact WHERE kind=@p0 AND a=@p1 AND b=@p2", kind, a, b) > 0;

    public void SaveFacts(IReadOnlyCollection<SyncFact> facts)
    {
        if (facts.Count == 0) return;
        InTransaction(() =>
        {
            foreach (var f in facts)
                Exec("""
                    INSERT INTO sync_fact(kind, a, b, value, stamp, hint, applied) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6)
                    ON CONFLICT(kind, a, b) DO UPDATE SET value=excluded.value, stamp=excluded.stamp, hint=excluded.hint, applied=excluded.applied
                    """, f.Kind, f.A, f.B, f.Value, f.Stamp, f.Hint, f.Applied);
        });
    }

    /// <summary>
    /// New rows for these fonts start with nothing set, which is not the user un-setting it: what is shared about the
    /// fonts is marked as still to be given to them.
    /// </summary>
    private void ForgetApplied(IEnumerable<string> fingerprints)
    {
        string kinds = string.Join(",", FaceFactKinds.Select(k => $"'{k}'"));
        foreach (string print in fingerprints.Where(p => p.Length > 0).Distinct())
            Exec($"UPDATE sync_fact SET applied=0 WHERE a=@p0 AND applied=1 AND kind IN ({kinds})", print);
    }

    /// <summary>
    /// Notes that the font with one content became the font with another: corrected, put back, or replaced by its
    /// converted twin. Changes another computer made to the old one meanwhile then follow it to the new one.
    /// </summary>
    private void RecordSuccessor(string from, string to)
    {
        if (from.Length == 0 || to.Length == 0 || from == to) return;
        string stamp = NextStamp();
        SaveFacts(new[]
        {
            new SyncFact("succ", from, "", to, stamp, Applied: true),
            // Going back the other way (the original put back) ends the earlier step.
            new SyncFact("succ", to, "", null, stamp, Applied: true),
        }.Where(f => f.Value is not null || HasFact("succ", f.A)).ToList());
        // The rows keep everything the user set; facts left from when the font last had this content are out of date.
        string kinds = string.Join(",", FaceFactKinds.Select(k => $"'{k}'"));
        Exec($"UPDATE sync_fact SET applied=1 WHERE a=@p0 AND kind IN ({kinds})", to);
    }

    // ---- what the catalogue holds, read for comparing with the facts ---------

    public sealed record SyncFace(long Id, long FileId, int FaceIndex, long LibraryId, string Fingerprint, StorageKind Storage, bool Favorite,
        string Comment, string PostScriptName, string Family, string Style, string Path, ActivationMode Activation);

    public List<SyncFace> GetSyncFaces() => Query("""
        SELECT f.id, f.file_id, f.face_index, f.library_id, f.fingerprint, ff.storage, f.favorite, f.comment, f.ps_name, f.family, f.style, ff.path, ff.activation
        FROM face f JOIN font_file ff ON ff.id=f.file_id WHERE f.fingerprint<>'' ORDER BY f.id
        """, r => new SyncFace(r.GetInt64(0), r.GetInt64(1), r.GetInt32(2), r.GetInt64(3), r.GetString(4), Enum.Parse<StorageKind>(r.GetString(5)),
            r.GetBoolean(6), r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11), (ActivationMode)r.GetInt32(12)));

    public List<(long SetId, long FaceId)> GetSetFaces() => Query("SELECT set_id, face_id FROM set_face", r => (r.GetInt64(0), r.GetInt64(1)));

    public List<(long FaceId, string Tag)> GetFaceTags() =>
        Query("SELECT ft.face_id, t.name FROM face_tag ft JOIN tag t ON t.id=ft.tag_id", r => (r.GetInt64(0), r.GetString(1)));

    public List<(long LibraryId, long FaceId)> GetLibraryLinks() => Query("SELECT library_id, face_id FROM library_link", r => (r.GetInt64(0), r.GetInt64(1)));

    public Dictionary<string, string> GetClassFixes() =>
        Query("SELECT fingerprint, classification FROM class_fix", r => (r.GetString(0), r.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>Sets or (with null) forgets the classification remembered for a font's content, and gives it to the rows holding that font.</summary>
    public void SetClassFix(string fingerprint, string? classification) => InTransaction(() =>
    {
        if (classification is null) { Exec("DELETE FROM class_fix WHERE fingerprint=@p0", fingerprint); return; }
        Exec("INSERT OR REPLACE INTO class_fix(fingerprint, classification) VALUES(@p0,@p1)", fingerprint, classification);
        Exec("UPDATE face SET classification=@p1 WHERE fingerprint=@p0", fingerprint, classification);
    });

    public List<(long FileId, string OriginalPath, string BackupPath, string Prints)> GetOriginals() =>
        Query("SELECT file_id, original_path, backup_path, original_fingerprints FROM file_original",
            r => (r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3)));

    public void RemoveAlias(long faceId, string psName, string family, string gdiFamily, string style) =>
        Exec("DELETE FROM face_alias WHERE face_id=@p0 AND ps_name=@p1 AND family=@p2 AND gdi_family=@p3 AND style=@p4", faceId, psName, family, gdiFamily, style);

    public void UpdateSet(long id, long? parentId, string name, string? appPath) =>
        Exec("UPDATE font_set SET parent_id=@p1, name=@p2, app_path=@p3 WHERE id=@p0", id, parentId, name, appPath);

    // ---- the font folder, as last scanned ------------------------------------

    public sealed record FolderRecord(long Id, string Path, string? Companion, long Size, string Modified, bool Missing, StorageKind Storage, ActivationMode Activation);

    /// <summary>The user's own font files (copied in, or added where they are), for checking against the font folder.</summary>
    public List<FolderRecord> GetManagedFiles() => Query(
        "SELECT id, path, companion_path, size, modified, missing, storage, activation FROM font_file WHERE storage IN ('Vault','InPlace')",
        r => new FolderRecord(r.GetInt64(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetInt64(3), r.GetString(4), r.GetBoolean(5),
            Enum.Parse<StorageKind>(r.GetString(6)), (ActivationMode)r.GetInt32(7)));

    /// <summary>Records a file's size and time after it was found unchanged in content.</summary>
    public void TouchFile(long fileId, long size, string modified) =>
        Exec("UPDATE font_file SET size=@p1, modified=@p2, missing=0 WHERE id=@p0", fileId, size, modified);

    public Dictionary<string, FolderFile> GetFolderFiles() =>
        Query("SELECT path, size, modified, prints, names FROM folder_file", r => new FolderFile(r.GetString(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4)))
            .ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);

    public void SaveFolderFiles(IReadOnlyCollection<FolderFile> files, IReadOnlyCollection<string> gone)
    {
        if (files.Count + gone.Count == 0) return;
        InTransaction(() =>
        {
            foreach (string path in gone) Exec("DELETE FROM folder_file WHERE path=@p0", path);
            foreach (var f in files)
                Exec("INSERT OR REPLACE INTO folder_file(path, size, modified, prints, names) VALUES(@p0,@p1,@p2,@p3,@p4)", f.Path, f.Size, f.Modified, f.Prints, f.Names);
        });
    }

    public void ClearFolderFiles() => Exec("DELETE FROM folder_file");

    /// <summary>
    /// Leaves a copied or restored catalogue as its own participant: it gets a new id when next shared, and sharing is
    /// off until its owner turns it on for the font folder it now has.
    /// </summary>
    public void ResetSharing()
    {
        foreach (string key in new[] { DeviceIdSetting, DeviceHostSetting, "sync.enabled", "sync.peers", "sync.asked", "sync.carryActive" }) RemoveSetting(key);
        ClearFolderFiles();
        _deviceId = null;
    }
}
