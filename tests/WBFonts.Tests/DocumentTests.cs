using System.IO.Compression;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using WBFonts.Core.Activation;
using WBFonts.Core.Bridge;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;

namespace WBFonts.Tests;

public class DocumentFontsTests
{
    [Fact]
    public void Reads_the_XMP_font_list_of_InDesign_and_Illustrator_files()
    {
        using var t = new TestEngine();
        Directory.CreateDirectory(t.Root);
        string path = Path.Combine(t.Root, "poster.ai");
        File.WriteAllText(path, "%PDF-1.6 … <x:xmpmeta><xmpTPg:Fonts><rdf:Bag>" +
            "<rdf:li rdf:parseType=\"Resource\"><stFnt:fontName>Bee-Two</stFnt:fontName><stFnt:fontFamily>Bee</stFnt:fontFamily><stFnt:fontFace>Two</stFnt:fontFace></rdf:li>" +
            "<rdf:li stFnt:fontName=\"ABCDEF+MinionPro-Regular\" stFnt:fontFamily=\"Minion Pro\" stFnt:fontFace=\"Regular\"/>" +
            "</rdf:Bag></xmpTPg:Fonts></x:xmpmeta>", Encoding.Latin1);

        var fonts = DocumentFonts.Read(path);

        Assert.Equal(new[] { "Bee-Two", "MinionPro-Regular" }, fonts.Select(f => f.PostScriptName)); // the subset prefix is dropped
        Assert.Equal(("Bee", "Two"), (fonts[0].Family, fonts[0].Style));
    }

    [Fact]
    public void Reads_the_fonts_of_Photoshop_text_layers()
    {
        using var t = new TestEngine();
        Directory.CreateDirectory(t.Root);
        string path = Path.Combine(t.Root, "cover.psd");
        var bytes = new List<byte>(Encoding.Latin1.GetBytes("8BPS … /FontSet [ << /Name ("));
        bytes.AddRange(new byte[] { 0xFE, 0xFF });
        bytes.AddRange(Encoding.BigEndianUnicode.GetBytes("Eurostile-Bold"));
        bytes.AddRange(Encoding.Latin1.GetBytes(") /Script 0 >> << /Name ("));
        bytes.AddRange(new byte[] { 0xFE, 0xFF });
        bytes.AddRange(Encoding.BigEndianUnicode.GetBytes("AdobeInvisFont"));
        bytes.AddRange(Encoding.Latin1.GetBytes(") /Script 0 >> ]"));
        File.WriteAllBytes(path, bytes.ToArray());

        Assert.Equal("Eurostile-Bold", Assert.Single(DocumentFonts.Read(path)).PostScriptName); // the invisible-character font is left out
    }

    [Fact]
    public void An_IDML_package_is_narrowed_to_the_families_its_text_uses()
    {
        using var t = new TestEngine();
        Directory.CreateDirectory(t.Root);
        string path = Path.Combine(t.Root, "book.idml");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(text); }
            Add("Resources/Fonts.xml", "<idPkg:Fonts><FontFamily Name=\"Minion Pro\">" +
                "<Font FontFamily=\"Minion Pro\" Name=\"Minion Pro Regular\" PostScriptName=\"MinionPro-Regular\" FontStyleName=\"Regular\" />" +
                "<Font FontFamily=\"Minion Pro\" Name=\"Minion Pro Bold\" PostScriptName=\"MinionPro-Bold\" FontStyleName=\"Bold\" /></FontFamily>" +
                "<FontFamily Name=\"Myriad Pro\"><Font FontFamily=\"Myriad Pro\" PostScriptName=\"MyriadPro-Regular\" FontStyleName=\"Regular\" /></FontFamily></idPkg:Fonts>");
            Add("Stories/Story_u1.xml", "<Story><CharacterStyleRange FontStyle=\"Bold\"><Properties><AppliedFont type=\"string\">Minion Pro</AppliedFont></Properties></CharacterStyleRange></Story>");
        }

        var fonts = DocumentFonts.Read(path);

        Assert.Equal(new[] { "MinionPro-Bold", "MinionPro-Regular" }, fonts.Select(f => f.PostScriptName)); // Myriad Pro is listed but not used
    }
}

