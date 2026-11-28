using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WBFonts.Core.Bridge;

public enum AdobeHost { Photoshop, InDesign }

/// <summary>What happened when a plug-in was installed.</summary>
public sealed record PluginInstallResult(AdobeHost Host, bool Ok, string Package, string Message);

/// <summary>
/// The WBFonts plug-ins for Photoshop and InDesign (Adobe UXP, in the repository's adobe folder, embedded in this
/// assembly). They talk to <see cref="FontBridge"/>. This packs one into a .ccx file and installs it for the signed-in
/// user with Creative Cloud's own plug-in installer, so no marketplace or developer tool is needed.
/// </summary>
public static class AdobePlugins
{
    private const string ResourcePrefix = "adobe/";

    public static string DisplayName(AdobeHost host) => host == AdobeHost.Photoshop ? "Photoshop" : "InDesign";
    private static string Folder(AdobeHost host) => host == AdobeHost.Photoshop ? "photoshop" : "indesign";
    private static string HostCode(AdobeHost host) => host == AdobeHost.Photoshop ? "PS" : "ID";

    /// <summary>The plug-in files for a host: the shared ones, then the host's own (which win), by path in the package.</summary>
    internal static IReadOnlyDictionary<string, byte[]> Files(AdobeHost host)
    {
        var assembly = typeof(AdobePlugins).Assembly;
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string prefix in new[] { "shared/", Folder(host) + "/" })
            foreach (string name in assembly.GetManifestResourceNames())
            {
                string path = name.Replace('\\', '/');
                if (!path.StartsWith(ResourcePrefix + prefix, StringComparison.Ordinal)) continue;
                using var stream = assembly.GetManifestResourceStream(name)!;
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                files[path[(ResourcePrefix.Length + prefix.Length)..]] = copy.ToArray();
            }
        if (!files.ContainsKey("manifest.json")) throw new InvalidOperationException($"The {DisplayName(host)} plug-in is not built into this copy of WBFonts.");
        return files;
    }

    /// <summary>The plug-in's id and version, from its manifest.</summary>
    public static (string Id, string Name, string Version) Manifest(AdobeHost host)
    {
        var manifest = JsonNode.Parse(Files(host)["manifest.json"])!;
        return (manifest["id"]!.GetValue<string>(), manifest["name"]!.GetValue<string>(), manifest["version"]!.GetValue<string>());
    }

    /// <summary>
    /// Writes WBFonts-<host>-<version>.ccx (a zip with manifest.json at its root) to <paramref name="outputFolder"/>.
    /// wbfonts.json in the package names <paramref name="dataFolder"/>, where the plug-in finds bridge.json.
    /// </summary>
    public static string BuildPackage(AdobeHost host, string outputFolder, string dataFolder)
    {
        var files = Files(host);
        var (_, _, version) = Manifest(host);
        Directory.CreateDirectory(outputFolder);
        string path = Path.Combine(outputFolder, $"WBFonts-{DisplayName(host)}-{version}.ccx");
        string temp = path + ".tmp";
        using (var zip = new ZipArchive(File.Create(temp), ZipArchiveMode.Create))
        {
            foreach (var (name, bytes) in files)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                entry.Write(bytes);
            }
            using var config = zip.CreateEntry("wbfonts.json").Open();
            config.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { dataFolder = Path.GetFullPath(dataFolder) })));
        }
        File.Move(temp, path, overwrite: true);
        return path;
    }

    /// <summary>Creative Cloud's plug-in installer, if Creative Cloud is installed.</summary>
    public static string? InstallerPath()
    {
        string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
        string path = Path.Combine(common, "Adobe", "Adobe Desktop Common", "RemoteComponents", "UPI", "UnifiedPluginInstallerAgent", "UnifiedPluginInstallerAgent.exe");
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Whether a version of the host app the plug-in supports (Photoshop 2024 / 25 or later, InDesign 2023 / 18 or later)
    /// is installed in Program Files\Adobe.
    /// </summary>
    public static bool HostInstalled(AdobeHost host)
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Adobe");
        (string pattern, string exe, int minMajor) = host == AdobeHost.Photoshop
            ? ("Adobe Photoshop 20*", "Photoshop.exe", 25)
            : ("Adobe InDesign 20*", "InDesign.exe", 18);
        try
        {
            foreach (string folder in Directory.EnumerateDirectories(root, pattern))
            {
                string path = Path.Combine(folder, exe);
                if (File.Exists(path) && FileVersionInfo.GetVersionInfo(path).FileMajorPart >= minMajor) return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>Hosts that are installed and supported but lack this version of the plug-in (missing or older).</summary>
    public static IReadOnlyList<AdobeHost> NeedingInstall() =>
        InstallerPath() is null
            ? Array.Empty<AdobeHost>()
            : Enum.GetValues<AdobeHost>().Where(h => HostInstalled(h) && InstalledVersion(h) != Manifest(h).Version).ToList();

    private const string OfferedFile = "adobe-plugins-offered.txt";

    /// <summary>
    /// True when WBFonts should offer to install or update the plug-ins: a supported Adobe app lacks this version of
    /// its plug-in, and this version hasn't been offered before (so "Not now" is remembered until the plug-ins change).
    /// </summary>
    public static bool ShouldOffer(string dataFolder, out IReadOnlyList<AdobeHost> hosts)
    {
        hosts = NeedingInstall();
        return ShouldOffer(dataFolder, hosts);
    }

    internal static bool ShouldOffer(string dataFolder, IReadOnlyList<AdobeHost> needing)
    {
        if (needing.Count == 0) return false;
        try { return File.ReadAllText(Path.Combine(dataFolder, OfferedFile)).Trim() != OfferKey(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>Remembers that the current plug-ins were offered.</summary>
    public static void MarkOffered(string dataFolder)
    {
        try
        {
            Directory.CreateDirectory(dataFolder);
            File.WriteAllText(Path.Combine(dataFolder, OfferedFile), OfferKey());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string OfferKey() => string.Join(";", Enum.GetValues<AdobeHost>().Select(h => $"{DisplayName(h)} {Manifest(h).Version}"));

    /// <summary>The version of the WBFonts plug-in the host has installed for this user, or null.</summary>
    public static string? InstalledVersion(AdobeHost host)
    {
        string list = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Adobe", "UXP", "PluginsInfo", "v1", HostCode(host) + ".json");
        try
        {
            string id = Manifest(host).Id;
            var plugins = JsonNode.Parse(File.ReadAllText(list))?["plugins"] as JsonArray;
            return plugins?.OfType<JsonObject>()
                .FirstOrDefault(p => p["pluginId"]?.GetValue<string>() == id)?["versionString"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Builds the package into <paramref name="outputFolder"/> and installs it with Creative Cloud's installer, as the
    /// user running WBFonts (Creative Cloud installs plug-ins per user, so this must not run elevated).
    /// </summary>
    public static async Task<PluginInstallResult> InstallAsync(AdobeHost host, string outputFolder, string dataFolder, CancellationToken cancel = default)
    {
        string package = BuildPackage(host, outputFolder, dataFolder);
        string? installer = InstallerPath();
        if (installer is null)
            return new(host, false, package, "Creative Cloud's plug-in installer wasn't found. Double-click the .ccx file to install it, or install Creative Cloud first.");

        // Creative Cloud reports success for a version it already has but keeps the old files, so remove it first.
        if (InstalledVersion(host) is not null) await Run(installer, "/remove", Manifest(host).Name, cancel);
        var (exitCode, text) = await Run(installer, "/install", package, cancel);
        string version = Manifest(host).Version;
        bool installed = InstalledVersion(host) == version;
        if (exitCode == 0 && installed)
            return new(host, true, package, $"WBFonts {version} for {DisplayName(host)} is installed. Restart {DisplayName(host)} if it is open, then open Plugins › {Manifest(host).Name}.");
        return new(host, false, package, $"Creative Cloud couldn't install the {DisplayName(host)} plug-in (code {exitCode}){(text.Length > 0 ? ": " + text : ".")}");
    }

    private static async Task<(int ExitCode, string Output)> Run(string installer, string verb, string argument, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(installer)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add(verb);
        start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Creative Cloud's plug-in installer didn't start.");
        var output = process.StandardOutput.ReadToEndAsync(cancel);
        var errors = process.StandardError.ReadToEndAsync(cancel);
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { process.Kill(); } catch (InvalidOperationException) { } throw; }
        }
        return (process.ExitCode, Clean((await output) + "\n" + (await errors)));
    }

    // The installer prints progress lines; keep the last meaningful ones.
    private static string Clean(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        return string.Join(" ", lines.TakeLast(3));
    }
}
