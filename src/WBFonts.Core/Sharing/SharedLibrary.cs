using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;

namespace WBFonts.Core.Sharing;

/// <summary>Another computer sharing this font folder, as its state file describes it.</summary>
public sealed record PeerInfo(string DeviceId, string Name, string AppVersion, DateTime Written, int Fonts, int Sets, string? Problem = null);

/// <summary>Asked before another computer's removals are carried out here, when there are many.</summary>
public sealed record RemovalNotice(int Fonts, int Libraries, IReadOnlyList<string> From);

/// <summary>What one pass of <see cref="SharedLibrary.Sync"/> did.</summary>
public sealed record SyncReport
{
    /// <summary>Why nothing was done, or null when the pass ran.</summary>
    public string? Skipped { get; init; }
    /// <summary>The mirroring tool is at work in the font folder; the pass waits for it to finish.</summary>
    public bool Deferred { get; init; }
    public int Moved { get; init; }       // files found at a new place in the font folder
    public int Missing { get; init; }     // files newly gone from the font folder
    public int Adopted { get; init; }     // font files added because the shared library holds them
    public int Removed { get; init; }     // fonts taken out because another computer removed them
    public int Applied { get; init; }     // other changes from other computers carried out here
    public int Recorded { get; init; }    // changes made here, written down for the other computers
    public int Waiting { get; init; }     // fonts in the shared library whose files are not on this PC yet
    public int NewFiles { get; init; }    // font files in the font folder that no library holds
    public bool RemovalsHeld { get; init; }
    public bool StateWritten { get; init; }
    public IReadOnlyList<string> HeardFrom { get; init; } = Array.Empty<string>();
    public IReadOnlyList<PeerInfo> Peers { get; init; } = Array.Empty<PeerInfo>();

    public bool Ran => Skipped is null;
    /// <summary>The catalogue now shows something different, so lists on screen are out of date.</summary>
    public bool CatalogueChanged => Moved + Missing + Adopted + Removed + Applied > 0;

    public string Describe()
    {
        if (Skipped is not null) return Skipped;
        var parts = new List<string>();
        void Add(int n, string one, string many) { if (n > 0) parts.Add(n == 1 ? one : string.Format(CultureInfo.CurrentCulture, many, n)); }
        Add(Adopted, "1 font file added", "{0:N0} font files added");
        Add(Removed, "1 font removed", "{0:N0} fonts removed");
        Add(Applied, "1 other change applied", "{0:N0} other changes applied");
        Add(Moved, "1 file found where it moved to", "{0:N0} files found where they moved to");
        Add(Missing, "1 file missing", "{0:N0} files missing");
        string from = HeardFrom.Count > 0 ? " from " + string.Join(", ", HeardFrom) : "";
        string text = parts.Count > 0 ? "Shared library updated" + from + ": " + string.Join(", ", parts) + "."
            : Recorded > 0 ? "Shared library: your changes are ready for the other computers." : "Shared library is up to date.";
        if (Waiting > 0) text += string.Format(CultureInfo.CurrentCulture, " {0:N0} font(s) are waiting for their files to arrive.", Waiting);
        if (RemovalsHeld) text += " Removals from another computer are on hold.";
        return text;
    }
}

/// <summary>
/// Shares a library between computers through the font folder, which some other tool (FreeFileSync, a NAS client,
/// Dropbox) keeps the same on each of them. WBFonts never copies anything between computers itself.
///
/// Each computer keeps its own catalogue and writes one state file into the font folder's <c>.wbfonts</c> folder: every
/// fact it knows about the library (which fonts are in which library, sets, tags, favourites, notes, removals), each
/// with a stamp. A computer only ever writes its own file, so the mirroring tool never meets a conflict. On reading
/// another computer's file the newest stamp wins, fact by fact, and the catalogue is brought into line.
///
/// Fonts are known by their content, not their path, so the font folder may sit anywhere on each computer and files
/// may be moved around inside it. A file that goes missing is never taken as a decision to remove the font: only
/// removing it in WBFonts is. Merging never deletes or moves a font file; the computer where the user acted does
/// that, and the mirror carries it.
/// </summary>
public sealed class SharedLibrary(Database db, LibraryService library, ActivationService activation, string appVersion = "")
{
    public const string EnabledSetting = "sync.enabled", PeersSetting = "sync.peers", AskedSetting = "sync.asked", CarrySetting = "sync.carryActive";
    public const string FolderName = ".wbfonts", Extension = ".wbstate";
    public const int Format = 1;

    private readonly object _gate = new();
    private readonly Dictionary<string, (long Size, DateTime Modified)> _read = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<(string, string, string), SyncFact> _facts = new();
    private readonly Dictionary<(string, string, string), SyncFact> _dirty = new();
    private List<FolderFile> _loose = new();
    private bool _scanned, _holdRemovals;
    private volatile RemovalNotice? _approved; // a yes given after the pass that asked; the next pass carries the removals out
    private IProgress<ImportProgress>? _progress;
    private Counters _c = new();

    private sealed class Counters
    {
        public int Moved, Missing, Adopted, Removed, Applied, Recorded, Waiting;
        public readonly List<string> Heard = new();
    }

    /// <summary>Whether this library is shared through its font folder.</summary>
    public bool Enabled
    {
        get => db.GetSetting(EnabledSetting) == "true";
        set { if (value) db.SetSetting(EnabledSetting, "true"); else db.RemoveSetting(EnabledSetting); }
    }

    public string StateFolder => Path.Combine(library.VaultRoot, FolderName);
    public string StateFile => Path.Combine(StateFolder, db.DeviceId + Extension);
    public string DeviceName => Environment.MachineName;

    /// <summary>
    /// Asked before carrying out removals another computer made, when there are at least <see cref="AskAboveRemovals"/>
    /// fonts or a whole library. Returning false leaves them until that computer's state changes again, or until
    /// <see cref="ApproveRemovals"/>. Not set: they are carried out. It is called during a pass, which waits for the answer, so
    /// it must answer at once: to ask a person, return false and call <see cref="ApproveRemovals"/> if they say yes.
    /// </summary>
    public Func<RemovalNotice, bool>? ConfirmRemoval { get; set; }
    public int AskAboveRemovals { get; set; } = 20;

    /// <summary>
    /// Says yes, after the pass that asked, to removals <see cref="ConfirmRemoval"/> was told about: the next pass carries them
    /// out without asking again, unless by then there are more than <paramref name="notice"/> said. Safe to call from any thread
    /// and never waits for a pass under way.
    /// </summary>
    public void ApproveRemovals(RemovalNotice notice) => _approved = notice;