public class FontFinderTests
{
    private static (TestEngine, long LibraryFace, long WindowsFace) Setup()
    {
        var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary();
        TestFont.Write(t.Fonts, "a.ttf", "Alpha Sans", "Bold", psName: "AlphaSans-Bold");
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: false);
        var system = t.Engine.Database.GetOrCreateServiceLibrary(LibraryKind.System, "Windows Fonts");
        string win = TestFont.Write(Path.Combine(t.Root, "windows"), "w.ttf", "Window Sans", "Regular", psName: "WindowSans-Regular");
        var winIds = t.Engine.Database.AddFile(system.Id, FontReader.ReadFile(win), StorageKind.System, ActivationMode.External);
        return (t, t.Engine.Database.GetFaces(new FaceQuery { LibraryId = lib.Id }).Single().Id, winIds[0]);
    }

    [Fact]
    public void Finds_by_PostScript_name_by_its_letters_alone_and_by_family_and_style()
    {
        var (t, face, windows) = Setup();
        using var _ = t;
        var matches = t.Engine.Finder.Find(new[]
        {
            new DocumentFont("AlphaSans-Bold", null, null),
            new DocumentFont("Alpha Sans Bold", null, null),
            new DocumentFont(null, "Alpha Sans", "Bold"),
            new DocumentFont("WindowSans-Regular", null, null),
            new DocumentFont("Nowhere-Regular", "Nowhere", "Regular"),
        });

        Assert.Equal(new[] { FindStatus.Found, FindStatus.Found, FindStatus.Found, FindStatus.Available, FindStatus.NotFound }, matches.Select(m => m.Status));
        Assert.All(matches.Take(3), m => Assert.Equal(face, m.Face!.Id));
        Assert.Equal(windows, matches[3].Face!.Id);
    }

    [Fact]
    public void Activating_for_a_document_activates_only_what_was_found_in_a_library()
    {
        var (t, face, _) = Setup();
        using var __ = t;
        var result = t.Engine.Finder.ActivateFor(new[] { new DocumentFont("AlphaSans-Bold", null, null), new DocumentFont("WindowSans-Regular", null, null) });

        Assert.Equal(1, result.Activated);
        Assert.Equal(ActivationMode.Permanent, t.Engine.Database.GetFace(face)!.Activation);
    }

    [Fact]
    public void A_font_in_no_library_is_found_in_the_font_folder_added_to_an_Auto_Added_set_and_activated()
    {
        var (t, _, _) = Setup();
        using var __ = t;
        string folder = Path.Combine(t.Engine.VaultFolder, "Loose");
        string wanted = TestFont.Write(folder, "gamma.ttf", "Gamma Serif", "Italic", psName: "GammaSerif-Italic");
        TestFont.Write(folder, "other.ttf", "Delta Mono", "Regular", psName: "DeltaMono-Regular"); // not asked for: stays out
        TestFont.Write(Path.Combine(t.Engine.Library.DeletedRoot, "Deleted fonts"), "old.ttf", "Epsilon", "Regular", psName: "Epsilon-Regular");
        t.Engine.Finder.FontFolder!.Clock = () => new DateTime(2026, 11, 29, 14, 5, 0);

        var result = t.Engine.Finder.ActivateFor(new[]
        {
            new DocumentFont("GammaSerif-Italic", null, null),
            new DocumentFont("AlphaSans-Bold", null, null),   // in a library already
            new DocumentFont("Epsilon-Regular", null, null),  // only in the Deleted folder
            new DocumentFont("Nowhere-Regular", null, null),
        });

        Assert.Equal(new[] { FindStatus.Found, FindStatus.Found, FindStatus.NotFound, FindStatus.NotFound }, result.Matches.Select(m => m.Status));
        var added = result.AddedFromFontFolder!;
        Assert.Equal("Auto Added 2026-11-29 14:05", added.SetName);
        Assert.Equal(new[] { wanted }, added.Files);
        Assert.True(result.WasAdded(result.Matches[0]));
        Assert.False(result.WasAdded(result.Matches[1]));
        Assert.Equal(2, result.Activated);

        var db = t.Engine.Database;
        var gamma = db.GetFaces(new FaceQuery { SetId = added.SetId }).Single();
        Assert.Equal("GammaSerif-Italic", gamma.PostScriptName);
        Assert.Equal(t.Engine.EnsureDefaultLibrary().Id, gamma.LibraryId);
        Assert.Equal(wanted, gamma.FilePath, ignoreCase: true); // added where it is, not copied
        Assert.Equal(ActivationMode.Permanent, gamma.Activation);
        Assert.Empty(db.FindByPostScriptName("DeltaMono-Regular"));

        // A second document in the same minute uses the same set; the font is in a library now, so nothing more is added.
        var again = t.Engine.Finder.ActivateFor(new[] { new DocumentFont(null, "Gamma Serif", "Oblique") });
        Assert.Equal(FindStatus.Available, again.Matches.Single().Status);
        Assert.Null(again.AddedFromFontFolder);
    }

    [Fact]
    public void Looking_in_the_font_folder_can_be_turned_off()
    {
        var (t, _, _) = Setup();
        using var __ = t;
        TestFont.Write(Path.Combine(t.Engine.VaultFolder, "Loose"), "gamma.ttf", "Gamma Serif", "Italic", psName: "GammaSerif-Italic");
        t.Engine.Finder.FontFolder!.Enabled = false;

        var result = t.Engine.Finder.ActivateFor(new[] { new DocumentFont("GammaSerif-Italic", null, null) });

        Assert.Equal(FindStatus.NotFound, result.Matches.Single().Status);
        Assert.Null(result.AddedFromFontFolder);
        Assert.Empty(t.Engine.Database.GetSets());
    }
}

