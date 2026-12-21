using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;

namespace WBFonts.Tests;

public class FontReaderTests
{
    [Fact]
    public void Reads_names_and_metrics_from_a_truetype_file()
    {
        var face = Assert.Single(FontReader.ReadBytes(TestFont.Build("Example Sans", "Bold Italic", weight: 700, italic: true), "x.ttf"));
        Assert.Equal("Example Sans", face.Family);
        Assert.Equal("Bold Italic", face.Style);
        Assert.Equal("ExampleSans-BoldItalic", face.PostScriptName);
        Assert.Equal("1.000", face.Version);
        Assert.Equal("Test Foundry", face.Foundry);
        Assert.Equal(700, face.Weight);
        Assert.True(face.IsItalic);
        Assert.Equal(3, face.GlyphCount);
        Assert.Equal(FontFormat.TrueType, face.Format);
        Assert.Equal((0x41, 0x5A), Assert.Single(face.UnicodeRanges));
    }

    [Fact]
    public void Fingerprint_follows_content_not_file_name()
    {
        byte[] a = TestFont.Build("Example", version: "Version 1.000");
        byte[] b = TestFont.Build("Example", version: "Version 2.000");
        string fa = FontReader.ReadBytes(a, "one.ttf")[0].Fingerprint;
        Assert.Equal(fa, FontReader.ReadBytes(a, "renamed-copy.ttf")[0].Fingerprint);
        Assert.NotEqual(fa, FontReader.ReadBytes(b, "one.ttf")[0].Fingerprint);
        Assert.Equal(32, fa.Length);
    }

    [Fact]
    public void Rejects_files_that_are_not_fonts()
    {
        Assert.Throws<FontParseException>(() => FontReader.ReadBytes(new byte[64], "empty.ttf"));
        Assert.Throws<FontParseException>(() => FontReader.ReadBytes("this is a text file, not a font"u8.ToArray(), "notes.ttf"));
        byte[] truncated = TestFont.Build("Example")[..90];
        Assert.Throws<FontParseException>(() => FontReader.ReadBytes(truncated, "cut.ttf"));
    }

    [Fact]
    public void Mac_roman_table_is_complete() => Assert.Equal(128, FontReader.MacRomanHigh.Length);

    [Fact]
    public void Reads_installed_windows_fonts_including_collections()
    {
        string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string arial = Path.Combine(fonts, "arial.ttf"), cambria = Path.Combine(fonts, "cambria.ttc");
        if (File.Exists(arial))
        {
            var face = Assert.Single(FontReader.ReadFile(arial));
            Assert.Equal("ArialMT", face.PostScriptName);
            Assert.Equal("Arial", face.Family);
            Assert.True(face.GlyphCount > 1000);
        }
        if (File.Exists(cambria))
        {
            var faces = FontReader.ReadFile(cambria);
            Assert.True(faces.Count >= 2);
            Assert.All(faces, f => Assert.True(f.IsCollection));
            Assert.Equal(faces.Count, faces.Select(f => f.Fingerprint).Distinct().Count());
        }
    }

    [Fact]
    public void Type1_activation_uses_metrics_and_outline_together() =>
        Assert.Equal(@"C:\f\a.pfm|C:\f\a.pfb", ActivationService.ActivationString(@"C:\f\a.pfb", @"C:\f\a.pfm"));
}

public class LibraryTests
{
    [Fact]
    public void Importing_into_the_vault_copies_and_leaves_the_original()
    {
        using var t = new TestEngine();
        string source = TestFont.Write(t.Fonts, "example.ttf", "Example");
        var lib = t.Engine.EnsureDefaultLibrary();
        var result = t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: true);
        Assert.Equal((1, 1, 0), (result.FilesAdded, result.FacesAdded, result.AlreadyPresent));
        var face = Assert.Single(t.Engine.Database.GetFaces(new FaceQuery { LibraryId = lib.Id }));
        Assert.Equal(StorageKind.Vault, face.Storage);
        Assert.StartsWith(t.Engine.VaultFolder, face.FilePath);
        Assert.True(File.Exists(face.FilePath));
        Assert.True(File.Exists(source));