    /// <summary>Font files in the font folder that no library holds and nobody has decided about, as of the last pass.</summary>
    public IReadOnlyList<string> NewFiles { get; private set; } = Array.Empty<string>();

    /// <summary>The other computers heard from so far, newest first.</summary>
    public IReadOnlyList<PeerInfo> Peers
    {
        get
        {
            try { return (JsonSerializer.Deserialize<List<PeerInfo>>(db.GetSetting(PeersSetting) ?? "[]") ?? new()).OrderByDescending(p => p.Written).ToList(); }
            catch (JsonException) { return Array.Empty<PeerInfo>(); }
        }
    }

    /// <summary>The computers that have left a state file in a font folder, other than this one. Reads nothing into the catalogue.</summary>
    public IReadOnlyList<PeerInfo> ComputersIn(string fontFolder)
    {
        var found = new List<PeerInfo>();
        string folder = Path.Combine(fontFolder, FolderName);
        if (!Directory.Exists(folder)) return found;
        foreach (string file in Directory.EnumerateFiles(folder, "*" + Extension))
        {
            if (Path.GetFileNameWithoutExtension(file).Equals(db.DeviceId, StringComparison.OrdinalIgnoreCase)) continue;
            try { found.Add(ReadState(file, factsToo: false).Info); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException) { }
        }
        return found.OrderByDescending(p => p.Written).ToList();
    }

    // =====================================================================================================
    // One pass

    /// <summary>
    /// Brings the catalogue, the font folder and the other computers' state into line, then writes this computer's state
    /// if anything changed here. With <paramref name="scan"/> false the font folder is not walked again (enough after a
    /// change made in WBFonts itself).
    /// </summary>
    public SyncReport Sync(bool scan = true, IProgress<ImportProgress>? progress = null, CancellationToken cancel = default)
    {
        if (!Enabled) return new SyncReport { Skipped = "This library isn't shared." };
        lock (_gate)
        {
            string root = library.VaultRoot;
            if (!Directory.Exists(root)) return new SyncReport { Skipped = "The font folder isn't available, so nothing was changed.", Peers = Peers };
            if (MirrorIsRunning(root)) return new SyncReport { Skipped = "The font folder is being synced by another program; waiting for it to finish.", Deferred = true, Peers = Peers };

            _c = new Counters();
            _progress = progress;
            bool folderUsable = true;
            if (scan || !_scanned) folderUsable = Scan(root, progress, cancel);
            if (!folderUsable) return new SyncReport { Skipped = "The font folder is empty though the library has fonts in it, so nothing was changed.", Peers = Peers };

            // A catalogue that has never been shared takes in what the others say first, so its untouched defaults
            // (a library still called "My Fonts") don't count as newer than their choices.
            bool firstTime = db.FactCount() == 0;
            if (!firstTime) Reconcile();
            if (MergePeers() || firstTime)
            {
                _c.Waiting = 0;
                Reconcile();
            }
            bool wrote = false;
            if (_c.Recorded > 0 || !File.Exists(StateFile)) wrote = WriteState();
            db.SaveClock();
            _progress = null;

            return new SyncReport
            {
                Moved = _c.Moved, Missing = _c.Missing, Adopted = _c.Adopted, Removed = _c.Removed, Applied = _c.Applied,
                Recorded = _c.Recorded, Waiting = _c.Waiting, NewFiles = NewFiles.Count, RemovalsHeld = _holdRemovals, StateWritten = wrote,
                HeardFrom = _c.Heard.Distinct().ToList(), Peers = Peers,
            };
        }
    }

