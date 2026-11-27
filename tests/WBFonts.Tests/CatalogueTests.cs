using WBFonts.Core;
using WBFonts.Core.Data;

namespace WBFonts.Tests;

public class SetTests
{
    [Fact]
    public void Sets_nest_move_within_their_library_and_never_into_themselves()
    {
        using var t = new TestEngine();
        var db = t.Engine.Database;
        var lib = t.Engine.EnsureDefaultLibrary();
        var other = db.CreateLibrary("Other");
        var clients = db.CreateSet(lib.Id, "Clients");
        var acme = db.CreateSet(lib.Id, "Acme", clients.Id);
        var logos = db.CreateSet(lib.Id, "Logos", acme.Id);
        var loose = db.CreateSet(lib.Id, "Loose");
        var elsewhere = db.CreateSet(other.Id, "Elsewhere");

        Assert.Equal(new[] { acme.Id, logos.Id }.Order(), db.GetSetDescendants(clients.Id).Order());

        db.MoveSet(loose.Id, logos.Id);
        Assert.Equal(logos.Id, db.GetSets(lib.Id).Single(s => s.Id == loose.Id).ParentId);
        db.MoveSet(acme.Id, null);
        Assert.Null(db.GetSets(lib.Id).Single(s => s.Id == acme.Id).ParentId);
        Assert.Equal(new[] { logos.Id, loose.Id }.Order(), db.GetSetDescendants(acme.Id).Order()); // its sets came with it

        Assert.Throws<ArgumentException>(() => db.MoveSet(acme.Id, acme.Id));
        Assert.Throws<ArgumentException>(() => db.MoveSet(acme.Id, loose.Id));
        Assert.Throws<ArgumentException>(() => db.MoveSet(acme.Id, elsewhere.Id));
        Assert.Throws<ArgumentException>(() => db.RenameSet(acme.Id, "  "));

        db.DeleteSet(acme.Id); // a set's own sets go with it; the fonts never do
        Assert.Equal(new[] { clients.Id }, db.GetSets(lib.Id).Select(s => s.Id));
    }
}

public class CatalogueTests
{
    private static (TestEngine T, long Temp, long Perm) WithActiveFonts()
    {
        var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary();
        TestFont.Write(t.Fonts, "Temp.ttf", "Temp");
        TestFont.Write(t.Fonts, "Perm.ttf", "Perm");
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: true);
        var faces = t.Engine.Database.GetFaces(new FaceQuery { LibraryId = lib.Id });
        long temp = faces.Single(f => f.Family == "Temp").Id, perm = faces.Single(f => f.Family == "Perm").Id;
        t.Session.Mark();
        t.Engine.Activation.Activate(new[] { temp }, ActivationMode.Temporary);
        t.Engine.Activation.Activate(new[] { perm }, ActivationMode.Permanent);
        return (t, temp, perm);
    }

    [Fact]
    public void Closing_unloads_the_fonts_and_reopening_in_the_same_session_brings_them_all_back()
    {
        var (t, temp, perm) = WithActiveFonts();
        using (t)
        {
            Assert.Equal(2, t.Engine.Activation.UnloadAll());
            Assert.Empty(t.Loader.Loaded);
            // What was active stays recorded for when the catalogue is opened again.
            Assert.Equal(2, t.Engine.Database.GetManagedActiveFiles().Count);

            using var reopened = new Engine(loader: t.Loader, session: t.Session, adobeSyncRoot: Path.Combine(t.Root, "no-adobe"),
                fontRegistry: t.Registry, cataloguePath: t.Engine.CataloguePath);
            var restored = reopened.Activation.RestoreSession();
            Assert.Equal(2, restored.FilesChanged);
            Assert.Equal(2, t.Loader.Loaded.Count);
            Assert.Null(reopened.Database.GetSetting(WBFonts.Core.Activation.ActivationService.UnloadedSetting));
            Assert.Equal(0, reopened.Activation.RestoreSession().FilesChanged); // once only
        }
    }

    [Fact]
    public void A_catalogue_closed_in_an_earlier_session_keeps_only_its_kept_active_fonts()
    {
        var (t, temp, perm) = WithActiveFonts();
        using (t)
        {
            t.Engine.Activation.UnloadAll();
            t.Session.Token = "session-2"; // signed out and back in since
            var restored = t.Engine.Activation.RestoreSession();
            Assert.Empty(restored.Issues);
            var faces = t.Engine.Database.GetFacesByIds(new[] { temp, perm }).ToDictionary(f => f.Id);
            Assert.Equal(ActivationMode.Inactive, faces[temp].Activation);
            Assert.Equal(ActivationMode.Permanent, faces[perm].Activation);
            Assert.Single(t.Loader.Loaded);
        }
    }

    [Fact]
    public void Save_as_copies_the_vault_so_the_two_catalogues_share_no_files()
    {
        var (t, temp, perm) = WithActiveFonts();
        using (t)
        {
            var set = t.Engine.Database.CreateSet(t.Engine.EnsureDefaultLibrary().Id, "Client");
            string copyPath = Path.Combine(t.Root, "elsewhere", "Studio.wbfonts");
            Assert.Equal(2, t.Engine.SaveCopyAs(copyPath));
            Assert.Throws<ArgumentException>(() => t.Engine.SaveCopyAs(t.Engine.CataloguePath));

            t.Engine.Activation.UnloadAll();
            using var copy = new Engine(loader: t.Loader, session: t.Session, adobeSyncRoot: Path.Combine(t.Root, "no-adobe"),
                fontRegistry: t.Registry, cataloguePath: copyPath);
            Assert.Equal(Path.Combine(t.Root, "elsewhere", "Studio Vault"), copy.VaultFolder);
            var files = copy.Database.GetFiles(StorageKind.Vault);
            Assert.Equal(2, files.Count);
            Assert.All(files, f => Assert.StartsWith(copy.VaultFolder + "\\", f.Path));
            Assert.All(files, f => Assert.True(File.Exists(f.Path)));
            Assert.Contains(copy.Database.GetSets(), s => s.Name == "Client");
            // The copy picks up where the original left off: both fonts come back, from the copy's own files.
            Assert.Equal(2, copy.Activation.RestoreSession().FilesChanged);
            Assert.All(t.Loader.Loaded.Keys, k => Assert.StartsWith(copy.VaultFolder, k));
        }
    }

    [Fact]
    public void Only_wbfonts_catalogues_are_recognised()
    {
        using var t = new TestEngine();
        Assert.True(Database.IsCatalogue(t.Engine.CataloguePath));
        string other = Path.Combine(t.Root, "other.db");
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={other};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE notes(x)";
            cmd.ExecuteNonQuery();
        }
        Assert.False(Database.IsCatalogue(other));
        string text = Path.Combine(t.Root, "readme.txt");
        File.WriteAllText(text, "not a database at all");
        Assert.False(Database.IsCatalogue(text));
        Assert.Equal(Path.Combine(t.Root, "data", "Vault"), Engine.VaultFolderFor(Path.Combine(t.Root, "data", "wbfonts.db")));
    }
}