        // The same font again, under another file name, is recognised rather than duplicated.
        File.Copy(source, Path.Combine(t.Fonts, "copy of example.ttf"));
        var again = t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: true);
        Assert.Equal((0, 2), (again.FilesAdded, again.AlreadyPresent));
        // ...and named, so a folder dropped again can still be put in a set.
        Assert.Equal(new[] { face.Id }, again.ExistingFaceIds);
        Assert.Empty(again.FaceIds);
    }

    [Fact]
    public void Removing_forgets_fonts_and_never_deletes_their_files()
    {
        using var t = new TestEngine();
        string inPlace = TestFont.Write(t.Fonts, "kept.ttf", "Kept");
        string toVault = TestFont.Write(Path.Combine(t.Root, "other"), "copied.ttf", "Copied");
        var lib = t.Engine.EnsureDefaultLibrary();
        t.Engine.Library.Import(lib.Id, new[] { inPlace }, copyToVault: false);
        t.Engine.Library.Import(lib.Id, new[] { toVault }, copyToVault: true);
        var faces = t.Engine.Database.GetFaces(new FaceQuery { LibraryId = lib.Id });
        string vaultCopy = faces.Single(f => f.Storage == StorageKind.Vault).FilePath;

        Assert.Equal(2, t.Engine.Library.Remove(faces.Select(f => f.Id).ToList()));
        Assert.True(File.Exists(vaultCopy));
        Assert.True(File.Exists(inPlace));
        Assert.True(File.Exists(toVault));
        Assert.Empty(t.Engine.Database.GetFaces(new FaceQuery { LibraryId = lib.Id }));
    }

    [Fact]
    public void Unreadable_files_are_reported_and_skipped()
    {
        using var t = new TestEngine();
        Directory.CreateDirectory(t.Fonts);
        File.WriteAllText(Path.Combine(t.Fonts, "broken.ttf"), "not a font");
        TestFont.Write(t.Fonts, "good.ttf", "Good");
        var result = t.Engine.Library.Import(t.Engine.EnsureDefaultLibrary().Id, new[] { t.Fonts }, copyToVault: false);
        Assert.Equal(1, result.FilesAdded);
        Assert.EndsWith("broken.ttf", Assert.Single(result.Skipped).Path);
    }

    [Fact]
    public void Search_sets_favourites_and_duplicates_filter_the_list()
    {
        using var t = new TestEngine();
        var db = t.Engine.Database;
        var lib = t.Engine.EnsureDefaultLibrary();
        TestFont.Write(t.Fonts, "a.ttf", "Alpha Sans", "Regular");
        TestFont.Write(t.Fonts, "b.ttf", "Alpha Sans", "Bold");
        TestFont.Write(t.Fonts, "c.ttf", "Beta Serif", "Regular");
        TestFont.Write(t.Fonts, "c2.ttf", "Beta Serif", "Regular", version: "Version 2.000"); // same PostScript name, newer
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: false);

        Assert.Equal(2, db.GetFaces(new FaceQuery { Text = "alpha" }).Count);
        Assert.Single(db.GetFaces(new FaceQuery { Text = "alpha bold" }));
        Assert.Equal(2, db.GetFaces(new FaceQuery { DuplicatesOnly = true }).Count);
        Assert.Empty(db.GetFaces(new FaceQuery { Text = "%" })); // wildcard characters are matched literally
        Assert.Empty(db.GetFaces(new FaceQuery { Text = "_" }));

        var parent = db.CreateSet(lib.Id, "Client");
        var child = db.CreateSet(lib.Id, "Campaign", parent.Id);
        var alpha = db.GetFaces(new FaceQuery { Text = "alpha" });
        db.AddFacesToSet(child.Id, new[] { alpha[0].Id });
        Assert.Single(db.GetFaces(new FaceQuery { SetId = parent.Id }));
        Assert.Empty(db.GetFaces(new FaceQuery { SetId = parent.Id, IncludeChildSets = false }));

        db.SetFavorite(new[] { alpha[1].Id }, true);
        db.AddTag(new[] { alpha[1].Id }, "headline");
        Assert.Equal(alpha[1].Id, Assert.Single(db.GetFaces(db.GetSmartSets().Single(s => s.Name == "Favorites").Query)).Id);
        Assert.Single(db.GetFaces(new FaceQuery { Tag = "Headline" }));
        Assert.Single(db.GetFaces(new FaceQuery { Text = "headline" }));
        var ids = alpha.Select(f => f.Id).ToArray();
        Assert.Empty(db.GetCommonTags(ids));
        db.AddTag(ids, "shared");
        Assert.Equal("shared", Assert.Single(db.GetCommonTags(ids)));
        Assert.Empty(db.GetCommonTags(Array.Empty<long>()));
    }

    [Fact]
    public void Missing_files_are_flagged_by_verification()
    {
        using var t = new TestEngine();
        string path = TestFont.Write(t.Fonts, "gone.ttf", "Gone");
        t.Engine.Library.Import(t.Engine.EnsureDefaultLibrary().Id, new[] { path }, copyToVault: false);
        File.Delete(path);
        Assert.Equal(1, t.Engine.Library.VerifyFiles());
        Assert.Single(t.Engine.Database.GetFaces(new FaceQuery { ProblemsOnly = true }));
    }
}