    /// <summary>FreeFileSync keeps a lock file in each folder while it works; reading a half-synced folder would only confuse.</summary>
    private static bool MirrorIsRunning(string root)
    {
        try
        {
            foreach (string f in Directory.EnumerateFiles(root, "*.ffs_lock"))
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) < TimeSpan.FromMinutes(2)) return true; // it refreshes the lock while alive; an old one was abandoned
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // =====================================================================================================
    // The font folder

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        FolderName, "#recycle", "$RECYCLE.BIN", "System Volume Information", "@eaDir", ".stfolder", ".stversions", ".dropbox.cache", ".git", ".sync",
    };

    /// <summary>Every font file in the font folder that could belong to the library: not the Deleted folder, recycle bins or sync tools' own folders.</summary>
    internal static IEnumerable<FileInfo> FontFilesIn(string root)
    {
        string deleted = Path.Combine(root, LibraryService.DeletedFolderName);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            List<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo d)
                {
                    if (SkippedFolders.Contains(d.Name) || d.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (d.FullName.Equals(deleted, StringComparison.OrdinalIgnoreCase)) continue;
                    pending.Push(d.FullName);
                }
                else if (entry is FileInfo f && FontReader.HasFontExtension(f.Name) && !f.Name.StartsWith('~')) yield return f;
            }
        }
    }

    private static string Time(DateTime utc) => utc.ToString("o", CultureInfo.InvariantCulture);
    private static string ContentKey(IEnumerable<string> fingerprints) => string.Join("+", fingerprints);

    /// <summary>
    /// Checks the catalogue against the font folder: a catalogued file that moved is followed, and one that is gone (or
    /// whose path now holds a different font) is marked missing. Files the catalogue doesn't know are read once and remembered.
    /// Returns false when the folder is empty although the library has fonts in it (a drive or sync fault, not a decision).
    /// </summary>
    private bool Scan(string root, IProgress<ImportProgress>? progress, CancellationToken cancel)
    {
        var disk = new Dictionary<string, (long Size, string Modified)>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in FontFilesIn(root)) disk[f.FullName] = (f.Length, Time(f.LastWriteTimeUtc));
        var managed = db.GetManagedFiles().Where(f => library.IsInFontFolder(f.Path)).ToList();
        if (disk.Count == 0 && managed.Count > 0) return false;

        // A catalogued file is displaced when its path is gone, or holds a different font now (another computer rewrote
        // it and the mirror brought that). Either way the font the catalogue means is no longer there.
        var displaced = new List<Database.FolderRecord>();
        var catalogued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in managed)
        {
            string path = Path.GetFullPath(m.Path); // the catalogue may spell it another way (forward slashes, "..")
            if (!disk.TryGetValue(path, out var d)) { displaced.Add(m); continue; }
            if (d.Size == m.Size && d.Modified == m.Modified)
            {
                catalogued.Add(path);
                if (m.Missing) db.SetFileMissing(m.Id, false);
                continue;
            }
            try
            {
                var now = FontReader.ReadFile(path);
                if (ContentKey(now.Select(f => f.Fingerprint)) == ContentKey(db.GetFacesByFile(m.Id).Select(f => f.Fingerprint)))
                {
                    db.TouchFile(m.Id, d.Size, d.Modified); // touched, or copied again: the same font
                    catalogued.Add(path);
                }
                else displaced.Add(m); // and what the path holds now is read below like any file the catalogue doesn't know
            }
            catch (FontParseException) { catalogued.Add(path); } // half-written just now, perhaps: look again next time
        }

        // Files the catalogue doesn't know: read each once, and again only when its size or time changes.
        var cache = db.GetFolderFiles();
        var loosePaths = disk.Keys.Where(p => !catalogued.Contains(p)).ToList();
        var fresh = new List<FolderFile>();
        var loose = new List<FolderFile>();
        int done = 0, toRead = loosePaths.Count(p => !(cache.TryGetValue(p, out var c) && c.Size == disk[p].Size && c.Modified == disk[p].Modified));
        foreach (string path in loosePaths)
        {
            cancel.ThrowIfCancellationRequested();
            var (size, modified) = disk[path];
            if (cache.TryGetValue(path, out var known) && known.Size == size && known.Modified == modified) { if (!known.Unreadable) loose.Add(known); continue; }
            progress?.Report(new ImportProgress(done++, toRead, path));
            FolderFile record;
            try
            {
                var faces = FontReader.ReadFile(path);
                record = new FolderFile(path, size, modified, ContentKey(faces.Select(f => f.Fingerprint)),
                    string.Join("; ", faces.Take(3).Select(f => $"{f.Family} {f.Style}".Trim())));
            }
            catch (FontParseException ex)
            {
                if (ex.Message.StartsWith("File could not be read", StringComparison.Ordinal)) continue; // in use just now; look again next time
                record = new FolderFile(path, size, modified, "", "");
            }
            fresh.Add(record);
            if (!record.Unreadable) loose.Add(record);
            if (fresh.Count >= 500) { db.SaveFolderFiles(fresh, Array.Empty<string>()); fresh.Clear(); }
        }
        var looseSet = new HashSet<string>(loosePaths, StringComparer.OrdinalIgnoreCase);
        db.SaveFolderFiles(fresh, cache.Keys.Where(p => !looseSet.Contains(p)).ToList());
        if (toRead > 0) progress?.Report(new ImportProgress(toRead, toRead, ""));

        // A catalogued file that is gone, with the very same font now at another path: it moved.
        var byContent = new Dictionary<string, FolderFile>(StringComparer.Ordinal);
        foreach (var f in loose) byContent.TryAdd(f.Prints, f);
        foreach (var g in displaced)
        {
            var faces = db.GetFacesByFile(g.Id);
            string key = ContentKey(faces.Select(f => f.Fingerprint));
            // Not a file that some other displaced row still claims as its path.
            var found = faces.Count > 0 && byContent.TryGetValue(key, out var hit) && db.FindFileId(hit.Path) is null ? hit : null;
            if (found is not null)
            {
                byContent.Remove(key);
                Follow(g, faces, found.Path);
                loose.Remove(found);
                _c.Moved++;
            }
            // Missing, and nothing more: only the user removing a font removes it, here or on another computer.
            else if (!g.Missing) { db.SetFileMissing(g.Id, true); _c.Missing++; }
        }

        _loose = loose;
        _scanned = true;
        return true;
    }

    /// <summary>Points a catalogued file at where it now is, keeping it active if it was.</summary>
    private void Follow(Database.FolderRecord file, IReadOnlyList<FaceRow> faces, string newPath)
    {
        string? companion = null;
        if (file.Companion is not null)
        {
            string beside = Path.ChangeExtension(newPath, Path.GetExtension(file.Companion));
            companion = File.Exists(beside) ? beside : null;
        }
        WhileSwitchedOff(file, faces, () => db.RelinkFile(file.Id, newPath, companion, file.Storage));
    }

    private void WhileSwitchedOff(Database.FolderRecord file, IReadOnlyList<FaceRow> faces, Action change)
    {
        var ids = faces.Select(f => f.Id).ToList();
        bool wasActive = file.Activation is ActivationMode.Temporary or ActivationMode.Permanent;
        if (wasActive) activation.Deactivate(ids);
        try { change(); }
        finally { if (wasActive) activation.Activate(ids, file.Activation); }
    }

    /// <summary>Whether no catalogued font claims a path. A font gone missing keeps its row, and with it the path it was last at.</summary>
    private static bool PathFree(Database db, string path) => db.FindFileId(path) is null;

    // =====================================================================================================
    // State files

    private sealed record PeerState(PeerInfo Info, List<SyncFact> Facts);

    private static PeerState ReadState(string file, bool factsToo = true)
    {
        using var stream = new GZipStream(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        int format = root.GetProperty("format").GetInt32();
        string S(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        int N(string name) => root.TryGetProperty(name, out var v) && v.TryGetInt32(out int n) ? n : 0;
        DateTime.TryParse(S("written"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var written);
        var info = new PeerInfo(S("device"), S("name"), S("app"), written, N("fonts"), N("sets"),
            format > Format ? "It was written by a newer WBFonts. Update WBFonts on this PC to share with it." : null);
        if (info.DeviceId.Length == 0) throw new InvalidDataException("The state file names no computer.");
        var facts = new List<SyncFact>();
        if (factsToo && format <= Format && root.TryGetProperty("facts", out var list))
            foreach (var row in list.EnumerateArray())
            {
                if (row.GetArrayLength() < 5) continue;
                string kind = row[0].GetString() ?? "", stamp = row[4].GetString() ?? "";
                if (kind.Length == 0 || stamp.Length < 17) continue;
                facts.Add(new SyncFact(kind, row[1].GetString() ?? "", row[2].GetString() ?? "",
                    row[3].ValueKind == JsonValueKind.Null ? null : row[3].GetString(), stamp, row.GetArrayLength() > 5 ? row[5].GetString() ?? "" : ""));
            }
        return new PeerState(info, facts);
    }

    /// <summary>Writes everything this catalogue knows to its state file. Written beside it first, then swapped in, so a reader never sees half a file.</summary>
    private bool WriteState()
    {
        try
        {
            Directory.CreateDirectory(StateFolder);
            string readMe = Path.Combine(StateFolder, "READ ME.txt");
            if (!File.Exists(readMe))
                File.WriteAllText(readMe,
                    "WBFonts keeps here what each of your computers knows about this font library: which fonts are in it,\r\n" +
                    "your sets, tags, favorites and notes. There is one file for each computer. Keep this folder in step\r\n" +
                    "between your computers along with the fonts; WBFonts on each one reads the others' files.\r\n" +
                    "Deleting a file makes that computer write it again. Nothing here is a font.\r\n");
            var facts = db.GetFacts();
            string temp = StateFile + ".tmp";
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new GZipStream(file, CompressionLevel.Optimal))
            using (var json = new Utf8JsonWriter(zip))
            {
                json.WriteStartObject();
                json.WriteNumber("format", Format);
                json.WriteString("device", db.DeviceId);
                json.WriteString("name", DeviceName);
                json.WriteString("app", appVersion);
                json.WriteString("written", Time(DateTime.UtcNow));
                json.WriteNumber("fonts", facts.Count(f => f.Kind == "font" && f.Value is not null));
                json.WriteNumber("sets", facts.Count(f => f.Kind == "set" && f.Value is not null));
                json.WriteStartArray("facts");
                foreach (var f in facts.OrderBy(f => f.Kind, StringComparer.Ordinal).ThenBy(f => f.A, StringComparer.Ordinal).ThenBy(f => f.B, StringComparer.Ordinal))
                {
                    json.WriteStartArray();
                    json.WriteStringValue(f.Kind); json.WriteStringValue(f.A); json.WriteStringValue(f.B);
                    if (f.Value is null) json.WriteNullValue(); else json.WriteStringValue(f.Value);
                    json.WriteStringValue(f.Stamp);
                    if (f.Hint.Length > 0) json.WriteStringValue(f.Hint);
                    json.WriteEndArray();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            File.Move(temp, StateFile, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } // written at the next pass instead
    }

    /// <summary>Takes in the other computers' state files that changed since they were last read. Returns whether anything here changed.</summary>
    private bool MergePeers()
    {
        if (!Directory.Exists(StateFolder)) return false;
        var facts = db.GetFacts().ToDictionary(f => f.Key);
        var changed = new List<SyncFact>();
        var peers = Peers.ToDictionary(p => p.DeviceId);
        bool peersChanged = false;
        foreach (string file in Directory.EnumerateFiles(StateFolder, "*" + Extension))
        {
            if (Path.GetFileNameWithoutExtension(file).Equals(db.DeviceId, StringComparison.OrdinalIgnoreCase)) continue;
            var info = new FileInfo(file);
            var seen = (info.Length, info.LastWriteTimeUtc);
            if (_read.TryGetValue(file, out var last) && last == seen) continue;
            PeerState state;
            try { state = ReadState(file); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException)
            {
                continue; // still being copied, or damaged: read it when it changes
            }
            _read[file] = seen;
            if (state.Info.DeviceId == db.DeviceId) continue;
            if (!peers.TryGetValue(state.Info.DeviceId, out var had) || had != state.Info) { peers[state.Info.DeviceId] = state.Info; peersChanged = true; }
            int taken = 0;
            foreach (var theirs in state.Facts)
            {
                db.ObserveStamp(theirs.Stamp);
                if (facts.TryGetValue(theirs.Key, out var mine) && string.CompareOrdinal(theirs.Stamp, mine.Stamp) <= 0) continue;
                // Already so here: nothing to carry out. Otherwise it is still to be applied.
                var merged = theirs with { Applied = mine is { Applied: true } && mine.Value == theirs.Value };
                facts[theirs.Key] = merged;
                changed.Add(merged);
                taken++;
            }
            if (taken > 0) { _c.Heard.Add(state.Info.Name); _holdRemovals = false; }
        }
        if (peersChanged) db.SetSetting(PeersSetting, JsonSerializer.Serialize(peers.Values.ToList()));
        db.SaveFacts(changed);
        return changed.Count > 0;
    }

    /// <summary>Forgets a computer that no longer shares this library, and deletes its state file. What it contributed stays.</summary>
    public void ForgetComputer(string deviceId)
    {
        lock (_gate)
        {
            db.SetSetting(PeersSetting, JsonSerializer.Serialize(Peers.Where(p => p.DeviceId != deviceId).ToList()));
            try { File.Delete(Path.Combine(StateFolder, deviceId + Extension)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // =====================================================================================================
    // Facts against the catalogue

    private void Put(SyncFact f) { _facts[f.Key] = f; _dirty[f.Key] = f; }

    /// <summary>
    /// Settles one fact against what the catalogue holds. A fact not yet applied is carried out (<paramref name="push"/>);
    /// an applied fact the catalogue no longer matches means the user changed it here, which is written down with a new
    /// stamp; something in the catalogue with no fact yet is written down too. When the catalogue can't say either way
    /// (<paramref name="canTell"/> false: the font isn't on this PC), the fact is left for later.
    /// </summary>
    private bool Settle(string kind, string a, string b, string? inCatalogue, bool canTell, Func<string?, SyncFact, bool> push, Func<string>? hint = null,
        string? stampWhenNew = null)
    {
        _facts.TryGetValue((kind, a, b), out var fact);
        if (!canTell)
        {
            if (fact is { Applied: true }) Put(fact with { Applied = false });
            return true;
        }
        if (fact is null)
        {
            if (inCatalogue is not null) { Put(new SyncFact(kind, a, b, inCatalogue, stampWhenNew ?? db.NextStamp(), hint?.Invoke() ?? "", true)); _c.Recorded++; }
            return true;
        }
        if (fact.Value == inCatalogue)
        {
            if (!fact.Applied) Put(fact with { Applied = true });
            return true;
        }
        if (!fact.Applied)
        {
            if (!push(fact.Value, fact)) return false;
            Put(fact with { Applied = true });
            return true;
        }
        Put(new SyncFact(kind, a, b, inCatalogue, db.NextStamp(), inCatalogue is null ? fact.Hint : hint?.Invoke() ?? fact.Hint, true));
        _c.Recorded++;
        return true;
    }

    private IEnumerable<(string A, string B)> KeysOf(string kind, IEnumerable<(string A, string B)> inCatalogue) =>
        _facts.Keys.Where(k => k.Item1 == kind).Select(k => (k.Item2, k.Item3)).Concat(inCatalogue).Distinct().ToList();

    private static readonly JsonSerializerOptions QueryJson = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault };

    private void Reconcile()
    {
        _facts = db.GetFacts().ToDictionary(f => f.Key);
        _dirty.Clear();
        FollowSuccessors();
        HoldLargeRemovals(); // may ask the user, so never while the catalogue is held
        db.InTransaction(() =>
        {
            SettleLibraries();
            SettleSets();
            SettleSmartSets();
        });
        // Not one transaction: taking in a whole library reads thousands of files, and the window must stay usable meanwhile.
        SettleFonts();
        db.SaveFacts(_dirty.Values.ToList());

        // Fonts just taken in start with nothing set; the catalogue marked what is shared about them as still to apply.
        _facts = db.GetFacts().ToDictionary(f => f.Key);
        _dirty.Clear();
        db.InTransaction(SettleFontDetails);
        db.SaveFacts(_dirty.Values.ToList());
        FindNewFiles();
    }

    /// <summary>
    /// When a font became another (corrected, put back, converted), what was said about the old one after that moment was
    /// said by a computer that hadn't heard yet. It is carried over to the new one.
    /// </summary>
    private void FollowSuccessors()
    {
        var byFont = _facts.Values.Where(f => f.Kind is "fav" or "note" or "tag" or "member" or "link").ToLookup(f => f.A);
        foreach (var step in _facts.Values.Where(f => f.Kind == "succ" && f.Value is not null).OrderBy(f => f.Stamp, StringComparer.Ordinal).ToList())
            foreach (var late in byFont[step.A].Where(f => string.CompareOrdinal(f.Stamp, step.Stamp) > 0).ToList())
            {
                var key = (late.Kind, step.Value!, late.B);
                if (_facts.TryGetValue(key, out var there) && string.CompareOrdinal(there.Stamp, late.Stamp) >= 0) continue;
                Put(late with { A = step.Value!, Applied = false });
            }
    }

    // ---- libraries, sets, smart sets -----------------------------------------

    private static string LibraryValue(string name) => JsonSerializer.Serialize(new { name });

    /// <summary>The name every catalogue gives its first library.</summary>
    public const string DefaultLibraryName = "My Fonts";

    private void SettleLibraries()
    {
        var local = db.GetLibraries().Where(l => l.Kind == LibraryKind.Local).ToDictionary(l => l.Uid);
        foreach (var (uid, _) in KeysOf("lib", local.Keys.Select(u => (u, ""))))
        {
            local.TryGetValue(uid, out var lib);
            Settle("lib", uid, "", lib is null ? null : LibraryValue(lib.Name), true, (value, _) =>
            {
                if (value is null)
                {
                    if (lib is null) return true;
                    if (_holdRemovals) return false;
                    var faces = db.GetFaces(new FaceQuery { LibraryId = lib.Id });
                    activation.Deactivate(faces.Select(f => f.Id).ToList());
                    db.DeleteLibrary(lib.Id); // the catalogue only; the computer that deleted the library dealt with the files
                    _c.Removed += faces.Count;
                    _c.Applied++;
                    return true;
                }
                string name = JsonDocument.Parse(value).RootElement.GetProperty("name").GetString() ?? "";
                if (name.Length == 0) return true;
                if (lib is null) db.CreateLibrary(name, LibraryKind.Local, uid); else db.RenameLibrary(lib.Id, name);
                _c.Applied++;
                return true;
            },
            // The first library still under the name it was made with is nobody's choice: any name chosen anywhere outranks it.
            stampWhenNew: uid == Database.MainLibraryUid && lib?.Name == DefaultLibraryName ? Database.FormatStamp(1, db.DeviceId) : null);
        }
    }

    private sealed record SetValue(string lib, string? parent, string name, string? app);

    private void SettleSets()
    {
        // A set can only be made once the set it sits in exists, so go round until nothing more can be done.
        for (int round = 0; round < 12; round++)
        {
            var libraries = db.GetLibraries().Where(l => l.Kind == LibraryKind.Local).ToList();
            var libraryUid = libraries.ToDictionary(l => l.Id, l => l.Uid);
            var libraryId = libraries.ToDictionary(l => l.Uid, l => l.Id);
            var sets = db.GetSets().Where(s => libraryUid.ContainsKey(s.LibraryId)).ToList();
            var byUid = sets.ToDictionary(s => s.Uid);
            var uidOf = sets.ToDictionary(s => s.Id, s => s.Uid);
            int stuck = 0, before = _c.Applied;
            foreach (var (uid, _) in KeysOf("set", byUid.Keys.Select(u => (u, ""))))
            {
                byUid.TryGetValue(uid, out var set);
                string? value = set is null ? null : JsonSerializer.Serialize(new SetValue(libraryUid[set.LibraryId],
                    set.ParentId is long p && uidOf.TryGetValue(p, out string? parentUid) ? parentUid : null, set.Name, set.AppPath));
                bool ok = Settle("set", uid, "", value, true, (wanted, _) =>
                {
                    if (wanted is null)
                    {
                        if (set is not null && db.GetSets().Any(s => s.Id == set.Id)) db.DeleteSet(set.Id);
                        _c.Applied++;
                        return true;
                    }
                    var v = JsonSerializer.Deserialize<SetValue>(wanted);
                    if (v is null || !libraryId.TryGetValue(v.lib, out long lib)) return false;
                    long? parent = null;
                    if (v.parent is not null)
                    {
                        if (!byUid.TryGetValue(v.parent, out var parentSet) || parentSet.LibraryId != lib) return false;
                        parent = parentSet.Id;
                    }
                    if (set is null) db.CreateSet(lib, v.name, parent, v.app, uid);
                    else if (parent != set.Id && (parent is null || !db.GetSetDescendants(set.Id).Contains(parent.Value))) db.UpdateSet(set.Id, parent, v.name, v.app);
                    else return false;
                    _c.Applied++;
                    return true;
                });
                if (!ok) stuck++;
            }
            if (stuck == 0 || _c.Applied == before) break;
        }
    }

    private void SettleSmartSets()
    {
        var libraries = db.GetLibraries();
        var sets = db.GetSets();
        var smart = db.GetSmartSets().Where(s => !s.BuiltIn).ToDictionary(s => s.Uid);
        string? ValueOf(SmartSet s)
        {
            var q = JsonSerializer.SerializeToNode(s.Query, QueryJson)!.AsObject();
            q.Remove(nameof(FaceQuery.LibraryId));
            q.Remove(nameof(FaceQuery.SetId));
            if (s.Query.LibraryId is long lib)
            {
                if (libraries.FirstOrDefault(l => l.Id == lib) is not { } l) return null;
                q["lib"] = l.Uid;
            }
            if (s.Query.SetId is long set)
            {
                if (sets.FirstOrDefault(x => x.Id == set) is not { } x) return null;
                q["set"] = x.Uid;
            }
            return new JsonObject { ["name"] = s.Name, ["q"] = q }.ToJsonString();
        }
        foreach (var (uid, _) in KeysOf("smart", smart.Keys.Select(u => (u, ""))))
        {
            smart.TryGetValue(uid, out var s);
            string? value = s is null ? null : ValueOf(s);
            if (s is not null && value is null && _facts.TryGetValue(("smart", uid, ""), out var gone) && gone is { Value: null, Applied: false })
            {
                db.DeleteSmartSet(s.Id); // deleted on another computer, along with the library or set it looked in
                Put(gone with { Applied = true });
                _c.Applied++;
                continue;
            }
            // A search that looks in a library or set this PC has lost can't be compared; leave it be.
            Settle("smart", uid, "", value, s is null || value is not null, (wanted, _) =>
            {
                if (wanted is null) { if (s is not null) db.DeleteSmartSet(s.Id); _c.Applied++; return true; }
                var node = JsonNode.Parse(wanted)!.AsObject();
                var q = node["q"]!.AsObject();
                long? lib = null, set = null;
                if (q["lib"]?.GetValue<string>() is { } libUid)
                {
                    if (libraries.FirstOrDefault(l => l.Uid == libUid) is not { } l) return false;
                    lib = l.Id;
                }
                if (q["set"]?.GetValue<string>() is { } setUid)
                {
                    if (sets.FirstOrDefault(x => x.Uid == setUid) is not { } x) return false;
                    set = x.Id;
                }
                q.Remove("lib"); q.Remove("set");
                var query = (q.Deserialize<FaceQuery>(QueryJson) ?? new FaceQuery()) with { LibraryId = lib, SetId = set };
                string name = node["name"]?.GetValue<string>() ?? "Saved search";
                if (s is null) db.AddSmartSet(name, query, false, uid); else db.UpdateSmartSet(s.Id, name, query);
                _c.Applied++;
                return true;
            });
        }
    }

    // ---- which fonts are in which library ------------------------------------

    private sealed record FontHint(string n, string ps, string s, string? p);

    private static FontHint? ReadHint(string hint)
    {
        if (hint.Length == 0) return null;
        try { return JsonSerializer.Deserialize<FontHint>(hint); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Before anything is removed because another computer removed it: when that is a lot of fonts, or a library, ask.
    /// A refusal holds every removal until that computer's state changes again, or until a later yes (<see cref="ApproveRemovals"/>).
    /// </summary>
    private void HoldLargeRemovals()
    {
        // Read once: the window clears ConfirmRemoval when it closes, which can happen while a pass is under way.
        var ask = ConfirmRemoval;
        var approved = _approved;
        if (approved is null && (_holdRemovals || ask is null)) return;
        var libraries = db.GetLibraries().Where(l => l.Kind == LibraryKind.Local).ToDictionary(l => l.Uid);
        var going = _facts.Values.Where(f => f is { Kind: "lib", Value: null, Applied: false } && libraries.ContainsKey(f.A)).ToList();
        int fonts = going.Sum(f => libraries[f.A].FaceCount);
        int emptyOnly = going.Count(f => libraries[f.A].FaceCount == 0);
        var held = db.GetSyncFaces().Where(f => f.Storage is StorageKind.Vault or StorageKind.InPlace)
            .Select(f => (f.Fingerprint, Library: libraries.Values.FirstOrDefault(l => l.Id == f.LibraryId)?.Uid ?? "")).ToHashSet();
        var removals = _facts.Values.Where(f => f is { Kind: "font", Value: null, Applied: false } && held.Contains((f.A, f.B))).ToList();
        fonts += removals.Count;
        int libraryCount = going.Count - emptyOnly;
        if (approved is not null)
        {
            _approved = null;
            if (fonts <= approved.Fonts && libraryCount <= approved.Libraries) { _holdRemovals = false; return; }
        }
        if (fonts < AskAboveRemovals && libraryCount == 0) return;
        if (ask is null) { _holdRemovals = true; return; } // more than was agreed to, and nobody to ask now: hold
        var from = removals.Concat(going).Select(f => f.Stamp.Length > 17 ? f.Stamp[17..] : "").Distinct()
            .Select(id => Peers.FirstOrDefault(p => p.DeviceId.StartsWith(id, StringComparison.Ordinal))?.Name ?? "another computer").Distinct().ToList();
        if (!ask(new RemovalNotice(fonts, libraryCount, from))) _holdRemovals = true;
    }

    private void SettleFonts()
    {
        var libraries = db.GetLibraries().Where(l => l.Kind == LibraryKind.Local).ToList();
        var libraryUid = libraries.ToDictionary(l => l.Id, l => l.Uid);
        var libraryId = libraries.ToDictionary(l => l.Uid, l => l.Id);
        var faces = db.GetSyncFaces().Where(f => f.Storage is StorageKind.Vault or StorageKind.InPlace && libraryUid.ContainsKey(f.LibraryId)).ToList();
        var held = new Dictionary<(string Print, string Library), List<Database.SyncFace>>();
        foreach (var f in faces)
        {
            var key = (f.Fingerprint, libraryUid[f.LibraryId]);
            if (!held.TryGetValue(key, out var list)) held[key] = list = new();
            list.Add(f);
        }
        var looseByPrint = new Dictionary<string, List<FolderFile>>(StringComparer.Ordinal);
        foreach (var file in _loose)
            foreach (string print in file.Fingerprints)
            {
                if (!looseByPrint.TryGetValue(print, out var list)) looseByPrint[print] = list = new();
                list.Add(file);
            }
        var carry = LoadCarry();
        string root = library.VaultRoot;

        string Hint(Database.SyncFace f) => JsonSerializer.Serialize(new FontHint($"{f.Family} {f.Style}".Trim(), f.PostScriptName, f.Storage.ToString(),
            library.IsInFontFolder(f.Path) ? Path.GetRelativePath(root, f.Path) : null));

        // Removals first: a font another computer corrected is the old one going and a new one arriving, sometimes at the same path.
        var keys = KeysOf("font", held.Keys.Select(k => (k.Print, k.Library)))
            .OrderBy(k => _facts.TryGetValue(("font", k.A, k.B), out var f) && f.Value is null ? 0 : 1).ToList();
        foreach (var (print, lib) in keys)
        {
            bool here = held.TryGetValue((print, lib), out var rows) && rows.Count > 0;
            bool ok = Settle("font", print, lib, here ? "1" : null, libraryId.ContainsKey(lib), (value, fact) =>
            {
                if (value is null)
                {
                    if (!here) return true;
                    if (_holdRemovals) return false;
                    foreach (var fileRows in rows!.GroupBy(r => r.FileId))
                    {
                        var all = db.GetFacesByFile(fileRows.Key);
                        var ids = all.Select(f => f.Id).ToList();
                        var mode = fileRows.First().Activation;
                        if (mode is ActivationMode.Temporary or ActivationMode.Permanent)
                        {
                            // If the font was replaced by another (a correction made elsewhere), that one takes over being active.
                            foreach (var face in all)
                                if (_facts.TryGetValue(("succ", face.Fingerprint, ""), out var step) && step.Value is not null) carry[step.Value] = (int)mode;
                            activation.Deactivate(ids);
                        }
                        db.RemoveFaces(ids); // the catalogue only: the file is the mirror's business
                        foreach (var face in all) held.Remove((face.Fingerprint, lib));
                        _c.Removed += all.Count;
                    }
                    return true;
                }
                if (here) return true;
                // The font's file is in the font folder already (the mirror brought it): take it into the library.
                if (looseByPrint.TryGetValue(print, out var candidates) && candidates.Count > 0)
                {
                    var hint = ReadHint(fact.Hint);
                    var free = candidates.Where(c => PathFree(db, c.Path)).ToList(); // not a path a missing font's row still holds
                    if (free.Count == 0) return false;
                    var file = free.FirstOrDefault(c => hint?.p is not null && c.Path.Equals(Path.Combine(root, hint.p), StringComparison.OrdinalIgnoreCase)) ?? free[0];
                    IReadOnlyList<FontFaceInfo> parsed;
                    try { parsed = FontReader.ReadFile(file.Path); }
                    catch (FontParseException) { return false; }
                    var storage = hint?.s == nameof(StorageKind.Vault) ? StorageKind.Vault : StorageKind.InPlace;
                    var ids = db.AddFile(libraryId[lib], parsed, storage);
                    var added = db.GetSyncFaces().Where(f => ids.Contains(f.Id)).ToList();
                    foreach (var f in added)
                    {
                        var key = (f.Fingerprint, lib);
                        if (!held.TryGetValue(key, out var list)) held[key] = list = new();
                        list.Add(f);
                        if (looseByPrint.TryGetValue(f.Fingerprint, out var others)) others.Remove(file);
                    }
                    _loose.Remove(file);
                    _c.Adopted++;
                    _progress?.Report(new ImportProgress(_c.Adopted, 0, file.Path));
                    var wanted = added.Select(f => carry.TryGetValue(f.Fingerprint, out int m) ? m : 0).Max();
                    if (wanted > 0)
                    {
                        activation.Activate(ids, (ActivationMode)wanted);
                        foreach (var f in added) carry.Remove(f.Fingerprint);
                    }
                    return true;
                }
                // Moved to this library on another computer: the same font is in a library it has since left.
                var elsewhere = faces.FirstOrDefault(f => f.Fingerprint == print && libraryUid[f.LibraryId] != lib
                    && _facts.TryGetValue(("font", print, libraryUid[f.LibraryId]), out var other) && other.Value is null);
                if (elsewhere is not null && held.ContainsKey((print, libraryUid[elsewhere.LibraryId])))
                {
                    string from = libraryUid[elsewhere.LibraryId];
                    db.MoveFacesToLibrary(new[] { elsewhere.Id }, libraryId[lib]);
                    foreach (var moved in db.GetFacesByFile(elsewhere.FileId))
                    {
                        if (held.Remove((moved.Fingerprint, from), out var list)) held[(moved.Fingerprint, lib)] = list;
                    }
                    _c.Applied++;
                    return true;
                }
                return false;
            }, here ? () => Hint(rows![0]) : null);
            // Waiting for its file. A font another computer keeps outside the font folder will never arrive, so it isn't counted.
            if (!ok && _facts.TryGetValue(("font", print, lib), out var waiting) && waiting.Value is not null && ReadHint(waiting.Hint)?.p is not null) _c.Waiting++;
        }
        SaveCarry(carry);
    }

    private Dictionary<string, int> LoadCarry()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, int>>(db.GetSetting(CarrySetting) ?? "{}") ?? new(); }
        catch (JsonException) { return new(); }
    }

    private void SaveCarry(Dictionary<string, int> carry)
    {
        string now = JsonSerializer.Serialize(carry);
        if (now != (db.GetSetting(CarrySetting) ?? "{}")) db.SetSetting(CarrySetting, now);
    }

    // ---- what is said about each font -----------------------------------------

    private const char Sep = '\u001f';
    private sealed record OriginalValue(string o, string b, string p);

    private void SettleFontDetails()
    {
        var faces = db.GetSyncFaces();
        var byPrint = faces.GroupBy(f => f.Fingerprint).ToDictionary(g => g.Key, g => g.ToList());
        var faceById = faces.ToDictionary(f => f.Id);
        var libraries = db.GetLibraries().Where(l => l.Kind == LibraryKind.Local).ToList();
        var libraryUid = libraries.ToDictionary(l => l.Id, l => l.Uid);
        var libraryId = libraries.ToDictionary(l => l.Uid, l => l.Id);
        var sets = db.GetSets().Where(s => libraryUid.ContainsKey(s.LibraryId)).ToList();
        var setUid = sets.ToDictionary(s => s.Id, s => s.Uid);
        var setByUid = sets.ToDictionary(s => s.Uid);
        List<long> Ids(string print) => byPrint.TryGetValue(print, out var rows) ? rows.Select(r => r.Id).ToList() : new();

        // Favourites and notes.
        var favourites = byPrint.Where(p => p.Value.Any(f => f.Favorite)).Select(p => (p.Key, "")).ToList();
        foreach (var (print, _) in KeysOf("fav", favourites))
            Settle("fav", print, "", byPrint.TryGetValue(print, out var rows) && rows.Any(f => f.Favorite) ? "1" : null, byPrint.ContainsKey(print), (value, _) =>
            {
                db.SetFavorite(Ids(print), value is not null);
                _c.Applied++;
                return true;
            });
        string? NoteOf(string print) => byPrint.TryGetValue(print, out var rows) ? rows.Select(f => f.Comment).FirstOrDefault(c => c.Length > 0) : null;
        foreach (var (print, _) in KeysOf("note", byPrint.Keys.Where(p => NoteOf(p) is not null).Select(p => (p, ""))))
            Settle("note", print, "", NoteOf(print), byPrint.ContainsKey(print), (value, _) =>
            {
                foreach (long id in Ids(print)) db.SetComment(id, value ?? "");
                _c.Applied++;
                return true;
            });

        // Classifications chosen by hand are kept by content already.
        var classes = db.GetClassFixes();
        foreach (var (print, _) in KeysOf("class", classes.Keys.Select(p => (p, ""))))
            Settle("class", print, "", classes.GetValueOrDefault(print), true, (value, _) =>
            {
                db.SetClassFix(print, value);
                _c.Applied++;
                return true;
            });

        // Tags.
        var tags = new Dictionary<(string, string), string>();
        foreach (var (faceId, tag) in db.GetFaceTags())
            if (faceById.TryGetValue(faceId, out var f)) tags.TryAdd((f.Fingerprint, tag.ToLowerInvariant()), tag);
        foreach (var (print, tag) in KeysOf("tag", tags.Keys))
            Settle("tag", print, tag, tags.GetValueOrDefault((print, tag)), byPrint.ContainsKey(print), (value, _) =>
            {
                if (value is null) db.RemoveTag(Ids(print), tag); else db.AddTag(Ids(print), value);
                _c.Applied++;
                return true;
            });

        // Windows, Adobe and Google fonts (or another library's) shown in a library without belonging to it.
        var links = new HashSet<(string, string)>();
        var linkedTo = new HashSet<(long Library, long Face)>();
        foreach (var (lib, faceId) in db.GetLibraryLinks())
        {
            linkedTo.Add((lib, faceId));
            if (faceById.TryGetValue(faceId, out var f) && libraryUid.TryGetValue(lib, out string? uid)) links.Add((f.Fingerprint, uid));
        }
        foreach (var (print, lib) in KeysOf("link", links))
        {
            bool canTell = libraryId.TryGetValue(lib, out long id) && byPrint.TryGetValue(print, out var rows) && rows.Any(f => f.LibraryId != id);
            Settle("link", print, lib, links.Contains((print, lib)) ? "1" : null, canTell, (value, _) =>
            {
                if (value is null) db.UnlinkFaces(Ids(print), id);
                else
                {
                    var face = byPrint[print].First(f => f.LibraryId != id);
                    db.LinkFaces(new[] { face.Id }, id);
                    linkedTo.Add((id, face.Id));
                }
                _c.Applied++;
                return true;
            });
        }

        // Set membership.
        var members = new HashSet<(string, string)>();
        foreach (var (setId, faceId) in db.GetSetFaces())
            if (faceById.TryGetValue(faceId, out var f) && setUid.TryGetValue(setId, out string? uid)) members.Add((f.Fingerprint, uid));
        foreach (var (print, set) in KeysOf("member", members))
        {
            bool canTell = setByUid.TryGetValue(set, out var target) && byPrint.ContainsKey(print);
            Settle("member", print, set, members.Contains((print, set)) ? "1" : null, canTell, (value, _) =>
            {
                if (value is null) { db.RemoveFacesFromSet(target!.Id, Ids(print)); _c.Applied++; return true; }
                // A set holds its own library's fonts, or fonts linked into that library.
                var rows = byPrint[print];
                var face = rows.FirstOrDefault(f => f.LibraryId == target!.LibraryId) ?? rows.FirstOrDefault(f => linkedTo.Contains((target!.LibraryId, f.Id)));
                if (face is null)
                {
                    face = rows[0];
                    db.LinkFaces(new[] { face.Id }, target!.LibraryId);
                    linkedTo.Add((target.LibraryId, face.Id));
                }
                db.AddFacesToSet(target!.Id, new[] { face.Id });
                _c.Applied++;
                return true;
            });
        }

        // Corrected fonts: where the original is kept, and the names the font used to have.
        var firstFace = faces.GroupBy(f => f.FileId).ToDictionary(g => g.Key, g => g.OrderBy(f => f.FaceIndex).First());
        var originals = new Dictionary<string, string>();
        var hasOriginal = new HashSet<long>();
        foreach (var o in db.GetOriginals())
        {
            hasOriginal.Add(o.FileId);
            if (firstFace.TryGetValue(o.FileId, out var f)) originals.TryAdd(f.Fingerprint, JsonSerializer.Serialize(new OriginalValue(o.OriginalPath, o.BackupPath, o.Prints)));
        }
        Database.SyncFace? CorrectedRow(string print) =>
            byPrint.TryGetValue(print, out var rows) ? rows.FirstOrDefault(f => f.Storage is StorageKind.Vault or StorageKind.InPlace && firstFace[f.FileId].Id == f.Id) : null;
        foreach (var (print, _) in KeysOf("orig", originals.Keys.Select(p => (p, ""))))
        {
            var row = CorrectedRow(print);
            Settle("orig", print, "", originals.GetValueOrDefault(print), row is not null, (value, _) =>
            {
                if (value is null) { db.DeleteOriginal(row!.FileId); _c.Applied++; return true; }
                var v = JsonSerializer.Deserialize<OriginalValue>(value);
                if (v is null) return true;
                if (!hasOriginal.Contains(row!.FileId)) db.AddOriginal(row.FileId, v.o, v.b, v.p.Split('+', StringSplitOptions.RemoveEmptyEntries));
                _c.Applied++;
                return true;
            });
        }

        var aliases = new Dictionary<(string, string), string>();
        foreach (var a in db.GetAliases())
            if (faceById.TryGetValue(a.FaceId, out var f))
                aliases.TryAdd((f.Fingerprint, string.Join(Sep, a.PostScriptName, a.Family, a.GdiFamily, a.Style)), a.FullName);
        foreach (var (print, names) in KeysOf("alias", aliases.Keys))
        {
            var parts = names.Split(Sep);
            Settle("alias", print, names, aliases.GetValueOrDefault((print, names)), byPrint.ContainsKey(print) && parts.Length == 4, (value, _) =>
            {
                foreach (long id in Ids(print))
                    if (value is null) db.RemoveAlias(id, parts[0], parts[1], parts[2], parts[3]);
                    else db.AddAlias(new FaceAlias(id, parts[0], parts[1], parts[2], parts[3], value));
                _c.Applied++;
                return true;
            });
        }
    }

    /// <summary>
    /// Font files in the font folder that are news: no library holds the font, and nobody has said anything about it
    /// (a font someone removed on purpose, or one waiting to be taken in, is not news).
    /// </summary>
    private void FindNewFiles()
    {
        var known = db.GetSyncFaces().Select(f => f.Fingerprint).ToHashSet(StringComparer.Ordinal);
        var decided = _facts.Values.Where(f => f.Kind == "font").Select(f => f.A).ToHashSet(StringComparer.Ordinal);
        NewFiles = _loose.Where(f => f.Fingerprints.Any(p => !known.Contains(p) && !decided.Contains(p))).Select(f => f.Path)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
