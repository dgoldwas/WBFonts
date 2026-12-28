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
        string added = activation.AddedToSet is { } set
            ? $" {activation.Added.Count} of them {(activation.Added.Count == 1 ? "was" : "were")} in no library; found in the font folder and added to the set “{set}”."
            : "";
        ShowStatus($"Activated {fonts} for {document}{(app.Length > 0 ? " in " + app : "")}.{added}");
        ((App)Application.Current).Notify(
            $"{activation.Fonts.Count} font{(activation.Fonts.Count == 1 ? "" : "s")} activated for {document}",
            fonts + (app.Length > 0 ? $" — from your WBFonts libraries, for {app}." : " — from your WBFonts libraries.")
            + added
            // They are activated Permanent, which needs WBFonts running at sign-in to survive a restart.
            + (Shell.StartsAtSignIn ? "" : " Turn on Start WBFonts when I sign in in WBFonts' Preferences to keep them after a restart."));
        AfterChange();
    }

    // ---- another copy of a font loaded by another program -----------------------------------------------------------

    private readonly HashSet<long> _conflictsShown = new();

    /// <summary>
    /// After you activate fonts here, checks whether another program has a different file loaded under the same names
    /// (as Monotype Connect's FMCore.exe did with old Type 1 copies), since apps may then use that one. Says so in a
    /// dialog the first time for each font while WBFonts runs, and briefly after that. A plug-in's own activations are
    /// reported in its panel instead.
    /// </summary>
    private void OnFilesSwitched(WBFonts.Core.Activation.FilesSwitched switched)
    {
        // Raised on whichever thread activated the fonts (often a background one); the check runs off the window's thread.
        if (switched.ForPlugin || switched.On.Count == 0) return;
        var faces = switched.On.ToList();
        Task.Run(() =>
        {
            WBFonts.Core.Activation.SessionFonts.Forget();
            var found = faces.Select(f => (Face: f, Conflict: WBFonts.Core.Activation.SessionFonts.Find(f)))
                .Where(x => x.Conflict is not null).ToList();
            if (found.Count > 0) Dispatcher.BeginInvoke(() => ShowConflicts(found));
        });
    }

    private void ShowConflicts(List<(WBFonts.Core.Data.FaceRow Face, WBFonts.Core.Activation.FontConflict? Conflict)> found)
    {
        if (_exiting) return;
        string Line((WBFonts.Core.Data.FaceRow Face, WBFonts.Core.Activation.FontConflict? Conflict) x) =>
            x.Conflict!.Describe(x.Face.PostScriptName.Length > 0 ? x.Face.PostScriptName : x.Face.FullName);
        var fresh = found.Where(x => _conflictsShown.Add(x.Face.Id)).ToList();
        if (fresh.Count == 0)
        {
            ShowNews(Line(found[0]) + (found.Count > 1 ? $" (and {found.Count - 1} more)." : "."));
            return;
        }
        Msg.Show(this,
            string.Join("\n\n", fresh.Take(6).Select(x => "• " + Line(x) + ".")) +
            (fresh.Count > 6 ? $"\n\n…and {fresh.Count - 6} more." : "") +
            "\n\nWindows now has two different fonts with the same name, and Photoshop, InDesign and other apps may pick " +
            "the other one (Adobe apps can't draw PostScript Type 1 fonts at all). Turn that copy off in the other " +
            "program, or quit it, then restart the apps that use the font.",
            "Another copy of a font is loaded");
    }

    private void StartAdobePluginOffer()
    {
        if (App.Hosted) return;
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
            ShowProgress($"Installing the {AdobePlugins.DisplayName(host)} plug-in…");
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
        EndProgress();
        if (folder is not null)
        {
            if (Dialogs.Choose(this, "Adobe plug-ins", string.Join("\n\n", lines) + "\n\nThe .ccx files are in " + folder + ".", "Show the files") == 0)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        else ShowNews(string.Join("\n\n", lines), "Adobe plug-ins");
    }
}
