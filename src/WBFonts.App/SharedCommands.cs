using System.Diagnostics;
using System.IO;
using System.Windows;
using WBFonts.Core;
using WBFonts.Core.Bridge;

namespace WBFonts.App;

// Menu commands that need no open library database, so the start window has them as well as the main window.

/// <summary>File › Install Adobe plug-ins.</summary>
internal static class AdobePluginCommands
{
    /// <summary>Asks which plug-ins to install; null when canceled.</summary>
    public static IReadOnlyList<AdobeHost>? Choose(Window owner)
    {
        string Installed(AdobeHost host) => AdobePlugins.InstalledVersion(host) is { } v ? $"version {v} installed" : "not installed";
        var ps = AdobeHost.Photoshop;
        var id = AdobeHost.InDesign;
        int choice = Dialogs.Choose(owner, "Adobe plug-ins",
            "The WBFonts plug-ins activate the fonts a document needs when Photoshop (2024 or later) or InDesign (2023 or later) " +
            "opens it, from your libraries, while WBFonts is running. They also add a WBFonts panel to the Plugins menu.\n\n" +
            $"Photoshop: {Installed(ps)}\nInDesign: {Installed(id)}\n\n" +
            "Creative Cloud installs them for you. Restart Photoshop or InDesign afterwards.",
            "Install both", "Photoshop only", "InDesign only");
        return choice < 0 ? null : choice switch { 1 => [ps], 2 => [id], _ => [ps, id] };
    }

    /// <summary>Builds the plug-ins and installs them with Creative Cloud's plug-in installer.</summary>
    /// <param name="progress">Told what is being installed.</param>
    /// <param name="done">Told how it went, unless a dialog has said so or the window <paramref name="gone"/> meanwhile.</param>
    public static async Task InstallAsync(Window owner, IReadOnlyList<AdobeHost> hosts, Action<string> progress, Func<bool> gone, Action<string?> done)
    {
        string output = Path.Combine(Engine.DefaultDataFolder, "Adobe plug-ins");
        var lines = new List<string>();
        string? folder = null;
        foreach (var host in hosts)
        {
            progress($"Installing the {AdobePlugins.DisplayName(host)} plug-in…");
            try
            {
                var result = await AdobePlugins.InstallAsync(host, output, Engine.DefaultDataFolder);
                lines.Add(result.Message);
                if (!result.Ok) folder = Path.GetDirectoryName(result.Package);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                lines.Add($"The {AdobePlugins.DisplayName(host)} plug-in couldn't be installed: {ex.Message}");
            }
        }
        if (gone()) return;
        string text = string.Join("\n\n", lines);
        done(folder is null ? text : null);
        if (folder is not null && Dialogs.Choose(owner, "Adobe plug-ins", text + "\n\nThe .ccx files are in " + folder + ".", "Show the files") == 0)
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}

/// <summary>Library › Turn Windows fonts off and back on.</summary>
internal static class WindowsFontCommands
{
    /// <summary>
    /// Switches fonts installed for all users. They are listed in a part of the registry only an administrator may change, so an
    /// elevated copy of WBFonts does it. Returns how many were switched, and whether the administrator prompt was declined.
    /// </summary>
    public static async Task<(int Changed, bool Canceled)> ElevateAsync(IReadOnlyList<string> paths, bool off)
    {
        if (paths.Count == 0) return (0, false);
        string list = Path.Combine(Path.GetTempPath(), $"wbfonts-switch-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(list, paths);
        try
        {
            using var helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!,
                $"{App.SystemFontsArgument} {(off ? "off" : "on")} \"{list}\"") { UseShellExecute = true, Verb = "runas" });
            if (helper is null) return (0, false);
            await helper.WaitForExitAsync();
            return (helper.ExitCode == 0 ? paths.Count : 0, false);
        }
        catch (System.ComponentModel.Win32Exception) { return (0, true); }
        finally { try { File.Delete(list); } catch (IOException) { } }
    }
}
