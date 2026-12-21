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
          {"family":"Example Sans","category":"Sans Serif","fonts":{"700":{},"400i":{},"400":{}},"subsets":["menu","latin","greek"],
           "axes":[{"tag":"wght","min":100.0,"max":900.0}],"designers":["Ann Example","Bo Type"],"popularity":2,"lastModified":"2026-01-01",
           "dateAdded":"2020-05-01"},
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
    public void Catalogue_keeps_each_familys_styles_designers_and_axes()
    {
        var sans = GoogleFontsSource.ParseCatalogue(Catalogue).Single(f => f.Family == "Example Sans");
        Assert.Equal(new[] { "400", "400i", "700" }, sans.StyleKeys);
        Assert.Equal("Ann Example, Bo Type", sans.Designers);
        Assert.Equal("wght 100–900", sans.Axes);
        Assert.Equal("2020-05-01", sans.DateAdded);
        Assert.Equal("400", sans.RegularStyle);
        Assert.Equal(new[] { "Regular", "Italic", "Bold" }, sans.StyleKeys.Select(GoogleFamily.StyleName));
        Assert.Equal("ExtraBold Italic", GoogleFamily.StyleName("800i"));

        using var t = new TestEngine();
        t.Engine.Database.ReplaceGoogleCatalogue(GoogleFontsSource.ParseCatalogue(Catalogue));
        var stored = t.Engine.Database.GetGoogleCatalogue("Example Sans").Single();
        Assert.Equal((sans.Styles, sans.Designers, sans.Axes, sans.DateAdded), (stored.Styles, stored.Designers, stored.Axes, stored.DateAdded));
    }

    [Fact]
    public void An_older_catalogue_gets_the_new_google_columns_and_fetches_the_catalogue_again()
    {
        using var t = new TestEngine();
        string file = Path.Combine(t.Root, "old.wbfonts");
        using (var db = new WBFonts.Core.Data.Database(file)) db.SetSetting("google.catalogue.refreshed", "2026-11-01T00:00:00Z");
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                DROP TABLE google_family;
                CREATE TABLE google_family(family TEXT PRIMARY KEY COLLATE NOCASE, category TEXT NOT NULL, style_count INTEGER NOT NULL,
                    subsets TEXT NOT NULL, popularity INTEGER NOT NULL, last_modified TEXT NOT NULL, is_variable INTEGER NOT NULL DEFAULT 0) WITHOUT ROWID;
                INSERT INTO google_family VALUES('Old Sans','Sans Serif',2,'latin',5,'2024-01-01',0);
                PRAGMA user_version=5;
                """;
            cmd.ExecuteNonQuery();
        }
        using (var db = new WBFonts.Core.Data.Database(file))
        {
            Assert.Equal("", db.GetGoogleCatalogue("Old Sans").Single().Styles);
            Assert.Null(db.GetSetting("google.catalogue.refreshed"));
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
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
        Assert.Equal(1, t.Engine.Database.CountAvailableGoogleFamilies(""));
        Assert.Equal(0, t.Engine.Database.CountAvailableGoogleFamilies(" example sans "));
        Assert.Equal(0, t.Engine.Database.CountAvailableGoogleFamilies("%"));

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
    public void Deactivating_in_Adobe_Fonts_opens_each_family_page_once()
    {
        string root = Path.Combine(Path.GetTempPath(), "wbfonts-tests", Guid.NewGuid().ToString("N"));
        string sync = MakeSyncRoot(root);
        File.WriteAllBytes(Path.Combine(sync, "r", "102"), TestFont.Build("Adobe Example", "Black", "AdobeExample-Black", filler: 2));
        File.WriteAllBytes(Path.Combine(sync, "r", "303"), TestFont.Build("Adobe Evil", "Regular", "AdobeEvil-Regular", filler: 3));
        string manifest = Path.Combine(sync, "c", "entitlements.xml");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("</fonts>", """
              <font><id>102</id><properties><familyName>Example Pro</familyName><variationName>Black</variationName>
                <familyURL>https://fonts.adobe.com/fonts/example-pro</familyURL></properties></font>
              <font><id>303</id><properties><familyName>Evil</familyName><familyURL>https://fonts.adobe.com.example.net/x</familyURL></properties></font>
            </fonts>
            """));
        using var t = new TestEngine(sync);
        t.Engine.AdobeFonts.Refresh();
        var faces = t.Engine.Database.GetFaces(new FaceQuery { LibraryKind = LibraryKind.Adobe }).OrderBy(f => f.SourceId).ToList();

        var pages = t.Engine.AdobeFonts.FamilyPages(faces);

        // Two styles of one family open its page once; a font with no page, or a page off fonts.adobe.com, gets My Adobe Fonts.
        Assert.Equal(new[] { "https://fonts.adobe.com/fonts/example-pro", AdobeFontsSource.MyFontsPage }, pages.Select(p => p.Url));
        Assert.Equal("Example Pro", pages[0].Family);
        Assert.False(AdobeFontsSource.IsAdobeFontsUrl("http://fonts.adobe.com/fonts/x"));
        Assert.False(AdobeFontsSource.IsAdobeFontsUrl("https://evil@fonts.adobe.com/x"));
        Assert.True(AdobeFontsSource.IsAdobeFontsUrl("https://fonts.adobe.com/fonts/proxima-nova"));
    }

    [Fact]
    public void Synced_fonts_appear_read_only_with_their_adobe_state()
    {
        string root = Path.Combine(Path.GetTempPath(), "wbfonts-tests", Guid.NewGuid().ToString("N"));
        using var t = new TestEngine(MakeSyncRoot(root));
        var refresh = t.Engine.AdobeFonts.Refresh();
        Assert.Equal((2, 3, 1), (refresh.Added, refresh.Total, refresh.Unreadable));
        Assert.True(refresh.Changed);
        Assert.False(t.Engine.AdobeFonts.Refresh().Changed);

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

public class GooglePreviewTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Css(string url) => new(System.Net.HttpStatusCode.OK)
    {
        Content = new StringContent("@font-face {\n  font-family: 'X';\n  src: url(" + url + ") format('truetype');\n}\n"),
    };

    [Fact]
    public async Task A_sample_is_fetched_once_for_the_letters_of_the_text_and_kept()
    {
        using var t = new TestEngine();
        byte[] font = TestFont.Build("Example Sans");
        var handler = new Handler(r => r.RequestUri!.Host == "fonts.googleapis.com"
            ? Css("https://fonts.gstatic.com/l/font?kit=abc")
            : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(font) });
        var previews = new WBFonts.Core.Sources.GooglePreviews(t.Root, handler);

        string? path = await previews.GetAsync("Example Sans", "Quiet ideas");
        Assert.NotNull(path);
        Assert.True(File.Exists(path));
        Assert.Contains("family=Example+Sans", handler.Requests[0]);
        Assert.Contains("text=", handler.Requests[0]);
        // The same letters in another order use the same sample, without asking Google again.
        Assert.Equal(path, await previews.GetAsync("Example Sans", "ideas Quiet"));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(path, previews.Cached("Example Sans", "Quiet ideas"));
        Assert.Equal(1, previews.Usage().Files);

        Assert.True(previews.Clear() > 0);
        Assert.Null(previews.Cached("Example Sans", "Quiet ideas"));
    }

    [Fact]
    public async Task Only_fonts_from_Google_are_kept()
    {
        using var t = new TestEngine();
        var handler = new Handler(r => r.RequestUri!.Host == "fonts.googleapis.com"
            ? Css("https://example.com/evil.ttf")
            : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[100]) });
        var previews = new WBFonts.Core.Sources.GooglePreviews(t.Root, handler);
        Assert.Null(await previews.GetAsync("Example Sans", "Quiet"));
        Assert.Single(handler.Requests); // never fetched from elsewhere
        Assert.True(previews.HasFailed("Example Sans", "Quiet"));
    }

    [Fact]
    public async Task Something_that_is_not_a_font_is_not_kept()
    {
        using var t = new TestEngine();
        var handler = new Handler(r => r.RequestUri!.Host == "fonts.googleapis.com"
            ? Css("https://fonts.gstatic.com/l/font?kit=abc")
            : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("<html>not a font</html>") });
        var previews = new WBFonts.Core.Sources.GooglePreviews(t.Root, handler);
        Assert.Null(await previews.GetAsync("Example Sans", "Quiet"));
        Assert.Equal(0, previews.Usage().Files);
    }

    [Fact]
    public async Task A_style_is_asked_for_by_weight_and_slope_and_kept_apart()
    {
        using var t = new TestEngine();
        byte[] font = TestFont.Build("Example Sans");
        var handler = new Handler(r => r.RequestUri!.Host == "fonts.googleapis.com"
            ? Css("https://fonts.gstatic.com/l/font?kit=abc")
            : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(font) });
        var previews = new WBFonts.Core.Sources.GooglePreviews(t.Root, handler);
        string? bold = await previews.GetAsync("Example Sans", "Quiet", "700i");
        Assert.Contains("family=Example+Sans:ital,wght@1,700", handler.Requests[0]);
        string? regular = await previews.GetAsync("Example Sans", "Quiet", "400");
        Assert.DoesNotContain(":ital", handler.Requests[2]); // the regular style is the family's default
        Assert.NotEqual(bold, regular);
        Assert.Equal(regular, previews.Cached("Example Sans", "Quiet"));
    }

    [Fact]
    public void Characters_are_distinct_and_capped()
    {
        Assert.Equal(" Qeitu", WBFonts.Core.Sources.GooglePreviews.Characters("Quiet Quiet\n"));
        Assert.True(WBFonts.Core.Sources.GooglePreviews.Characters(new string(Enumerable.Range(0x100, 500).Select(c => (char)c).ToArray())).Length
                    <= WBFonts.Core.Sources.GooglePreviews.MaxCharacters);
    }
}
