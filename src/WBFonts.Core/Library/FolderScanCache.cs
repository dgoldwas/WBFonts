using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WBFonts.Core.Fonts;
using WBFonts.Core.Sharing;

namespace WBFonts.Core.Library;

/// <summary>
/// What Search folder for fonts read from each font file under a folder, so searching the same folder again reads only
/// the files that are new or changed since (by size and last-modified time). It lives in the searched folder itself, in
/// <c>.wbfonts\folder-search.cache</c>, with paths relative to that folder, so it belongs to the folder rather than to
/// a library database: any library, or another computer that has the same folder in step, uses it too. When that folder
/// can't be written to, it's kept in WBFonts' data folder instead.
/// </summary>
public sealed class FolderScanCache
{
    public const string FileName = "folder-search.cache";
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        IgnoreReadOnlyProperties = true,
        IncludeFields = true,
    };

    private sealed class Entry
    {
        public long Size { get; set; }
        public long Modified { get; set; }
        /// <summary>Null when the file couldn't be read as a font.</summary>
        public List<FontFaceInfo>? Faces { get; set; }
    }

    private sealed class Stored
    {
        public int Version { get; set; }
        public Dictionary<string, Entry> Files { get; set; } = new();
    }

    private readonly Dictionary<string, Entry> _old;
    private readonly ConcurrentDictionary<string, Entry> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _fallbackPath;
    private int _read;

    public string Root { get; }
    /// <summary>How many files came from the cache in this search rather than being read.</summary>
    public int Reused => _seen.Count - _read;

    private FolderScanCache(string root, string fallbackPath, Dictionary<string, Entry> old)
    {
        Root = root;
        _fallbackPath = fallbackPath;
        _old = old;
    }

    /// <summary>Where the cache for <paramref name="root"/> is kept: inside that folder.</summary>
    public static string PathFor(string root) => Path.Combine(root, SharedLibrary.FolderName, FileName);

    /// <summary>Where it's kept instead when <paramref name="root"/> can't be written to.</summary>
    public static string FallbackPathFor(string root, string dataFolder)
    {
        string key = Path.GetFullPath(root).TrimEnd('\\').ToLowerInvariant();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        return Path.Combine(dataFolder, "Folder search", hash + ".cache");
    }

    /// <summary>Whether <paramref name="root"/> has been searched before, so searching it again is quick.</summary>
    public static bool ExistsFor(string root, string dataFolder)
    {
        try { return File.Exists(PathFor(root)) || File.Exists(FallbackPathFor(root, dataFolder)); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { return false; }
    }

    /// <summary>Opens the cache for a folder; one that is missing, damaged or from another version starts empty.</summary>
    public static FolderScanCache Load(string root, string dataFolder)
    {
        root = Path.GetFullPath(root).TrimEnd('\\');
        string fallback = FallbackPathFor(root, dataFolder);
        var old = Read(PathFor(root)) ?? Read(fallback) ?? new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        return new FolderScanCache(root, fallback, old);
    }

    private static Dictionary<string, Entry>? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var file = File.OpenRead(path);
            using var zip = new GZipStream(file, CompressionMode.Decompress);
            var stored = JsonSerializer.Deserialize<Stored>(zip, Json);
            return stored is { Version: FormatVersion } ? new Dictionary<string, Entry>(stored.Files, StringComparer.OrdinalIgnoreCase) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The font files under the folder with their sizes and times, leaving out anything under <paramref name="skip"/>.</summary>
    public List<FileInfo> CollectFontFiles(string? skip = null)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        return new DirectoryInfo(Root).EnumerateFiles("*", options)
            .Where(f => FontReader.HasFontExtension(f.FullName) && (skip is null || !LibraryService.IsInside(f.FullName, skip)))
            .ToList();
    }

    /// <summary>
    /// The faces read from <paramref name="file"/> last time, when it hasn't changed since. <paramref name="faces"/> is null
    /// for a file that couldn't be read then either.
    /// </summary>
    public bool TryGet(FileInfo file, out IReadOnlyList<FontFaceInfo>? faces)
    {
        faces = null;
        string key = Relative(file.FullName);
        if (!_old.TryGetValue(key, out var entry) || entry.Size != file.Length || entry.Modified != file.LastWriteTimeUtc.Ticks) return false;
        // A PostScript font reads its .pfm beside it; one added or removed since means reading it again.
        if (entry.Faces is { Count: > 0 } && entry.Faces[0].Format == FontFormat.PostScriptType1
            && (entry.Faces[0].CompanionPath is not { } companion || !File.Exists(Absolute(companion))))
            return false;
        _seen[key] = entry;
        faces = entry.Faces?.Select(f => f with
        {
            FilePath = file.FullName,
            CompanionPath = f.CompanionPath is { } c ? Absolute(c) : null,
        }).ToList();
        return true;
    }

    /// <summary>Remembers what was read from <paramref name="file"/>; null faces for a file that couldn't be read.</summary>
    public void Put(FileInfo file, IReadOnlyList<FontFaceInfo>? faces)
    {
        Interlocked.Increment(ref _read);
        _seen[Relative(file.FullName)] = new Entry
        {
            Size = file.Length,
            Modified = file.LastWriteTimeUtc.Ticks,
            // Unicode coverage isn't needed to list a font and is most of its size; adding the font reads it again.
            Faces = faces?.Select(f => f with
            {
                FilePath = Relative(f.FilePath),
                CompanionPath = f.CompanionPath is { } c ? Relative(c) : null,
                UnicodeRanges = Array.Empty<(int, int)>(),
            }).ToList(),
        };
    }

    /// <summary>
    /// Writes the cache back when anything changed. After a complete search it holds just the files found, so deleted
    /// files drop out; after a stopped one, what wasn't reached this time is kept for next time.
    /// </summary>
    public void Save(bool complete)
    {
        var files = new Dictionary<string, Entry>(_seen, StringComparer.OrdinalIgnoreCase);
        if (!complete)
            foreach (var (key, entry) in _old) files.TryAdd(key, entry);
        if (_read == 0 && files.Count == _old.Count) return; // nothing new, changed or gone

        var stored = new Stored { Version = FormatVersion, Files = files };
        string primary = PathFor(Root);
        if (Write(primary, stored, hideFolder: true))
        {
            try { if (File.Exists(_fallbackPath)) File.Delete(_fallbackPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        else Write(_fallbackPath, stored, hideFolder: false);
    }

    private static bool Write(string path, Stored stored, bool hideFolder)
    {
        string temp = path + ".tmp";
        try
        {
            string folder = Path.GetDirectoryName(path)!;
            if (!Directory.Exists(folder))
            {
                var created = Directory.CreateDirectory(folder);
                if (hideFolder) created.Attributes |= FileAttributes.Hidden;
            }
            using (var file = File.Create(temp))
            using (var zip = new GZipStream(file, CompressionLevel.Fastest))
                JsonSerializer.Serialize(zip, stored, Json);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    private string Relative(string path) => LibraryService.IsInside(path, Root) ? Path.GetRelativePath(Root, path) : path;
    private string Absolute(string path) => Path.GetFullPath(Path.Combine(Root, path));
}
