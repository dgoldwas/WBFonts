using WBFonts.Core.Data;

namespace WBFonts.Tests;

public class UndoTests
{
    private static (TestEngine T, long Lib, FaceRow Face) OneFont(bool copy = true)
    {
        var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary().Id;
        TestFont.Write(t.Fonts, "a.ttf", "Alpha");
        t.Engine.Library.Import(lib, new[] { t.Fonts }, copyToVault: copy);
        return (t, lib, t.Engine.Database.GetFaces(new FaceQuery()).Single());
    }

    [Fact]
    public void Undoing_a_removal_brings_the_font_back_with_everything_set_on_it()
    {
        var (t, lib, face) = OneFont();
        using var _ = t;
        var db = t.Engine.Database;
        var set = db.CreateSet(lib, "Covers");
        db.AddFacesToSet(set.Id, new[] { face.Id });
        db.AddTag(new[] { face.Id }, "display");
        db.SetFavorite(new[] { face.Id }, true);
        db.SetComment(face.Id, "for the spring issue");
        t.Engine.Activation.Activate(new[] { face.Id }, ActivationMode.Permanent);

        var snapshot = db.SnapshotFacesFiles(new[] { face.Id });
        t.Engine.Library.Remove(new[] { face.Id });
        Assert.Empty(db.GetFaces(new FaceQuery()));
        Assert.True(File.Exists(face.FilePath));
        Assert.Empty(t.Loader.Loaded);

        t.Engine.Library.Restore(snapshot);
        var back = db.GetFaces(new FaceQuery()).Single();
        Assert.Equal(face.Id, back.Id);
        Assert.Equal(face.FilePath, back.FilePath);
        Assert.True(back.Favorite);
        Assert.Equal("for the spring issue", back.Comment);
        Assert.Equal(new[] { "display" }, db.GetTagsForFace(back.Id));
        Assert.Equal(new[] { back.Id }, db.GetFaces(new FaceQuery { SetId = set.Id }).Select(f => f.Id));
        Assert.Equal(ActivationMode.Permanent, back.Activation);
        Assert.Equal(1, t.Loader.Loaded[back.FilePath]);
    }

    [Fact]
    public void A_font_added_again_before_the_undo_is_left_as_it_is()
    {
        var (t, lib, face) = OneFont(copy: false);
        using var _ = t;
        var db = t.Engine.Database;
        var snapshot = db.SnapshotFacesFiles(new[] { face.Id });
        t.Engine.Library.Remove(new[] { face.Id });
        t.Engine.Library.Import(lib, new[] { t.Fonts }, copyToVault: false);
        var result = t.Engine.Library.Restore(snapshot);
        Assert.Single(db.GetFaces(new FaceQuery()));
        Assert.True(result.Skipped > 0);
    }

    [Fact]
    public void Undoing_a_deletion_moves_the_files_back()
    {
        var (t, _, face) = OneFont();
        using var __ = t;
        var db = t.Engine.Database;
        var snapshot = db.SnapshotFacesFiles(new[] { face.Id });
        var deleted = t.Engine.Library.DeleteFiles(new[] { face.Id });
        Assert.False(File.Exists(face.FilePath));
        Assert.Empty(db.GetFaces(new FaceQuery()));

        Assert.Equal(1, t.Engine.Library.UndoDelete(deleted, snapshot));
        Assert.True(File.Exists(face.FilePath));
        var back = db.GetFaces(new FaceQuery()).Single();
        Assert.False(back.Missing);
        Assert.False(Directory.Exists(deleted.Folder)); // nothing left in it but its notes
    }

    [Fact]
    public void Undoing_a_change_to_fonts_puts_their_sets_tags_and_library_back()
    {
        var (t, lib, face) = OneFont();
        using var _ = t;
        var db = t.Engine.Database;
        var covers = db.CreateSet(lib, "Covers");
        db.AddFacesToSet(covers.Id, new[] { face.Id });
        db.AddTag(new[] { face.Id }, "display");
        var other = db.CreateLibrary("Clients");

        var before = db.SnapshotUsage(new[] { face.Id });
        t.Engine.Library.Place(new[] { face.Id }, other.Id);
        db.RemoveTag(new[] { face.Id }, "display");
        db.AddTag(new[] { face.Id }, "body");
        db.SetFavorite(new[] { face.Id }, true);
        db.SetClassification(new[] { face.Id }, "Slab serif");
        Assert.Empty(db.GetFaces(new FaceQuery { SetId = covers.Id }));

        db.Restore(before);
        var now = db.GetFace(face.Id)!;
        Assert.Equal(lib, now.LibraryId);
        Assert.Equal(new[] { face.Id }, db.GetFaces(new FaceQuery { SetId = covers.Id }).Select(f => f.Id));
        Assert.Equal(new[] { "display" }, db.GetTagsForFace(face.Id));
        Assert.False(now.Favorite);
        Assert.Equal(face.Classification, now.Classification);
        Assert.DoesNotContain(db.GetTags(), tag => tag.Name == "body");
    }

    [Fact]
    public void Undoing_deleting_a_library_brings_back_its_sets_and_fonts()
    {
        var (t, lib, face) = OneFont();
        using var _ = t;
        var db = t.Engine.Database;
        var clients = db.CreateLibrary("Clients");
        t.Engine.Library.Place(new[] { face.Id }, clients.Id);
        var parent = db.CreateSet(clients.Id, "Acme");
        var child = db.CreateSet(clients.Id, "Logos", parent.Id);
        db.AddFacesToSet(child.Id, new[] { face.Id });

        var snapshot = db.SnapshotLibrary(clients.Id);
        t.Engine.Library.DeleteLibrary(clients.Id);
        Assert.DoesNotContain(db.GetLibraries(), l => l.Name == "Clients");
        Assert.True(File.Exists(face.FilePath));

        t.Engine.Library.Restore(snapshot);
        Assert.Contains(db.GetLibraries(), l => l.Id == clients.Id && l.Name == "Clients");
        var logos = db.GetSets(clients.Id).Single(s => s.Name == "Logos");
        Assert.Equal(parent.Id, logos.ParentId);
        Assert.Equal(new[] { face.Id }, db.GetFaces(new FaceQuery { SetId = logos.Id }).Select(f => f.Id));
        Assert.Equal(clients.Id, db.GetFace(face.Id)!.LibraryId);
    }

    [Fact]
    public void Undoing_deleting_a_set_brings_back_the_sets_inside_it()
    {
        var (t, lib, face) = OneFont();
        using var _ = t;
        var db = t.Engine.Database;
        var parent = db.CreateSet(lib, "Acme");
        var child = db.CreateSet(lib, "Logos", parent.Id);
        db.AddFacesToSet(child.Id, new[] { face.Id });
        var snapshot = db.SnapshotSets(new[] { parent.Id });
        db.DeleteSet(parent.Id);
        Assert.Empty(db.GetSets(lib));

        db.Restore(snapshot);
        Assert.Equal(2, db.GetSets(lib).Count);
        Assert.Equal(new[] { face.Id }, db.GetFaces(new FaceQuery { SetId = child.Id }).Select(f => f.Id));
    }
}