public class FontBridgeTests
{
    private static async Task<JsonObject> Ask(ClientWebSocket ws, JsonObject request)
    {
        await ws.SendAsync(Encoding.UTF8.GetBytes(request.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);
        var buffer = new byte[65536];
        var r = await ws.ReceiveAsync(buffer, CancellationToken.None);
        return (JsonObject)JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, r.Count))!;
    }

    [Fact]
    public async Task A_client_with_the_key_can_resolve_and_activate_fonts()
    {
        using var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary();
        TestFont.Write(t.Fonts, "a.ttf", "Alpha Sans", "Bold", psName: "AlphaSans-Bold");
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: false);
        using var bridge = new FontBridge(t.Engine.Finder, t.Root);
        BridgeActivation? raised = null;
        bridge.Activated += a => raised = a;
        bridge.Start(0);
        var file = JsonNode.Parse(File.ReadAllText(Path.Combine(t.Root, FontBridge.FileName)))!;
        Assert.Equal(bridge.Port, file["port"]!.GetValue<int>());

        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{bridge.Port}/"), CancellationToken.None);
        var hello = await Ask(ws, new JsonObject { ["id"] = 1, ["op"] = "hello", ["token"] = file["token"]!.GetValue<string>(), ["client"] = "photoshop" });
        Assert.True(hello["ok"]!.GetValue<bool>());

        var fonts = new JsonArray(new JsonObject { ["ps"] = "AlphaSans-Bold" }, new JsonObject { ["ps"] = "Missing-Font" });
        var resolve = await Ask(ws, new JsonObject { ["id"] = 2, ["op"] = "resolve", ["fonts"] = fonts.DeepClone() });
        Assert.Equal(2, resolve["id"]!.GetValue<int>());
        Assert.Equal(new[] { "found", "notFound" }, resolve["results"]!.AsArray().Select(r => r!["status"]!.GetValue<string>()));
        Assert.Equal(ActivationMode.Inactive, t.Engine.Database.GetFaces(new FaceQuery()).Single().Activation); // resolve changes nothing

        var activate = await Ask(ws, new JsonObject { ["id"] = 3, ["op"] = "activate", ["document"] = "poster.indd", ["fonts"] = fonts.DeepClone() });
        Assert.Equal(1, activate["activated"]!.GetValue<int>());
        Assert.Equal("activated", activate["results"]![0]!["status"]!.GetValue<string>());
        Assert.Equal("AlphaSans-Bold", activate["results"]![0]!["matchPs"]!.GetValue<string>());
        Assert.False(activate["results"]![0]!["cff"]!.GetValue<bool>()); // TrueType: Photoshop picks it up without a restart
        Assert.Equal(ActivationMode.Permanent, t.Engine.Database.GetFaces(new FaceQuery()).Single().Activation);
        Assert.NotNull(raised); // the event names what was activated, for the notification
        Assert.Equal(("poster.indd", "photoshop"), (raised!.Document, raised.Client));
        Assert.Equal(new[] { "Alpha Sans Bold" }, raised.Fonts);
    }

    [Fact]
    public async Task Clients_without_the_key_and_web_pages_are_turned_away()
    {
        using var t = new TestEngine();
        using var bridge = new FontBridge(t.Engine.Finder, t.Root);
        bridge.Start(0);

        using (var ws = new ClientWebSocket())
        {
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{bridge.Port}/"), CancellationToken.None);
            var reply = await Ask(ws, new JsonObject { ["id"] = 1, ["op"] = "resolve", ["fonts"] = new JsonArray() });
            Assert.False(reply["ok"]!.GetValue<bool>());
        }

        using var page = new ClientWebSocket();
        page.Options.SetRequestHeader("Origin", "https://example.com");
        await Assert.ThrowsAnyAsync<WebSocketException>(() => page.ConnectAsync(new Uri($"ws://127.0.0.1:{bridge.Port}/"), CancellationToken.None));
    }
}

