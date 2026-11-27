using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using WBFonts.Core.Data;
using WBFonts.Core.Sources;

namespace WBFonts.Tests;

public class GoogleFontsTests
{
    private const string Catalogue = ")]}'\n" + """
        {"familyMetadataList":[
          {"family":"Example Sans","category":"Sans Serif","fonts":{"400":{},"700":{},"400i":{}},"subsets":["menu","latin","greek"],
           "axes":[{"tag":"wght"}],"popularity":2,"lastModified":"2026-01-01"},
          {"family":"Example Serif","category":"Serif","fonts":{"400":{}},"subsets":["latin"],"axes":[],"popularity":1,"lastModified":"2025-06-01"}]}
        """;

    private static string DownloadList(params (string Name, string Url)[] files)
    {
        string refs = string.Join(",", files.Select(f => "{\"filename\":\"" + f.Name + "\",\"url\":\"" + f.Url + "\"}"));
        return ")]}'\n" + "{\"zipName\":\"x.zip\",\"manifest\":{\"files\":[{\"filename\":\"OFL.txt\",\"contents\":\"Open Font License\"}],"
               + "\"fileRefs\":[" + refs + "]}}";
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public void Catalogue_is_parsed_past_the_guard_line()
    {
        var families = GoogleFontsSource.ParseCatalogue(Catalogue);
        Assert.Equal(2, families.Count);
        var sans = families.Single(f => f.Family == "Example Sans");
        Assert.Equal(("Sans Serif", 3, "latin, greek", true), (sans.Category, sans.StyleCount, sans.Subsets, sans.IsVariable));
    }

    [Fact]
    public void Download_list_prefers_static_files_and_only_trusts_googles_font_host()
    {
        var files = GoogleFontsSource.ParseDownloadList(DownloadList(
            ("Example[wght].ttf", "https://fonts.gstatic.com/s/example/v1/var.ttf"),
            ("static/Example-Regular.ttf", "https://fonts.gstatic.com/s/example/v1/regular.ttf"),
            ("static/Example-Bold.ttf", "https://evil.example.com/bold.ttf"),
            ("static/readme.html", "https://fonts.gstatic.com/s/example/v1/readme.html")), out string license, out string text);
        Assert.Equal("static/Example-Regular.ttf", Assert.Single(files).FileName);
        Assert.Equal(("OFL.txt", "Open Font License"), (license, text));
        Assert.False(GoogleFontsSource.IsAllowedUrl("http://fonts.gstatic.com/s/a.ttf"));
        Assert.False(GoogleFontsSource.IsAllowedUrl("https://fonts.gstatic.com.evil.test/a.ttf"));
    }

    [Fact]
    public async Task Installing_a_family_downloads_catalogues_and_can_be_undone()
    {
        using var t = new TestEngine();
        var handler = new FakeHandler(request =>
        {
            string url = request.RequestUri!.ToString();
            if (url.Contains("/metadata/fonts")) return Text(Catalogue);
            if (url.Contains("/download/list")) return Text(DownloadList(
                ("static/ExampleSans-Regular.ttf", "https://fonts.gstatic.com/s/examplesans/v1/r.ttf"),
                ("static/../../ExampleSans-Bold.ttf", "https://fonts.gstatic.com/s/examplesans/v1/b.ttf")));
            if (url.EndsWith("/r.ttf")) return Bytes(TestFont.Build("Example Sans", "Regular"));
            if (url.EndsWith("/b.ttf")) return Bytes(TestFont.Build("Example Sans", "Bold", weight: 700));
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var google = new GoogleFontsSource(t.Engine.Database, t.Engine.Library, handler);

        Assert.Equal(2, await google.RefreshCatalogueAsync());
        Assert.All(t.Engine.Database.GetGoogleCatalogue(), f => Assert.False(f.Installed));

        var result = await google.InstallFamilyAsync("Example Sans");
        Assert.Equal(2, result.FacesAdded);
        Assert.Contains(handler.Requests, r => r.EndsWith("?family=Example%20Sans"));
        var faces = t.Engine.Database.GetFaces(new FaceQuery { LibraryKind = LibraryKind.Google });
        Assert.Equal(new[] { "Regular", "Bold" }, faces.Select(f => f.Style));
        Assert.All(faces, f =>
        {
            Assert.Equal(StorageKind.Vault, f.Storage);
            Assert.StartsWith(google.FamilyFolder("Example Sans"), f.FilePath); // a "../" in the manifest cannot escape the folder
            Assert.True(File.Exists(f.FilePath));
        });
        Assert.True(File.Exists(Path.Combine(google.FamilyFolder("Example Sans"), "OFL.txt")));
        Assert.True(t.Engine.Database.GetGoogleCatalogue("example sans").Single().Installed);
        Assert.Single(t.Engine.Database.GetGoogleCatalogue(installedOnly: true));

        // Downloaded Google fonts activate like any other managed font.
        Assert.True(t.Engine.Activation.Activate(faces.Select(f => f.Id).ToList(), ActivationMode.Temporary).Succeeded);
        Assert.Equal(2, t.Loader.Loaded.Count);

        Assert.Equal(2, google.UninstallFamily("Example Sans"));
        Assert.Empty(t.Loader.Loaded);
        Assert.Empty(t.Engine.Database.GetFaces(new FaceQuery { LibraryKind = LibraryKind.Google }));
        Assert.DoesNotContain(faces, f => File.Exists(f.FilePath));
        Assert.False(t.Engine.Database.GetGoogleCatalogue("example sans").Single().Installed);
    }

    private static HttpResponseMessage Text(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private static HttpResponseMessage Bytes(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
}

public class AdobeFontsTests
{
    private static string MakeSyncRoot(string root)
    {
        string sync = Path.Combine(root, "livetype");
        foreach (string d in new[] { "r", "w", "c" }) Directory.CreateDirectory(Path.Combine(sync, d));
        File.WriteAllBytes(Path.Combine(sync, "r", "101"), TestFont.Build("Adobe Example", "Bold", "AdobeExample-Bold"));
        File.WriteAllBytes(Path.Combine(sync, "w", "202"), TestFont.Build("Adobe Other", "Regular", "AdobeOther-Regular"));
        File.WriteAllText(Path.Combine(sync, "r", "999"), "not a font");
        File.WriteAllText(Path.Combine(sync, "c", "entitlements.xml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <typekitSyncState><fonts type="array">
              <font><id>101</id><properties><fullName>Example Pro Bold</fullName><familyName>Example Pro</familyName>
                <variationName>Bold</variationName><familyURL>https://fonts.adobe.com/fonts/example-pro</familyURL></properties></font>
            </fonts></typekitSyncState>
            """);
        return sync;
    }

    [Fact]
    public void Synced_fonts_appear_read_only_with_their_adobe_state()
    {
        string root = Path.Combine(Path.GetTempPath(), "wbfonts-tests", Guid.NewGuid().ToString("N"));
        using var t = new TestEngine(MakeSyncRoot(root));
        var refresh = t.Engine.AdobeFonts.Refresh();
        Assert.Equal((2, 3, 1), (refresh.Added, refresh.Total, refresh.Unreadable));

        var faces = t.Engine.Database.GetFaces(new FaceQuery { LibraryKind = LibraryKind.Adobe });
        var active = faces.Single(f => f.SourceId == "101");
        var appsOnly = faces.Single(f => f.SourceId == "202");
        Assert.Equal(("Example Pro", "Bold", ActivationMode.External, AdobeFontsSource.ActiveState),
            (active.Family, active.Style, active.Activation, active.ExternalState));
        Assert.Equal((ActivationMode.Inactive, AdobeFontsSource.AppsOnlyState), (appsOnly.Activation, appsOnly.ExternalState));
        Assert.All(faces, f => Assert.True(f.IsReadOnly));

        // WBFonts neither activates nor removes Adobe's fonts, and never copies them out.
        Assert.Equal(WBFonts.Core.Activation.ActivationProblem.ReadOnly,
            Assert.Single(t.Engine.Activation.Activate(new[] { appsOnly.Id }, ActivationMode.Temporary).Issues).Problem);
        Assert.Empty(t.Loader.Loaded);
        Assert.Equal(0, t.Engine.Library.Remove(faces.Select(f => f.Id).ToList()));
        Assert.Equal(0, t.Engine.Library.Export(faces.Select(f => f.Id).ToList(), Path.Combine(t.Root, "export")));
        Assert.True(File.Exists(active.FilePath));

        // When Creative Cloud deactivates a font, it leaves the library on the next refresh.
        File.Delete(active.FilePath);
        Assert.Equal(1, t.Engine.AdobeFonts.Refresh().Removed);
        Assert.Single(t.Engine.Database.GetFaces(new FaceQuery { LibraryKind = LibraryKind.Adobe }));
        Directory.Delete(root, true);
    }

    [Fact]
    public void An_adobe_font_active_on_the_system_blocks_a_same_named_managed_font()
    {
        string root = Path.Combine(Path.GetTempPath(), "wbfonts-tests", Guid.NewGuid().ToString("N"));
        using var t = new TestEngine(MakeSyncRoot(root));
        t.Engine.AdobeFonts.Refresh();
        string mine = TestFont.Write(t.Fonts, "mine.ttf", "Adobe Example", "Bold", "AdobeExample-Bold", version: "Version 0.5");
        var lib = t.Engine.EnsureDefaultLibrary();
        var ids = t.Engine.Library.Import(lib.Id, new[] { mine }, copyToVault: false).FaceIds;
        var result = t.Engine.Activation.Activate(ids, ActivationMode.Temporary, replaceConflicts: true);
        Assert.Equal(WBFonts.Core.Activation.ActivationProblem.ConflictsWithExternalFont, Assert.Single(result.Issues).Problem);
        Directory.Delete(root, true);
    }

    [Fact]
    public void A_machine_without_creative_cloud_simply_has_no_adobe_fonts()
    {
        using var t = new TestEngine();
        Assert.False(t.Engine.AdobeFonts.IsAvailable);
        Assert.Equal(0, t.Engine.AdobeFonts.Refresh().Total);
    }
}

public class MonotypeImportTests
{
    private static string MakeVault(string root)
    {
        string vault = Path.Combine(root, "Test.fontvault");
        string fontDir = Path.Combine(vault, "SA", "l", "TT", "--", "ALPHA-REGULAR", "1.000", "1", "CROSSPLATFORM");
        TestFont.Write(fontDir, "ALPHA-REGULAR.TTF", "Alpha");
        TestFont.Write(fontDir, "BETA-REGULAR.TTF", "Beta");
        TestFont.Write(fontDir, "GOOGLE-REGULAR.TTF", "Googly");
        string rel = Path.GetRelativePath(vault, fontDir).ToUpperInvariant();
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(vault, "SuitcaseFusion.db"), Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            CREATE TABLE FontWorkgroup(id INTEGER PRIMARY KEY, name TEXT, type TEXT, serverType TEXT, deleted_at TEXT);
            CREATE TABLE FontFace(id INTEGER PRIMARY KEY, postscript_name TEXT, fontLocation TEXT);
            CREATE TABLE AssetFile(id INTEGER PRIMARY KEY, local_path TEXT, deleted INTEGER);
            CREATE TABLE FontFaceFile(FontFace_id INTEGER, AssetFile_id INTEGER);
            CREATE TABLE FontFaceWorkgroup(FontFace_id INTEGER, FontWorkgroup_id INTEGER);
            CREATE TABLE FontSet(id INTEGER PRIMARY KEY, parentSet_id INTEGER, workgroup_id INTEGER, name TEXT, appIdentifier TEXT, type INTEGER);
            CREATE TABLE FontFaceSet(FontFace_id INTEGER, FontSet_id INTEGER);
            CREATE TABLE Favorite(FontFace_id INTEGER, is_favorite INTEGER);
            CREATE TABLE FontClassification(id INTEGER PRIMARY KEY, value TEXT);
            CREATE TABLE FontFaceClassification(FontFace_id INTEGER, FontClassification_id INTEGER);
            INSERT INTO FontWorkgroup VALUES (1,'System Fonts (LOCALIZE ME)','4',NULL,NULL),(2,'Fonts','10',NULL,NULL),(3,'Google Library (LOCALIZE ME)','10','google',NULL);
            INSERT INTO FontFace VALUES (10,'Alpha-Regular','1'),(11,'Beta-Regular','1'),(12,'Googly-Regular','1'),(13,'Arial','8'),(14,'Lost-Regular','1');
            INSERT INTO AssetFile VALUES (10,'{rel}\ALPHA-REGULAR.TTF',0),(11,'{rel}\BETA-REGULAR.TTF',0),(12,'{rel}\GOOGLE-REGULAR.TTF',0),
                                         (13,'C:\WINDOWS\FONTS\ARIAL.TTF',0),(14,'{rel}\LOST-REGULAR.TTF',0);
            INSERT INTO FontFaceFile VALUES (10,10),(11,11),(12,12),(13,13),(14,14);
            INSERT INTO FontFaceWorkgroup VALUES (10,2),(11,2),(12,3),(13,1),(14,2);
            INSERT INTO FontSet VALUES (1,NULL,1,'System','',6),(2,NULL,2,'Clients','',0),(3,2,2,'Acme','',0);
            INSERT INTO FontFaceSet VALUES (10,3),(11,2),(13,1);
            INSERT INTO Favorite VALUES (11,1),(10,0);
            INSERT INTO FontClassification VALUES (1,'None'),(2,'Slab serif');
            INSERT INTO FontFaceClassification VALUES (10,2),(11,1);
            """;
        cmd.ExecuteNonQuery();
        return vault;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Libraries_sets_favourites_and_fonts_come_across(bool copy)
    {
        using var t = new TestEngine();
        string vault = MakeVault(t.Root);
        var r = t.Engine.MonotypeImporter.Import(vault, copy);
        SqliteConnection.ClearAllPools();
        Assert.Equal((2, 2, 3, 3, 1, 1), (r.Libraries, r.Sets, r.Files, r.Faces, r.Favorites, r.MissingFiles));

        var db = t.Engine.Database;
        var fonts = db.GetLibraries().Single(l => l.Name == "Fonts");
        var faces = db.GetFaces(new FaceQuery { LibraryId = fonts.Id });
        Assert.Equal(new[] { "Alpha", "Beta" }, faces.Select(f => f.Family));
        Assert.All(faces, f => Assert.Equal(copy ? StorageKind.Vault : StorageKind.InPlace, f.Storage));
        Assert.All(faces, f => Assert.Equal(copy, f.FilePath.StartsWith(t.Engine.VaultFolder, StringComparison.OrdinalIgnoreCase)));
        Assert.Equal("Googly", Assert.Single(db.GetFaces(new FaceQuery { LibraryKind = LibraryKind.Google })).Family);

        var sets = db.GetSets(fonts.Id);
        var clients = sets.Single(s => s.Name == "Clients");
        var acme = sets.Single(s => s.Name == "Acme");
        Assert.Equal(clients.Id, acme.ParentId);
        Assert.Equal(2, db.GetFaces(new FaceQuery { SetId = clients.Id }).Count);
        Assert.Equal("Alpha", Assert.Single(db.GetFaces(new FaceQuery { SetId = acme.Id })).Family);
        Assert.Equal("Beta", Assert.Single(db.GetFaces(new FaceQuery { Favorite = true })).Family);
        Assert.Equal("Slab serif", faces.Single(f => f.Family == "Alpha").Classification);

        // Importing again adds nothing, and the Monotype vault itself is untouched.
        var again = t.Engine.MonotypeImporter.Import(vault, copy);
        Assert.Equal((0, 0), (again.Files, again.Sets));
        Assert.Equal(3, Directory.GetFiles(vault, "*.TTF", SearchOption.AllDirectories).Length);
    }
}
