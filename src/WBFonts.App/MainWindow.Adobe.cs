using System.IO;
using System.Windows;
using System.Windows.Threading;
using WBFonts.Core;
using WBFonts.Core.Bridge;

namespace WBFonts.App;

// The Photoshop and InDesign plug-ins: File › Install Adobe plug-ins…, and an offer to install (or update) them the
// first time the window is shown after WBFonts is installed or updated to a version with new plug-ins.
public partial class MainWindow
{
    private bool _adobeOfferChecked;

    /// <summary>
    /// A plug-in had fonts activated for a document: say so in the status bar and with a Windows notification, since
    /// the person is looking at Photoshop or InDesign, not at WBFonts.
    /// </summary>
    public void OnBridgeActivated(BridgeActivation activation)
    {
        if (_exiting) return;
        string app = activation.Client switch { "photoshop" => "Photoshop", "indesign" => "InDesign", _ => "" };
        string document = activation.Document.Length > 0 ? activation.Document : "a document";
        string fonts = activation.Fonts.Count <= 4
            ? string.Join(", ", activation.Fonts)
            : string.Join(", ", activation.Fonts.Take(3)) + $" and {activation.Fonts.Count - 3} more";
        ShowStatus($"Activated {fonts} for {document}{(app.Length > 0 ? " in " + app : "")}.");
        string restart = activation.AnyOpenTypePs && activation.Client == "photoshop"
            ? " Restart Photoshop to use the OpenType PS ones." : "";
        ((App)Application.Current).Notify(
            $"{activation.Fonts.Count} font{(activation.Fonts.Count == 1 ? "" : "s")} activated for {document}",
            fonts + (app.Length > 0 ? $" — from your WBFonts libraries, for {app}." : " — from your WBFonts libraries.") + restart);
        AfterChange();
    }

    // ---- OpenType PS fonts and a running Photoshop --------------------------------------------------------------

    public const string PhotoshopWarningKey = "warn.photoshopOpenTypePs";
    private readonly HashSet<int> _photoshopsWarned = new();
    private bool _photoshopWarningOpen;

    /// <summary>
    /// Photoshop reads OpenType PS (CFF) fonts only when it starts: one turned on while it runs isn't seen, and one
    /// turned off and on again stays listed but broken ("program error", blank previews) until it restarts. So when
    /// fonts of that kind are switched while Photoshop is open, say so: once per Photoshop session as a dialog (unless
    /// turned off), and every time in the status bar. A plug-in's own switches are left to its panel and notification.
    /// </summary>
    private void OnFilesSwitched(WBFonts.Core.Activation.FilesSwitched switched)
    {
        if (switched.ForPlugin) return;
        bool Cff(WBFonts.Core.Data.FaceRow f) => f.Format == WBFonts.Core.Fonts.FontFormat.OpenTypePS;
        var on = switched.On.Where(Cff).ToList();
        var off = switched.Off.Where(Cff).ToList();
        if (on.Count + off.Count == 0) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_exiting) return;
            var photoshops = System.Diagnostics.Process.GetProcessesByName("Photoshop");
            int[] ids = photoshops.Select(p => p.Id).ToArray();
            foreach (var p in photoshops) p.Dispose();
            if (ids.Length == 0) return;

            var names = on.Concat(off).Select(f => f.DisplayName).Distinct().ToList();
            string list = names.Count <= 3 ? string.Join(", ", names) : string.Join(", ", names.Take(2)) + $" and {names.Count - 2} more";
            string verb = on.Count > 0 && off.Count == 0 ? "turned on" : off.Count > 0 && on.Count == 0 ? "turned off" : "switched";
            ShowStatus($"Photoshop is open: restart it to use the OpenType PS fonts just {verb} ({list}).");