public class AdobePluginTests
{
    [Fact]
    public async Task The_bridge_also_answers_on_IPv6_localhost()
    {
        if (!System.Net.Sockets.Socket.OSSupportsIPv6) return;
        using var t = new TestEngine();
        using var bridge = new FontBridge(t.Engine.Finder, t.Root);
        bridge.Start(0);
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://[::1]:{bridge.Port}/"), CancellationToken.None);
        Assert.Equal(WebSocketState.Open, ws.State);
    }

    [Theory]
    [InlineData(AdobeHost.Photoshop, "PS")]
    [InlineData(AdobeHost.InDesign, "ID")]
    public void Each_package_has_its_manifest_the_shared_files_and_the_data_folder(AdobeHost host, string app)
    {
        using var t = new TestEngine();
        string package = AdobePlugins.BuildPackage(host, Path.Combine(t.Root, "out"), t.Root);
        Assert.EndsWith(".ccx", package);
        using var zip = ZipFile.OpenRead(package);
        var names = zip.Entries.Select(e => e.FullName).ToHashSet();
        foreach (string name in new[] { "manifest.json", "index.html", "main.js", "bridge.js", "panel.js", "wbfonts.json", "icons/plugin@1x.png", "icons/panel-dark@1x.png", "icons/panel-light@2x.png" })
            Assert.Contains(name, names);

        JsonNode Read(string name)
        {
            using var reader = new StreamReader(zip.GetEntry(name)!.Open());
            return JsonNode.Parse(reader.ReadToEnd())!;
        }
        var manifest = Read("manifest.json");
        Assert.Equal(5, manifest["manifestVersion"]!.GetValue<int>());
        Assert.Equal(app, manifest["host"]!["app"]!.GetValue<string>());
        Assert.Matches(@"^\d{1,2}\.\d{1,2}\.\d{1,2}$", manifest["version"]!.GetValue<string>());
        var domains = manifest["requiredPermissions"]!["network"]!["domains"]!.AsArray().Select(d => d!.GetValue<string>()).ToList();
        Assert.Contains($"ws://localhost:{FontBridge.DefaultPort}", domains);
        // Every icon the manifest names is in the package. Adobe apps add "@1x" or "@2x" for each scale to the path, and
        // show a blank square when that file is missing.
        foreach (var icon in manifest["icons"]!.AsArray().Concat(manifest["entrypoints"]![0]!["icons"]!.AsArray()))
        {
            string path = icon!["path"]!.GetValue<string>();
            foreach (var scale in icon["scale"]!.AsArray())
                Assert.Contains(Path.ChangeExtension(path, null) + $"@{scale!.GetValue<int>()}x" + Path.GetExtension(path), names);
        }
        Assert.Equal(Path.GetFullPath(t.Root), Read("wbfonts.json")["dataFolder"]!.GetValue<string>());
    }

    [Fact]
    public void The_plug_ins_are_offered_once_per_version_and_only_when_an_app_needs_them()
    {
        using var t = new TestEngine();
        var photoshop = new[] { AdobeHost.Photoshop };
        Assert.False(AdobePlugins.ShouldOffer(t.Root, Array.Empty<AdobeHost>())); // nothing to install
        Assert.True(AdobePlugins.ShouldOffer(t.Root, photoshop));
        AdobePlugins.MarkOffered(t.Root);
        Assert.False(AdobePlugins.ShouldOffer(t.Root, photoshop)); // "Not now" is remembered
        File.WriteAllText(Path.Combine(t.Root, "adobe-plugins-offered.txt"), "Photoshop 0.9.0;InDesign 0.9.0");
        Assert.True(AdobePlugins.ShouldOffer(t.Root, photoshop)); // newer plug-ins are offered again
    }

    [Fact]
    public void The_two_plug_ins_have_different_ids_and_names()
    {
        // Creative Cloud removes plug-ins by name, so the names must differ too.
        var ps = AdobePlugins.Manifest(AdobeHost.Photoshop);
        var id = AdobePlugins.Manifest(AdobeHost.InDesign);
        Assert.NotEqual(ps.Id, id.Id);
        Assert.NotEqual(ps.Name, id.Name);
    }
}

