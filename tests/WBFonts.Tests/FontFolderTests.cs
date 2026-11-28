using WBFonts.Core;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using Xunit;

namespace WBFonts.Tests;

public class FontFolderTests
{
    [Fact]
    public void Moving_the_font_folder_moves_its_fonts_and_keeps_them_working()
    {
        using var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary();
        TestFont.Write(t.Fonts, "a.ttf", "Alpha", "Regular", "Alpha-Regular");
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: true);
        var face = t.Engine.Database.FindByPostScriptName("Alpha-Regular").Single();
        t.Engine.Activation.Activate(new[] { face.Id }, ActivationMode.Permanent);
        string old = t.Engine.VaultFolder;
        string folder = Path.Combine(t.Root, "My Fonts");

        int moved = t.Engine.MoveFontFolder(folder);

        Assert.Equal(1, moved);
        Assert.Equal(folder, t.Engine.VaultFolder);
        var now = t.Engine.Database.GetFace(face.Id)!;
        Assert.StartsWith(folder + "\\", now.FilePath);
        Assert.True(File.Exists(now.FilePath));
        Assert.Equal(ActivationMode.Permanent, now.Activation); // switched off to move, then back on
        Assert.False(Directory.Exists(old));

        // The choice belongs to the database and is used the next time it opens.
        Assert.Equal(folder, t.Engine.Database.GetSetting(Engine.FontFolderSetting));
        string catalogue = t.Engine.CataloguePath;
        t.Engine.Dispose();
        using var reopened = new Engine(loader: t.Loader, session: t.Session, adobeSyncRoot: Path.Combine(t.Root, "no-adobe"),
            fontRegistry: t.Registry, cataloguePath: catalogue);
        Assert.Equal(folder, reopened.VaultFolder);