            if (_photoshopWarningOpen || ids.All(_photoshopsWarned.Contains) || _db.GetSetting(PhotoshopWarningKey) == "off") return;
            foreach (int id in ids) _photoshopsWarned.Add(id);
            _photoshopWarningOpen = true;
            try
            {
                int choice = Dialogs.Choose(this, "Photoshop is open",
                    $"{(names.Count == 1 ? "The font" : "Fonts")} you just {verb} ({list}) {(names.Count == 1 ? "is" : "are")} OpenType PS. " +
                    "Photoshop reads that kind of font only when it starts, so it won't use this change until you restart it.\n\n" +
                    "Until then, a font turned off and back on while Photoshop is open stays listed but doesn't work there: " +
                    "its preview in the font menu is wrong, and using it gives \"Could not complete your request because of a program error\" " +
                    "or \"Selected font failed\". Save your work, quit Photoshop and open it again.\n\n" +
                    "TrueType fonts and InDesign aren't affected.",
                    false, 0, "OK", "Don't warn me again");
                if (choice == 1) _db.SetSetting(PhotoshopWarningKey, "off");
            }
            finally { _photoshopWarningOpen = false; }
        });
    }

    private void StartAdobePluginOffer()
    {
        // ContentRendered comes when the window is first shown, so a sign-in start in the notification area waits until
        // the window is opened. After an update, Setup reopens WBFonts with its window showing.
        ContentRendered += async (_, _) =>
        {
            if (_adobeOfferChecked) return;
            _adobeOfferChecked = true;
            await Task.Delay(TimeSpan.FromSeconds(3)); // let the libraries load and the window settle first
            await Dispatcher.InvokeAsync(OfferAdobePlugins, DispatcherPriority.ApplicationIdle);
        };
    }

    private async void OfferAdobePlugins()
    {
        if (_exiting || _busy || !IsVisible) return;
        IReadOnlyList<AdobeHost>? hosts;
        try { hosts = await Task.Run(() => AdobePlugins.ShouldOffer(Engine.DefaultDataFolder, out var found) ? found : null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { return; }
        if (hosts is null || _exiting || !IsVisible) return;

        bool update = hosts.Any(h => AdobePlugins.InstalledVersion(h) is not null);
        string apps = string.Join(" and ", hosts.Select(AdobePlugins.DisplayName));
        bool one = hosts.Count == 1;
        string plural = one ? "plug-in" : "plug-ins";
        int choice = Dialogs.Choose(this, "Adobe plug-ins",
            (update
                ? $"This version of WBFonts has {(one ? "a newer plug-in" : "newer plug-ins")} for {apps}. "
                : $"WBFonts now has {(one ? "a plug-in" : "plug-ins")} for {apps}. ") +
            $"While WBFonts is running, {(one ? "it activates" : "they activate")} the fonts a document needs, from your libraries, " +
            $"as soon as you open it, and {(one ? "adds" : "add")} a WBFonts panel to the Plugins menu.\n\n" +
            $"Creative Cloud installs {(one ? "it" : "them")} for you. Restart {apps} afterwards. " +
            "You can also do this later from File › Install Adobe plug-ins….",
            update ? $"Update the {plural}" : $"Install the {plural}", "Not now");
        AdobePlugins.MarkOffered(Engine.DefaultDataFolder); // asked once per version of the plug-ins, whatever the answer
        if (choice == 0) await InstallAdobePluginsAsync(hosts);
    }

    /// <summary>Builds the Photoshop and InDesign plug-ins and installs them with Creative Cloud's plug-in installer.</summary>
    private async void OnInstallAdobePlugins(object sender, RoutedEventArgs e)
    {
        string Installed(AdobeHost host) => AdobePlugins.InstalledVersion(host) is { } v ? $"version {v} installed" : "not installed";
        var ps = AdobeHost.Photoshop;
        var id = AdobeHost.InDesign;
        int choice = Dialogs.Choose(this, "Adobe plug-ins",
            "The WBFonts plug-ins activate the fonts a document needs when Photoshop (2024 or later) or InDesign (2023 or later) " +
            "opens it, from your libraries, while WBFonts is running. They also add a WBFonts panel to the Plugins menu.\n\n" +
            $"Photoshop: {Installed(ps)}\nInDesign: {Installed(id)}\n\n" +
            "Creative Cloud installs them for you. Restart Photoshop or InDesign afterwards.",
            "Install both", "Photoshop only", "InDesign only");
        if (choice < 0) return;
        await InstallAdobePluginsAsync(choice switch { 1 => new[] { ps }, 2 => new[] { id }, _ => new[] { ps, id } });
    }

    private async Task InstallAdobePluginsAsync(IReadOnlyList<AdobeHost> hosts)
    {
        string output = Path.Combine(Engine.DefaultDataFolder, "Adobe plug-ins");
        var lines = new List<string>();
        string? folder = null;
        foreach (var host in hosts)
        {
            ShowStatus($"Installing the {AdobePlugins.DisplayName(host)} plug-in…");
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
        if (_exiting) return;
        ShowStatus(lines.Count > 0 ? lines[^1] : "");
        if (folder is not null)
        {
            if (Dialogs.Choose(this, "Adobe plug-ins", string.Join("\n\n", lines) + "\n\nThe .ccx files are in " + folder + ".", "Show the files") == 0)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        else Msg.Show(this, string.Join("\n\n", lines), "Adobe plug-ins");
    }
}