public class ActivationTests
{
    private static (TestEngine T, IReadOnlyList<FaceRow> Faces) Setup(params (string File, string Family, string Version)[] fonts)
    {
        var t = new TestEngine();
        foreach (var f in fonts) TestFont.Write(t.Fonts, f.File, f.Family, version: f.Version);
        var lib = t.Engine.EnsureDefaultLibrary();
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: false);
        return (t, t.Engine.Database.GetFaces(new FaceQuery { LibraryId = lib.Id }));
    }

    [Fact]
    public void Activating_loads_the_file_records_the_mode_and_announces_the_change()
    {
        var (t, faces) = Setup(("a.ttf", "Alpha", "Version 1.000"));
        using var _ = t;
        var result = t.Engine.Activation.Activate(new[] { faces[0].Id }, ActivationMode.Temporary);
        Assert.True(result.Succeeded);
        Assert.Equal(1, t.Loader.Loaded[faces[0].FilePath]);
        Assert.Equal(1, t.Loader.Broadcasts);
        Assert.Equal(ActivationMode.Temporary, t.Engine.Database.GetFace(faces[0].Id)!.Activation);

        // Promoting to permanent must not load the file a second time.
        t.Engine.Activation.Activate(new[] { faces[0].Id }, ActivationMode.Permanent);
        Assert.Equal(1, t.Loader.Loaded[faces[0].FilePath]);
        Assert.Equal(ActivationMode.Permanent, t.Engine.Database.GetFace(faces[0].Id)!.Activation);

        t.Engine.Activation.Deactivate(new[] { faces[0].Id });
        Assert.Empty(t.Loader.Loaded);
        Assert.Equal(ActivationMode.Inactive, t.Engine.Database.GetFace(faces[0].Id)!.Activation);
    }

    [Fact]
    public void A_second_version_of_an_active_font_is_refused_unless_replacing()
    {
        var (t, faces) = Setup(("v1.ttf", "Alpha", "Version 1.000"), ("v2.ttf", "Alpha", "Version 2.000"));
        using var _ = t;
        var v1 = faces.Single(f => f.Version == "1.000");
        var v2 = faces.Single(f => f.Version == "2.000");
        t.Engine.Activation.Activate(new[] { v1.Id }, ActivationMode.Temporary);

        var refused = t.Engine.Activation.Activate(new[] { v2.Id }, ActivationMode.Temporary);
        Assert.Equal(ActivationProblem.ConflictsWithActiveFont, Assert.Single(refused.Issues).Problem);
        Assert.False(t.Loader.Loaded.ContainsKey(v2.FilePath));

        var replaced = t.Engine.Activation.Activate(new[] { v2.Id }, ActivationMode.Temporary, replaceConflicts: true);
        Assert.True(replaced.Succeeded);
        Assert.False(t.Loader.Loaded.ContainsKey(v1.FilePath));
        Assert.True(t.Loader.Loaded.ContainsKey(v2.FilePath));
        Assert.Equal(ActivationMode.Inactive, t.Engine.Database.GetFace(v1.Id)!.Activation);
    }

    [Fact]
    public void A_clash_with_a_windows_or_adobe_font_is_never_overridden()
    {
        var (t, faces) = Setup(("mine.ttf", "Alpha", "Version 1.000"));
        using var _ = t;
        string installed = TestFont.Write(Path.Combine(t.Root, "win"), "alpha.ttf", "Alpha", version: "Version 9.000");
        var system = t.Engine.Database.GetOrCreateServiceLibrary(LibraryKind.System, "Windows Fonts");
        t.Engine.Database.AddFile(system.Id, FontReader.ReadFile(installed), StorageKind.System, ActivationMode.External);

        var result = t.Engine.Activation.Activate(new[] { faces[0].Id }, ActivationMode.Permanent, replaceConflicts: true);
        Assert.Equal(ActivationProblem.ConflictsWithExternalFont, Assert.Single(result.Issues).Problem);
        Assert.Empty(t.Loader.Loaded);
    }

    [Fact]
    public void Missing_and_refused_files_are_reported_not_marked_active()
    {
        var (t, faces) = Setup(("a.ttf", "Alpha", "Version 1.000"), ("b.ttf", "Beta", "Version 1.000"));
        using var _ = t;
        var alpha = faces.Single(f => f.Family == "Alpha");
        var beta = faces.Single(f => f.Family == "Beta");
        File.Delete(alpha.FilePath);
        t.Loader.Refuse.Add(beta.FilePath);
        var result = t.Engine.Activation.Activate(faces.Select(f => f.Id).ToList(), ActivationMode.Temporary);
        Assert.Equal(new[] { ActivationProblem.FileMissing, ActivationProblem.LoadFailed }, result.Issues.Select(i => i.Problem).OrderBy(p => p));
        Assert.All(t.Engine.Database.GetFaces(new FaceQuery()), f => Assert.False(f.IsActive));
        Assert.True(t.Engine.Database.GetFace(alpha.Id)!.Missing);
        Assert.Equal(0, t.Loader.Broadcasts);
    }

    [Fact]
    public void Session_restore_reports_missing_and_refused_files_and_keeps_the_rest_active()
    {
        var (t, faces) = Setup(("a.ttf", "Alpha", "Version 1.000"), ("b.ttf", "Beta", "Version 1.000"),
            ("c.ttf", "Gamma", "Version 1.000"));
        using var _ = t;
        var activation = t.Engine.Activation;
        Assert.True(activation.Activate(faces.Select(f => f.Id).ToList(), ActivationMode.Permanent).Succeeded);
        t.Loader.Loaded.Clear();
        t.Session.IsMarked = false;
        File.Delete(faces.Single(f => f.Family == "Alpha").FilePath);
        t.Loader.Refuse.Add(faces.Single(f => f.Family == "Beta").FilePath);
        var result = activation.RestoreSession();
        Assert.Equal(1, result.FilesChanged);
        Assert.Equal(new[] { ActivationProblem.FileMissing, ActivationProblem.LoadFailed }, result.Issues.Select(i => i.Problem).OrderBy(p => p));
        Assert.Equal("Gamma", Assert.Single(t.Engine.Database.GetFaces(new FaceQuery { Active = true })).Family);
    }

    [Fact]
    public void A_new_sign_in_drops_temporary_fonts_and_reloads_permanent_ones()
    {
        var (t, faces) = Setup(("a.ttf", "Alpha", "Version 1.000"), ("b.ttf", "Beta", "Version 1.000"));
        using var _ = t;
        var alpha = faces.Single(f => f.Family == "Alpha");
        var beta = faces.Single(f => f.Family == "Beta");
        t.Engine.Activation.Activate(new[] { alpha.Id }, ActivationMode.Temporary);
        t.Engine.Activation.Activate(new[] { beta.Id }, ActivationMode.Permanent);

        // Simulate signing out: Windows forgets every session font.
        t.Loader.Loaded.Clear();
        t.Session.IsMarked = false;
        var restored = t.Engine.Activation.RestoreSession();
        Assert.True(restored.Succeeded);
        Assert.Equal(new[] { beta.FilePath }, t.Loader.Loaded.Keys);
        Assert.Equal(ActivationMode.Inactive, t.Engine.Database.GetFace(alpha.Id)!.Activation);
        Assert.Equal(ActivationMode.Permanent, t.Engine.Database.GetFace(beta.Id)!.Activation);

        // Starting again in the same session must not load anything twice.
        t.Engine.Activation.RestoreSession();
        Assert.Equal(1, t.Loader.Loaded[beta.FilePath]);
    }
}