        // Moving back to the default folder forgets the choice.
        reopened.MoveFontFolder(reopened.DefaultFontFolder);
        Assert.Equal("", reopened.Database.GetSetting(Engine.FontFolderSetting));
        Assert.True(File.Exists(reopened.Database.GetFace(face.Id)!.FilePath));
    }

    [Fact]
    public void The_font_folder_cannot_go_inside_itself_or_around_the_database()
    {
        using var t = new TestEngine();
        Assert.Throws<ArgumentException>(() => t.Engine.MoveFontFolder(Path.Combine(t.Engine.VaultFolder, "Sub")));
        Assert.Throws<ArgumentException>(() => t.Engine.MoveFontFolder(t.Engine.DataFolder));
        Assert.Throws<ArgumentException>(() => t.Engine.MoveFontFolder(t.Root));
    }

    [Fact]
    public void Deleting_a_font_moves_its_file_to_the_Deleted_folder_and_out_of_the_library()
    {
        using var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary();
        string inPlace = TestFont.Write(Path.Combine(t.Root, "elsewhere"), "b.ttf", "Bravo", "Regular", "Bravo-Regular");
        TestFont.Write(t.Fonts, "c.ttf", "Charlie", "Regular", "Charlie-Regular");
        t.Engine.Library.Import(lib.Id, new[] { inPlace }, copyToVault: false);
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: true);
        var bravo = t.Engine.Database.FindByPostScriptName("Bravo-Regular").Single();
        var charlie = t.Engine.Database.FindByPostScriptName("Charlie-Regular").Single();
        t.Engine.Activation.Activate(new[] { charlie.Id }, ActivationMode.Temporary);

        var result = t.Engine.Library.DeleteFiles(new[] { bravo.Id, charlie.Id });

        Assert.Empty(result.Failed);
        Assert.Equal(2, result.Files);
        Assert.Empty(t.Engine.Database.GetFaces(new FaceQuery { LibraryId = lib.Id }));
        Assert.False(File.Exists(inPlace));
        Assert.False(File.Exists(charlie.FilePath));
        Assert.StartsWith(t.Engine.Library.DeletedFontsRoot, result.Folder!);
        var kept = Directory.GetFiles(result.Folder!, "*.ttf", SearchOption.AllDirectories);
        Assert.Equal(2, kept.Length);
        // A vault font keeps its place below the font folder; one from elsewhere mirrors its full path.
        Assert.Contains(kept, k => k.EndsWith(Path.GetRelativePath(t.Engine.VaultFolder, charlie.FilePath)));
        Assert.Contains(kept, k => k.EndsWith(inPlace.Replace(":", "")));
        Assert.True(File.Exists(Path.Combine(result.Folder!, "manifest.json")));
        Assert.DoesNotContain(t.Loader.Loaded.Keys, p => p.Contains("Charlie", StringComparison.OrdinalIgnoreCase));

        // Deleted fonts are never read back in from the font folder.
        var again = t.Engine.Library.Import(lib.Id, new[] { t.Engine.VaultFolder }, copyToVault: true);
        Assert.Equal(0, again.FilesAdded);
    }

    [Fact]
    public void Deactivating_a_Google_font_deletes_its_downloaded_file()
    {
        using var t = new TestEngine();
        var google = t.Engine.Database.GetOrCreateServiceLibrary(LibraryKind.Google, WBFonts.Core.Sources.GoogleFontsSource.LibraryName);
        string folder = t.Engine.GoogleFonts.FamilyFolder("Foxtrot");
        TestFont.Write(folder, "Foxtrot-Regular.ttf", "Foxtrot", "Regular", "Foxtrot-Regular");
        TestFont.Write(folder, "Foxtrot-Bold.ttf", "Foxtrot", "Bold", "Foxtrot-Bold", filler: 1);
        File.WriteAllText(Path.Combine(folder, "OFL.txt"), "licence");
        t.Engine.Library.Import(google.Id, new[] { folder }, copyToVault: false, storageOverride: StorageKind.Vault, sourceId: "Foxtrot");
        var regular = t.Engine.Database.FindByPostScriptName("Foxtrot-Regular").Single();
        var bold = t.Engine.Database.FindByPostScriptName("Foxtrot-Bold").Single();
        t.Engine.Activation.Activate(new[] { regular.Id, bold.Id }, ActivationMode.Temporary);

        // One style: only its file goes, and the family keeps its folder and licence.
        var (result, deleted) = t.Engine.Deactivate(new[] { bold.Id });
        Assert.Equal(1, deleted);
        Assert.Empty(result.Issues);
        Assert.False(File.Exists(bold.FilePath));
        Assert.Null(t.Engine.Database.GetFace(bold.Id));
        Assert.True(File.Exists(regular.FilePath));
        Assert.Equal(ActivationMode.Temporary, t.Engine.Database.GetFace(regular.Id)!.Activation);

        // The last style: the family folder goes with its licence, and nothing goes to the Deleted folder.
        Assert.Equal(1, t.Engine.Deactivate(new[] { regular.Id }).GoogleFilesDeleted);
        Assert.False(Directory.Exists(folder));
        Assert.False(Directory.Exists(t.Engine.Library.DeletedFontsRoot));
        Assert.Empty(t.Loader.Loaded.Keys.Where(k => k.Contains("Foxtrot")));

        // Fonts of the user's own are only switched off.
        var lib = t.Engine.EnsureDefaultLibrary();
        TestFont.Write(t.Fonts, "g.ttf", "Golf", "Regular", "Golf-Regular");
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: true);
        var golf = t.Engine.Database.FindByPostScriptName("Golf-Regular").Single();
        t.Engine.Activation.Activate(new[] { golf.Id }, ActivationMode.Temporary);
        Assert.Equal(0, t.Engine.Deactivate(new[] { golf.Id }).GoogleFilesDeleted);
        Assert.True(File.Exists(golf.FilePath));
    }

    [Fact]
    public void A_font_already_in_the_font_folder_is_added_where_it_is()
    {
        using var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary();
        string path = TestFont.Write(Path.Combine(t.Engine.VaultFolder, "Clients"), "d.ttf", "Delta", "Regular", "Delta-Regular");

        t.Engine.Library.Import(lib.Id, new[] { path }, copyToVault: true);

        var face = t.Engine.Database.FindByPostScriptName("Delta-Regular").Single();
        Assert.Equal(path, face.FilePath);
        Assert.Equal(StorageKind.InPlace, face.Storage); // removing it from WBFonts leaves the file alone
        Assert.Single(Directory.GetFiles(t.Engine.VaultFolder, "*.ttf", SearchOption.AllDirectories));
    }

    [Fact]
    public void Originals_kept_by_an_earlier_version_move_to_the_Deleted_folder()
    {
        using var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary();
        TestFont.Write(t.Fonts, "e.ttf", "Wrong Echo", "Regular", "WrongEcho-Regular");
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: true);
        var face = t.Engine.Database.FindByPostScriptName("WrongEcho-Regular").Single();
        t.Engine.Fixes.Run(t.Engine.Fixes.Plan(new[] { face.Id }, new FontEdit { Family = "Echo", ChangePostScriptName = true }));
        string catalogue = t.Engine.CataloguePath, vault = t.Engine.VaultFolder;
        string keptNow = t.Engine.Fixes.OriginalsRoot;
        string retired = Path.Combine(t.Engine.DataFolder, "Retired PostScript fonts", "2020-01-01 000000");
        t.Engine.Dispose();

        // Put things where earlier versions kept them.
        Directory.Move(keptNow, Path.Combine(vault, ".originals"));
        Directory.Delete(Path.Combine(vault, "Deleted"), true);
        string relative = Path.GetRelativePath(vault, keptNow);
        using (var db = new Database(catalogue)) db.RebaseOriginalBackups(relative + "\\", ".originals\\");
        Directory.CreateDirectory(retired);
        File.WriteAllText(Path.Combine(retired, "old.pfb"), "x");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        using var reopened = new Engine(loader: t.Loader, session: t.Session, adobeSyncRoot: Path.Combine(t.Root, "no-adobe"),
            fontRegistry: t.Registry, cataloguePath: catalogue);
        Assert.False(Directory.Exists(Path.Combine(vault, ".originals")));
        Assert.True(Directory.EnumerateFiles(reopened.Fixes.OriginalsRoot, "*.ttf", SearchOption.AllDirectories).Any());
        Assert.True(File.Exists(Path.Combine(reopened.Library.RetiredPostScriptRoot, "2020-01-01 000000", "old.pfb")));
        Assert.True(File.Exists(Path.Combine(reopened.Library.DeletedRoot, "READ ME.txt")));

        var restored = reopened.Fixes.RestoreOriginals(new[] { face.Id });
        Assert.Empty(restored.Failed);
        Assert.Equal("WrongEcho-Regular", reopened.Database.GetFace(face.Id)!.PostScriptName);
    }
}