public class FilesSwitchedTests
{
    [Fact]
    public void Switching_fonts_reports_the_files_and_whether_a_plug_in_asked()
    {
        // The window warns about OpenType PS fonts switched while Photoshop runs, but not for a plug-in's own switches.
        using var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary();
        TestFont.Write(t.Fonts, "a.ttf", "Alpha Sans", "Bold", psName: "AlphaSans-Bold");
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: false);
        long id = t.Engine.Database.GetFaces(new FaceQuery()).Single().Id;
        var seen = new List<FilesSwitched>();
        t.Engine.Activation.FilesSwitched += seen.Add;

        t.Engine.Activation.Activate(new[] { id }, ActivationMode.Temporary);
        ActivationService.ForPlugin(() => t.Engine.Activation.Deactivate(new[] { id }));
        t.Engine.Activation.Deactivate(new[] { id }); // nothing left to switch: no event

        Assert.Equal(2, seen.Count);
        Assert.Equal("AlphaSans-Bold", seen[0].On.Single().PostScriptName);
        Assert.Empty(seen[0].Off);
        Assert.False(seen[0].ForPlugin);
        Assert.Equal("AlphaSans-Bold", seen[1].Off.Single().PostScriptName);
        Assert.True(seen[1].ForPlugin);
    }
}

public class SessionFontTests
{
    [System.Runtime.InteropServices.DllImport("gdi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int AddFontResourceExW(string name, uint flags, IntPtr reserved);
    [System.Runtime.InteropServices.DllImport("gdi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool RemoveFontResourceExW(string name, uint flags, IntPtr reserved);
    private const uint FR_PRIVATE = 0x10;

    [Fact]
    public void A_different_copy_loaded_by_another_program_is_reported_as_a_conflict()
    {
        // As with Badhouse: another font manager has a different file loaded under the same names, so apps may pick it.
        // (The Type 1 case is recognised by Windows' font type; the test kit's Type 1 files are too minimal for Windows.)
        using var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary();
        string family = "WBConflict" + Guid.NewGuid().ToString("N")[..8];
        // A font Windows will load: WBFonts' own conversion of the test kit's Type 1 font.
        string pfb = TestType1.Write(Path.Combine(t.Root, "type1"), "CONFB.PFB", family + "-Bold", family, "Bold", pfmWeight: 700);
        Directory.CreateDirectory(t.Fonts);
        string ours = Path.Combine(t.Fonts, "ours.otf");
        File.WriteAllBytes(ours, Type1Converter.Convert(pfb).Data);
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: false);
        var face = t.Engine.Database.GetFaces(new FaceQuery()).Single();

        // Another file with the same names: change its 'head' (as any other build of a font would differ).
        string other = Path.Combine(t.Root, "other.otf");
        var bytes = File.ReadAllBytes(ours);
        var head = SessionFonts.SfntTable(ours, 0, "head")!;
        int at = bytes.AsSpan().IndexOf(head);
        bytes[at + 4] ^= 0x5A; // fontRevision
        File.WriteAllBytes(other, bytes);

        try
        {
            SessionFonts.Forget();
            Assert.Null(SessionFonts.Find(face)); // nothing else loaded

            Assert.True(AddFontResourceExW(ours, FR_PRIVATE, IntPtr.Zero) > 0);
            SessionFonts.Forget();
            Assert.Null(SessionFonts.Find(face)); // our own file loaded is fine
            RemoveFontResourceExW(ours, FR_PRIVATE, IntPtr.Zero);

            Assert.True(AddFontResourceExW(other, FR_PRIVATE, IntPtr.Zero) > 0);
            SessionFonts.Forget();
            var conflict = SessionFonts.Find(face);
            Assert.True(conflict is not null, $"family '{face.Family}' gdi '{face.GdiFamily}' weight {face.Weight} ps {face.PostScriptName}: "
                + string.Join("; ", new[] { face.Family, face.GdiFamily }.Distinct().SelectMany(SessionFonts.InFamily)
                    .Select(f => $"{f.Family} w{f.Weight} i{f.Italic} t1{f.Type1} ps {f.PostScriptName} head {(f.Head is null ? "none" : f.Head.Length.ToString())}")));
            Assert.False(conflict!.Type1);
            Assert.Contains("different " + face.PostScriptName, conflict.Describe(face.PostScriptName));
        }
        finally
        {
            RemoveFontResourceExW(ours, FR_PRIVATE, IntPtr.Zero);
            RemoveFontResourceExW(other, FR_PRIVATE, IntPtr.Zero);
            SessionFonts.Forget();
        }
    }
}