public class SmartSetScopeTests
{
    [Fact]
    public void Built_in_smart_sets_and_all_counts_include_windows_and_adobe_fonts()
    {
        using var t = new TestEngine();
        var db = t.Engine.Database;
        var system = db.GetOrCreateServiceLibrary(LibraryKind.System, "Windows Fonts");
        string path = TestFont.Write(t.Fonts, "win.ttf", "Window Sans");
        File.SetCreationTimeUtc(path, DateTime.UtcNow.AddYears(-2));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddYears(-2));
        db.AddFile(system.Id, FontReader.ReadFile(path), StorageKind.System, ActivationMode.External);

        Assert.Single(db.GetFaces(db.GetSmartSets().Single(s => s.Name == "Active fonts").Query));
        // Dated by when the file arrived on this PC, not when WBFonts first read it.
        Assert.Empty(db.GetFaces(db.GetSmartSets().Single(s => s.Name == "Recently added").Query));
        Assert.Equal((1, 1), (db.GetCounts(managedOnly: false).Faces, db.GetCounts(managedOnly: false).Active));
        Assert.Equal(0, db.GetCounts().Faces); // the default still counts only fonts held in libraries
    }

    [Fact]
    public void Opening_an_older_catalogue_widens_its_built_in_smart_sets()
    {
        using var t = new TestEngine();
        string file = Path.Combine(t.Root, "old.wbfonts");
        using (var db = new Database(file))
        {
            db.AddSmartSet("Mine", new FaceQuery { ManagedOnly = true });
            using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file};Pooling=False");
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """UPDATE smart_set SET query='{"Active":true,"ManagedOnly":true}' WHERE builtin=1 AND name='Active fonts'; PRAGMA user_version=2;""";
            cmd.ExecuteNonQuery();
        }
        using (var db = new Database(file))
        {
            var sets = db.GetSmartSets();
            Assert.DoesNotContain(sets, s => s.BuiltIn && s.Query.ManagedOnly);
            Assert.True(sets.Single(s => s.Name == "Active fonts").Query.Active);
            Assert.True(sets.Single(s => s.Name == "Mine").Query.ManagedOnly); // the user's own sets are left as saved
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}

