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
        Assert.Equal(ActivationMode.Temporary, t.Engine.Database.GetFace(face)!.Activation);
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
        bridge.Start(0);
        var file = JsonNode.Parse(File.ReadAllText(Path.Combine(t.Root, FontBridge.FileName)))!;
        Assert.Equal(bridge.Port, file["port"]!.GetValue<int>());

        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{bridge.Port}/"), CancellationToken.None);
        var hello = await Ask(ws, new JsonObject { ["id"] = 1, ["op"] = "hello", ["token"] = file["token"]!.GetValue<string>() });
        Assert.True(hello["ok"]!.GetValue<bool>());

        var fonts = new JsonArray(new JsonObject { ["ps"] = "AlphaSans-Bold" }, new JsonObject { ["ps"] = "Missing-Font" });
        var resolve = await Ask(ws, new JsonObject { ["id"] = 2, ["op"] = "resolve", ["fonts"] = fonts.DeepClone() });
        Assert.Equal(2, resolve["id"]!.GetValue<int>());
        Assert.Equal(new[] { "found", "notFound" }, resolve["results"]!.AsArray().Select(r => r!["status"]!.GetValue<string>()));
        Assert.Equal(ActivationMode.Inactive, t.Engine.Database.GetFaces(new FaceQuery()).Single().Activation); // resolve changes nothing

        var activate = await Ask(ws, new JsonObject { ["id"] = 3, ["op"] = "activate", ["document"] = "poster.indd", ["fonts"] = fonts.DeepClone() });
        Assert.Equal(1, activate["activated"]!.GetValue<int>());
        Assert.Equal("activated", activate["results"]![0]!["status"]!.GetValue<string>());
        Assert.Equal(ActivationMode.Temporary, t.Engine.Database.GetFaces(new FaceQuery()).Single().Activation);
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
