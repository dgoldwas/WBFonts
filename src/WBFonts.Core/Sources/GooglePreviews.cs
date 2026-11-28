using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Sources;

/// <summary>
/// Samples of Google Fonts families that are not downloaded. Google's font service sends a family cut down to just the
/// characters of a text (a few kilobytes), which is enough to draw the preview sentence in it. Samples are fetched only when
/// asked for, one family at a time, and kept in the data folder's "Google previews" folder, named by family and by the set of
/// characters, so each is fetched once and a sentence using the same letters reuses it. Nothing is installed or activated.
/// </summary>
public sealed partial class GooglePreviews
{
    private const string CssUrl = "https://fonts.googleapis.com/css2?family=";
    public const int MaxCharacters = 200;
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(120);

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(6);
    private readonly ConcurrentDictionary<string, Task<string?>> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _failed = new(StringComparer.OrdinalIgnoreCase);

    public string Folder { get; }

    public GooglePreviews(string dataFolder, HttpMessageHandler? handler = null)
    {
        Folder = Path.Combine(dataFolder, "Google previews");
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(30);
        // A plain client name: Google then serves TrueType, which WPF draws directly (browsers get WOFF2).
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("WBFonts/1.0");
    }

    /// <summary>The distinct characters of a text, in order, without line breaks; what a sample has to cover.</summary>
    public static string Characters(string text)
    {
        var seen = new SortedSet<int>();
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.ConvertToUtf32(text, i);
            if (char.IsHighSurrogate(text[i])) i++;
            if (cp >= 0x20 && cp != 0x7F) seen.Add(cp);
            if (seen.Count >= MaxCharacters) break;
        }
        var sb = new StringBuilder();
        foreach (int cp in seen) sb.Append(char.ConvertFromUtf32(cp));
        return sb.ToString();
    }

    /// <summary>
    /// Where the sample of a family for a text is kept. <paramref name="style"/> is a Google style key ("700", "400i");
    /// null or "400" is the family's default style.
    /// </summary>
    public string PathFor(string family, string text, string? style = null)
    {
        if (style == "400") style = null;
        string chars = Characters(text);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(chars)), 0, 5).ToLowerInvariant();
        var invalid = Path.GetInvalidFileNameChars();
        string safe = new string(family.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        // One folder per sample: WPF remembers which fonts a folder held the first time it opens one from it, and can't open
        // a file added to that folder later in the same session.
        return Path.Combine(Folder, $"{safe}{(style is null ? "" : "-" + style)}-{hash}", "sample.ttf");
    }

    /// <summary>The sample's path when it is already on disk, without fetching anything.</summary>
    public string? Cached(string family, string text, string? style = null)
    {
        string path = PathFor(family, text, style);
        return File.Exists(path) ? path : null;
    }

    /// <summary>True when fetching this sample already failed in this session (the family has no regular style, say).</summary>
    public bool HasFailed(string family, string text, string? style = null) => _failed.ContainsKey(PathFor(family, text, style));

    /// <summary>Fetches a family's sample for a text, or returns the one on disk. Null when it can't be had (offline, say).</summary>
    public Task<string?> GetAsync(string family, string text, CancellationToken cancel = default) => GetAsync(family, text, null, cancel);

    public Task<string?> GetAsync(string family, string text, string? style, CancellationToken cancel = default)
    {
        if (style == "400") style = null;
        string path = PathFor(family, text, style);
        if (File.Exists(path)) return Task.FromResult<string?>(path);
        if (_failed.ContainsKey(path)) return Task.FromResult<string?>(null);
        return _inFlight.GetOrAdd(path, _ => Fetch(family, text, style, path, cancel));
    }

    /// <summary>The family as the font service's query names it: "Roboto", or "Roboto:ital,wght@1,700" for one style.</summary>
    internal static string FamilyQuery(string family, string? style)
    {
        string name = Uri.EscapeDataString(family).Replace("%20", "+");
        if (style is null) return name;
        bool italic = style.EndsWith('i');
        string weight = style.TrimEnd('i');
        return $"{name}:ital,wght@{(italic ? 1 : 0)},{weight}";
    }

    private async Task<string?> Fetch(string family, string text, string? style, string path, CancellationToken cancel)
    {
        try
        {
            await _gate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                string chars = Characters(text);
                if (chars.Length == 0) return null;
                string css = await _http.GetStringAsync(CssUrl + FamilyQuery(family, style) + "&text=" + Uri.EscapeDataString(chars), cancel)
                    .ConfigureAwait(false);
                // The first face listed is the family's regular (or its only) style.
                var match = FontUrl().Match(css);
                if (!match.Success || !IsAllowed(match.Groups[1].Value)) { _failed[path] = 0; return null; }
                byte[] data = await _http.GetByteArrayAsync(match.Groups[1].Value, cancel).ConfigureAwait(false);
                FontReader.ReadBytes(data, path); // only keep what really is a font
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + ".part";
                await File.WriteAllBytesAsync(temp, data, cancel).ConfigureAwait(false);
                File.Move(temp, path, true);
                return path;
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is HttpRequestException or FontParseException)
        {
            _failed[path] = 0; // not tried again until WBFonts restarts
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        finally { _inFlight.TryRemove(path, out _); }
    }

    private static bool IsAllowed(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("fonts.gstatic.com", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"src:\s*url\((https://[^)\s]+)\)")]
    private static partial Regex FontUrl();

    /// <summary>How many samples are kept and how much room they take.</summary>
    public (int Files, long Bytes) Usage()
    {
        if (!Directory.Exists(Folder)) return (0, 0);
        var files = new DirectoryInfo(Folder).GetFiles("*.ttf", SearchOption.AllDirectories);
        return (files.Length, files.Sum(f => f.Length));
    }

    /// <summary>Deletes every kept sample. Returns how much room that freed.</summary>
    public long Clear()
    {
        long freed = 0;
        if (!Directory.Exists(Folder)) return 0;
        foreach (var dir in new DirectoryInfo(Folder).GetDirectories())
        {
            try { long size = dir.GetFiles().Sum(f => f.Length); dir.Delete(true); freed += size; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        _failed.Clear();
        return freed;
    }

    /// <summary>Deletes samples fetched more than four months ago, so old preview sentences don't pile up; they are fetched again when needed.</summary>
    public int Prune()
    {
        if (!Directory.Exists(Folder)) return 0;
        int removed = 0;
        foreach (var dir in new DirectoryInfo(Folder).GetDirectories())
        {
            if (DateTime.UtcNow - dir.LastWriteTimeUtc < KeepFor) continue;
            try { dir.Delete(true); removed++; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return removed;
    }
}