public class SearchFieldTests
{
    [Fact]
    public void A_search_can_be_limited_to_one_field()
    {
        using var t = new TestEngine();
        var db = t.Engine.Database;
        var lib = t.Engine.EnsureDefaultLibrary();
        TestFont.Write(t.Fonts, "a.ttf", "Bold Sans", "Regular");
        TestFont.Write(t.Fonts, "b.ttf", "Quiet Serif", "Bold");
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: false);
        var serif = db.GetFaces(new FaceQuery { Text = "quiet" }).Single();
        db.SetComment(serif.Id, "for the spring issue");
        db.AddTag(new[] { serif.Id }, "magazine");

        var saved = new FaceQuery { Text = "magazine", SearchIn = SearchField.Tags };
        Assert.Equal(serif.Id, db.GetFaces(saved, "bold", SearchField.Style).Single().Id);
        Assert.Empty(db.GetFaces(saved, "bold", SearchField.Family));
        Assert.Equal(2, db.GetFaces(new FaceQuery { Text = "bold" }).Count);
        Assert.Equal("Bold Sans", db.GetFaces(new FaceQuery { Text = "bold", SearchIn = SearchField.Family }).Single().Family);
        Assert.Equal("Quiet Serif", db.GetFaces(new FaceQuery { Text = "bold", SearchIn = SearchField.Style }).Single().Family);
        Assert.Single(db.GetFaces(new FaceQuery { Text = "spring", SearchIn = SearchField.Notes }));
        Assert.Empty(db.GetFaces(new FaceQuery { Text = "spring", SearchIn = SearchField.Family }));
        Assert.Single(db.GetFaces(new FaceQuery { Text = "magazine", SearchIn = SearchField.Tags }));
        Assert.Equal(2, db.GetFaces(new FaceQuery { Text = "truetype", SearchIn = SearchField.Type }).Count);
    }
}

public class PlaceTests
{
    [Fact]
    public void Fonts_dropped_on_a_set_of_another_library_move_there_and_join_the_set()
    {
        using var t = new TestEngine();
        var db = t.Engine.Database;
        var from = t.Engine.EnsureDefaultLibrary();
        var to = db.CreateLibrary("Studio");
        TestFont.Write(t.Fonts, "a.ttf", "Alpha Sans");
        TestFont.Write(t.Fonts, "b.ttf", "Beta Serif");
        t.Engine.Library.Import(from.Id, new[] { t.Fonts }, copyToVault: false);
        var faces = db.GetFaces(new FaceQuery { LibraryId = from.Id });
        var oldSet = db.CreateSet(from.Id, "Old");
        db.AddFacesToSet(oldSet.Id, faces.Select(f => f.Id).ToList());
        var set = db.CreateSet(to.Id, "Headlines");

        var result = t.Engine.Library.Place(faces.Select(f => f.Id).ToList(), to.Id, set.Id);

        Assert.Equal(new PlaceResult(Moved: 2, Linked: 0, AddedToSet: 2), result);
        Assert.Equal(2, db.GetFaces(new FaceQuery { LibraryId = to.Id }).Count);
        Assert.Equal(2, db.GetFaces(new FaceQuery { SetId = set.Id }).Count);
        Assert.Empty(db.GetFaces(new FaceQuery { SetId = oldSet.Id })); // a set holds only its own library's fonts

        // Dropping them on the library they are already in changes nothing.
        Assert.False(t.Engine.Library.Place(faces.Select(f => f.Id).ToList(), to.Id).Changed);
    }

    [Fact]
    public void Copying_fonts_from_another_library_links_them_and_leaves_them_where_they_are()
    {
        using var t = new TestEngine();
        var db = t.Engine.Database;
        var from = t.Engine.EnsureDefaultLibrary();
        var to = db.CreateLibrary("Studio");
        TestFont.Write(t.Fonts, "a.ttf", "Alpha Sans");
        t.Engine.Library.Import(from.Id, new[] { t.Fonts }, copyToVault: false);
        var ids = db.GetFaces(new FaceQuery { LibraryId = from.Id }).Select(f => f.Id).ToList();
        var mine = db.CreateSet(from.Id, "Mine");
        db.AddFacesToSet(mine.Id, ids);
        var theirs = db.CreateSet(to.Id, "Theirs");

        Assert.Equal(new PlaceResult(Moved: 0, Linked: 1, AddedToSet: 1), t.Engine.Library.Place(ids, to.Id, theirs.Id, copy: true));
        Assert.Equal(from.Id, db.GetFace(ids[0])!.LibraryId);          // still held by its own library
        Assert.Single(db.GetFaces(new FaceQuery { SetId = mine.Id }));   // and still in its own set
        Assert.Single(db.GetFaces(new FaceQuery { SetId = theirs.Id }));
        Assert.Single(db.GetFaces(new FaceQuery { LibraryId = to.Id, IncludeLinks = true }));
    }

    [Fact]
    public void Windows_fonts_are_linked_into_a_library_and_its_sets_and_never_moved()
    {
        using var t = new TestEngine();
        var db = t.Engine.Database;
        var lib = t.Engine.EnsureDefaultLibrary();
        var system = db.GetOrCreateServiceLibrary(LibraryKind.System, "Windows Fonts");
        string path = TestFont.Write(t.Fonts, "win.ttf", "Window Sans");
        var ids = db.AddFile(system.Id, FontReader.ReadFile(path), StorageKind.System, ActivationMode.External).ToList();
        var set = db.CreateSet(lib.Id, "Picks");

        Assert.Equal(new PlaceResult(Moved: 0, Linked: 1, AddedToSet: 1), t.Engine.Library.Place(ids, lib.Id, set.Id));
        var face = db.GetFace(ids[0])!;
        Assert.Equal(system.Id, face.LibraryId);                   // still a Windows font
        Assert.Equal(path, face.FilePath);                         // nothing copied
        Assert.Single(db.GetFaces(new FaceQuery { LibraryId = lib.Id, IncludeLinks = true }));
        Assert.Empty(db.GetFaces(new FaceQuery { LibraryId = lib.Id })); // not held by the library itself
        Assert.Single(db.GetFaces(new FaceQuery { SetId = set.Id }));
        Assert.Equal(1, db.GetLibraries().Single(l => l.Id == lib.Id).FaceCount);
        Assert.Single(db.GetFaces(new FaceQuery { LibraryId = system.Id }));

        // Linking again changes nothing; removing the link leaves the Windows font in place and takes it out of the set.
        Assert.False(t.Engine.Library.Place(ids, lib.Id).Changed);
        Assert.Equal(1, db.UnlinkFaces(ids, lib.Id));
        Assert.Empty(db.GetFaces(new FaceQuery { SetId = set.Id }));
        Assert.Single(db.GetFaces(new FaceQuery { LibraryId = system.Id }));

        Assert.Throws<ArgumentException>(() => t.Engine.Library.Place(ids, system.Id));
    }
}

public class SessionMarkerTests
{
    [Fact]
    public void A_marker_from_before_a_restart_or_from_another_sign_in_does_not_count()
    {
        string path = @"Software\WBFonts-Tests\" + Guid.NewGuid().ToString("N");
        try
        {
            var boot = DateTime.UtcNow.AddHours(-1);
            string logon = "1a2b";
            var marker = new WBFonts.Core.Activation.RegistrySessionMarker(path, () => boot, () => logon);
            Assert.False(marker.IsMarked);
            marker.Mark();
            Assert.True(marker.IsMarked);
            string? token = marker.Token;
            marker.Mark();
            Assert.Equal(token, marker.Token); // the session's token stays the same while it lasts

            logon = "3c4d"; // signed out and in again, but the key survived
            Assert.False(marker.IsMarked);
            marker.Mark();
            Assert.True(marker.IsMarked);

            boot = DateTime.UtcNow.AddMinutes(10); // restarted, and the key survived (it was not volatile)
            Assert.False(marker.IsMarked);

            // A key written by an older WBFonts, with no logon value: the boot time still decides.
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path))
            {
                key.DeleteValue("Logon", false);
                key.SetValue("Started", DateTime.UtcNow.ToString("o"));
            }
            boot = DateTime.UtcNow.AddHours(-1);
            Assert.True(marker.IsMarked);
            boot = DateTime.UtcNow.AddMinutes(10);
            Assert.False(marker.IsMarked);
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(path, false); }
    }
}

public class SessionMarkerLogonTests
{
    [Fact]
    public void The_marker_records_this_sign_in()
    {
        string path = @"Software\WBFonts-Tests\" + Guid.NewGuid().ToString("N");
        try
        {
            var marker = new WBFonts.Core.Activation.RegistrySessionMarker(path);
            marker.Mark();
            Assert.True(marker.IsMarked);
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(path)!;
            Assert.Matches("^[0-9a-f]+$", (string)key.GetValue("Logon")!);
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(path, false); }
    }
}
