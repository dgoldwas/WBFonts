using WBFonts.Core;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Sharing;
using Xunit;

namespace WBFonts.Tests;

/// <summary>A computer in the tests: its own catalogue and its own copy of the font folder, shared.</summary>
internal sealed class Computer : IDisposable
{
    public TestEngine T { get; } = new();
    public Engine Engine => T.Engine;
    public Database Db => T.Engine.Database;
    public string Folder { get; }
    public Library Main { get; }

    public Computer(bool share = true)
    {
        Folder = Path.Combine(T.Root, "fonts");
        Directory.CreateDirectory(Folder);
        Engine.MoveFontFolder(Folder);
        Main = Engine.EnsureDefaultLibrary();
        if (share) Engine.SetSharing(true);
    }

    public SyncReport Sync() => Engine.Sharing.Sync();
    public string Write(string relative, string family, string style = "Regular", byte filler = 0) =>
        TestFont.Write(Path.Combine(Folder, Path.GetDirectoryName(relative) ?? ""), Path.GetFileName(relative), family, style, filler: filler);
    public void Add(params string[] paths) => Engine.Library.Import(Main.Id, paths, copyToVault: false);
    public FaceRow? Font(string psName) => Db.FindByPostScriptName(psName).SingleOrDefault(f => !f.IsReadOnly);
    public Library MainNow => Db.GetLibraries().Single(l => l.Uid == Database.MainLibraryUid);
    public void Dispose() => T.Dispose();
}

/// <summary>
/// Stands in for the program that keeps two folders the same (FreeFileSync and the like): two-way, remembering what was
/// there last time, so a file gone from one side is deleted from the other and a file changed on one side replaces the
/// other's whatever their dates. Only when both changed does the newer win.
/// </summary>
internal sealed class Mirror(string a, string b)
{
    private Dictionary<string, (long Size, DateTime Time)> _last = new(StringComparer.OrdinalIgnoreCase);
    private static (long, DateTime) Mark(FileInfo f) => (f.Length, f.LastWriteTimeUtc);

    private static Dictionary<string, FileInfo> Files(string root) => Directory.Exists(root)
        ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => Path.GetRelativePath(root, f), f => new FileInfo(f), StringComparer.OrdinalIgnoreCase)
        : new(StringComparer.OrdinalIgnoreCase);

    public void Run()
    {
        var inA = Files(a);
        var inB = Files(b);
        var now = new Dictionary<string, (long, DateTime)>(StringComparer.OrdinalIgnoreCase);
        foreach (string rel in inA.Keys.Union(inB.Keys, StringComparer.OrdinalIgnoreCase).ToList())
        {
            bool hasA = inA.TryGetValue(rel, out var fa), hasB = inB.TryGetValue(rel, out var fb), known = _last.TryGetValue(rel, out var was);
            string pathA = Path.Combine(a, rel), pathB = Path.Combine(b, rel);
            if (hasA && hasB)
            {
                bool changedA = !known || Mark(fa!) != was, changedB = !known || Mark(fb!) != was;
                if (Mark(fa!) != Mark(fb!))
                {
                    bool fromA = changedA && changedB ? fa!.LastWriteTimeUtc >= fb!.LastWriteTimeUtc : changedA;
                    if (fromA) File.Copy(pathA, pathB, true); else File.Copy(pathB, pathA, true);
                }
                now[rel] = Mark(new FileInfo(pathA));
            }
            else if (hasA)
            {
                if (known && Mark(fa!) == was) File.Delete(pathA);          // deleted on B
                else { Copy(pathA, pathB); now[rel] = Mark(fa!); }
            }
            else
            {
                if (known && Mark(fb!) == was) File.Delete(pathB);          // deleted on A
                else { Copy(pathB, pathA); now[rel] = Mark(fb!); }
            }
        }
        _last = now;
    }

    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, true);
    }
}

public class SharingTests
{
    /// <summary>One round: each computer writes its state, the mirror runs, each reads the other's, and once more so both have seen everything.</summary>
    private static void Round(Computer a, Computer b, Mirror mirror)
    {
        a.Sync(); b.Sync();
        mirror.Run();
        a.Sync(); b.Sync();
        mirror.Run();
        a.Sync(); b.Sync();
    }

    [Fact]
    public void A_second_computer_takes_in_the_library_with_its_sets_tags_favourites_and_notes()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        a.Add(a.Write(@"Foundry\alpha.ttf", "Alpha"), a.Write(@"Foundry\bravo.ttf", "Bravo", filler: 1), a.Write(@"Other\charlie.ttf", "Charlie", filler: 2));
        var alpha = a.Font("Alpha-Regular")!;
        var parent = a.Db.CreateSet(a.Main.Id, "Clients");
        var child = a.Db.CreateSet(a.Main.Id, "Acme", parent.Id);
        a.Db.AddFacesToSet(child.Id, new[] { alpha.Id });
        a.Db.SetFavorite(new[] { alpha.Id }, true);
        a.Db.AddTag(new[] { alpha.Id }, "Display");
        a.Db.SetComment(alpha.Id, "Use for headings");
        a.Db.SetClassification(new[] { alpha.Id }, "Slab Serif");
        a.Db.RenameLibrary(a.Main.Id, "Studio");

        Round(a, b, mirror);

        var there = b.Font("Alpha-Regular");
        Assert.NotNull(there);
        Assert.StartsWith(b.Folder + "\\", there!.FilePath);
        Assert.True(there.Favorite);
        Assert.Equal("Use for headings", there.Comment);
        Assert.Equal("Slab Serif", there.Classification);
        Assert.Equal(new[] { "Display" }, b.Db.GetTagsForFace(there.Id));
        Assert.Equal("Studio", b.MainNow.Name);
        Assert.Equal(3, b.Db.GetCounts().Faces);
        var sets = b.Db.GetSets();
        var acme = sets.Single(s => s.Name == "Acme");
        Assert.Equal(sets.Single(s => s.Name == "Clients").Id, acme.ParentId);
        Assert.Equal(new[] { there.Id }, b.Db.GetFaces(new FaceQuery { SetId = acme.Id }).Select(f => f.Id));
        Assert.False(b.Font("Bravo-Regular")!.Favorite);
        Assert.Empty(b.Engine.Sharing.NewFiles);
        Assert.Contains(b.Engine.Sharing.Peers, p => p.Fonts == 3);
    }

    [Fact]
    public void Changes_made_on_both_computers_between_syncs_all_survive()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        a.Add(a.Write("alpha.ttf", "Alpha"), a.Write("bravo.ttf", "Bravo", filler: 1));
        var set = a.Db.CreateSet(a.Main.Id, "Posters");
        Round(a, b, mirror);

        // Different things on each, with no sync in between.
        a.Db.AddTag(new[] { a.Font("Alpha-Regular")!.Id }, "Warm");
        a.Db.SetFavorite(new[] { a.Font("Bravo-Regular")!.Id }, true);
        var setOnB = b.Db.GetSets().Single();
        b.Db.AddFacesToSet(setOnB.Id, new[] { b.Font("Alpha-Regular")!.Id });
        b.Db.SetComment(b.Font("Bravo-Regular")!.Id, "From the other PC");
        b.Db.CreateSet(b.MainNow.Id, "Made on B");
        Round(a, b, mirror);

        foreach (var pc in new[] { a, b })
        {
            var alpha = pc.Font("Alpha-Regular")!;
            var bravo = pc.Font("Bravo-Regular")!;
            Assert.Equal(new[] { "Warm" }, pc.Db.GetTagsForFace(alpha.Id));
            Assert.True(bravo.Favorite);
            Assert.Equal("From the other PC", bravo.Comment);
            var posters = pc.Db.GetSets().Single(s => s.Name == "Posters");
            Assert.Equal(new[] { alpha.Id }, pc.Db.GetFaces(new FaceQuery { SetId = posters.Id }).Select(f => f.Id));
            Assert.Contains(pc.Db.GetSets(), s => s.Name == "Made on B");
        }

        // The same thing changed on both: the later change wins, on both.
        a.Db.SetComment(a.Font("Alpha-Regular")!.Id, "Earlier, on A");
        a.Sync();
        Thread.Sleep(20);
        b.Db.SetComment(b.Font("Alpha-Regular")!.Id, "Later, on B");
        Round(a, b, mirror);
        Assert.Equal("Later, on B", a.Font("Alpha-Regular")!.Comment);
        Assert.Equal("Later, on B", b.Font("Alpha-Regular")!.Comment);
    }

    [Fact]
    public void Removing_a_font_removes_it_on_the_other_computer_and_it_does_not_come_back()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        a.Add(a.Write("alpha.ttf", "Alpha"), a.Write("bravo.ttf", "Bravo", filler: 1));
        Round(a, b, mirror);

        // "Remove from WBFonts" forgets a font added where it is; its file stays in the folder on both computers.
        a.Engine.Library.Remove(new[] { a.Font("Alpha-Regular")!.Id });
        Round(a, b, mirror);

        Assert.Null(b.Font("Alpha-Regular"));
        Assert.True(File.Exists(Path.Combine(b.Folder, "alpha.ttf")));
        Assert.Empty(b.Engine.Sharing.NewFiles);   // removed on purpose: not offered as a new font
        Assert.Empty(a.Engine.Sharing.NewFiles);
        Round(a, b, mirror);
        Assert.Null(a.Font("Alpha-Regular"));
        Assert.NotNull(a.Font("Bravo-Regular"));

        // Adding it again is a new decision, and that travels too.
        b.Add(Path.Combine(b.Folder, "alpha.ttf"));
        Round(a, b, mirror);
        Assert.NotNull(a.Font("Alpha-Regular"));
    }

    [Fact]
    public void Deleting_a_fonts_file_on_one_computer_takes_it_out_of_both()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        a.Add(a.Write(@"Fam\alpha.ttf", "Alpha"), a.Write(@"Fam\bravo.ttf", "Bravo", filler: 1));
        Round(a, b, mirror);

        var result = a.Engine.Library.DeleteFiles(new[] { a.Font("Alpha-Regular")!.Id });
        Assert.Equal(1, result.Files);
        Round(a, b, mirror);

        Assert.Null(b.Font("Alpha-Regular"));
        Assert.False(File.Exists(Path.Combine(b.Folder, @"Fam\alpha.ttf")));
        // The Deleted folder travels with the font folder, but nothing in it is read as a font of the library.
        Assert.Single(Directory.GetFiles(Path.Combine(b.Folder, "Deleted"), "alpha.ttf", SearchOption.AllDirectories));
        Assert.Empty(b.Engine.Sharing.NewFiles);
        Assert.NotNull(b.Font("Bravo-Regular"));
    }

    [Fact]
    public void A_file_that_goes_missing_is_never_taken_as_removing_the_font()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        a.Add(a.Write("alpha.ttf", "Alpha"), a.Write("bravo.ttf", "Bravo", filler: 1));
        a.Db.SetFavorite(new[] { a.Font("Alpha-Regular")!.Id }, true);
        Round(a, b, mirror);

        // Something outside WBFonts deletes a file on B, and the mirror carries the deletion to A.
        File.Delete(Path.Combine(b.Folder, "alpha.ttf"));
        Round(a, b, mirror);

        foreach (var pc in new[] { a, b })
        {
            var alpha = pc.Font("Alpha-Regular");
            Assert.NotNull(alpha);            // still in the library on both
            Assert.True(alpha!.Missing);      // shown as a problem font
            Assert.True(alpha.Favorite);
        }

        // An empty folder where the library's fonts were (a drive not mounted, a sync gone wrong) changes nothing at all.
        File.Delete(Path.Combine(b.Folder, "bravo.ttf"));
        var report = b.Sync();
        Assert.False(report.Ran);
        Assert.False(b.Font("Bravo-Regular")!.Missing);

        // Putting the file back clears the problem.
        a.Write("alpha.ttf", "Alpha");
        a.Sync();
        Assert.False(a.Font("Alpha-Regular")!.Missing);
    }

    [Fact]
    public void A_font_moved_inside_the_font_folder_is_followed_on_both_computers()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        a.Add(a.Write(@"Unsorted\alpha.ttf", "Alpha"), a.Write(@"Unsorted\bravo.ttf", "Bravo", filler: 1));
        long id = a.Font("Alpha-Regular")!.Id;
        a.Db.SetFavorite(new[] { id }, true);
        a.Engine.Activation.Activate(new[] { id }, ActivationMode.Permanent);
        Round(a, b, mirror);
        long idOnB = b.Font("Alpha-Regular")!.Id;

        // Tidying up in Explorer on A.
        Directory.CreateDirectory(Path.Combine(a.Folder, "Sans"));
        a.Engine.Activation.Deactivate(new[] { id });   // Explorer couldn't move a file Windows holds; with private copies it could
        File.Move(Path.Combine(a.Folder, @"Unsorted\alpha.ttf"), Path.Combine(a.Folder, @"Sans\Alpha Regular.ttf"));
        var report = a.Sync();

        Assert.Equal(1, report.Moved);
        var moved = a.Db.GetFace(id)!;
        Assert.Equal(Path.Combine(a.Folder, @"Sans\Alpha Regular.ttf"), moved.FilePath);
        Assert.False(moved.Missing);
        Assert.True(moved.Favorite);

        Round(a, b, mirror);
        var onB = b.Db.GetFace(idOnB)!;                 // the same row: nothing was removed and added again
        Assert.Equal(Path.Combine(b.Folder, @"Sans\Alpha Regular.ttf"), onB.FilePath);
        Assert.True(onB.Favorite);
        Assert.False(onB.Missing);
    }

    [Fact]
    public void A_font_corrected_on_one_computer_arrives_corrected_with_everything_it_had()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        a.Add(a.Write(@"Badhouse\Badhouse-Light.ttf", "Badhouse Light"), a.Write("bravo.ttf", "Bravo", filler: 1));
        var font = a.Db.GetFaces(new FaceQuery { Text = "Badhouse" }).Single();
        var set = a.Db.CreateSet(a.Main.Id, "Posters");
        a.Db.AddFacesToSet(set.Id, new[] { font.Id });
        a.Db.SetFavorite(new[] { font.Id }, true);
        Round(a, b, mirror);
        var before = b.Db.GetFaces(new FaceQuery { Text = "Badhouse" }).Single();
        // On B the old font is active when the correction arrives.
        b.Engine.Activation.Activate(new[] { before.Id }, ActivationMode.Permanent);

        var plan = a.Engine.Fixes.Plan(new[] { font.Id }, new FontEdit { Family = "Badhouse", Style = "Light" });
        Assert.Equal(1, a.Engine.Fixes.Run(plan).Corrected);
        Round(a, b, mirror);

        var after = b.Db.GetFaces(new FaceQuery { Text = "Badhouse" }).Single();
        Assert.Equal("Badhouse", after.Family);
        Assert.Equal("Light", after.Style);
        Assert.NotEqual(before.Fingerprint, after.Fingerprint);
        Assert.True(after.Favorite);
        Assert.True(after.Corrected);                    // B can put the original back too
        Assert.Equal(ActivationMode.Permanent, after.Activation);
        var posters = b.Db.GetSets().Single(s => s.Name == "Posters");
        Assert.Equal(new[] { after.Id }, b.Db.GetFaces(new FaceQuery { SetId = posters.Id }).Select(f => f.Id));
        Assert.Contains(b.Db.GetAliases(), x => x.FaceId == after.Id && x.Family == "Badhouse Light");
        Assert.Equal(2, b.Db.GetCounts().Faces);
        Assert.Empty(b.Engine.Sharing.NewFiles);

        // And B puts the original back: A follows.
        Assert.Equal(1, b.Engine.Fixes.RestoreOriginals(new[] { after.Id }).Corrected);
        Round(a, b, mirror);
        var restored = a.Db.GetFaces(new FaceQuery { Text = "Badhouse" }).Single();
        Assert.Equal("Badhouse Light", restored.Family);
        Assert.Equal(before.Fingerprint, restored.Fingerprint);
        Assert.True(restored.Favorite);
        Assert.False(restored.Corrected);
    }

    [Fact]
    public void What_the_other_computer_said_about_a_font_before_hearing_it_was_corrected_follows_the_font()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        a.Add(a.Write("Badhouse-Light.ttf", "Badhouse Light"));
        var set = a.Db.CreateSet(a.Main.Id, "Posters");
        Round(a, b, mirror);

        var font = a.Db.GetFaces(new FaceQuery { Text = "Badhouse" }).Single();
        a.Engine.Fixes.Run(a.Engine.Fixes.Plan(new[] { font.Id }, new FontEdit { Family = "Badhouse", Style = "Light" }));
        a.Sync();
        Thread.Sleep(20);
        // B hasn't heard yet, and puts the font (as it knows it) in a set and tags it.
        var old = b.Db.GetFaces(new FaceQuery { Text = "Badhouse" }).Single();
        b.Db.AddFacesToSet(b.Db.GetSets().Single().Id, new[] { old.Id });
        b.Db.AddTag(new[] { old.Id }, "Grotesque");
        Round(a, b, mirror);

        foreach (var pc in new[] { a, b })
        {
            var now = pc.Db.GetFaces(new FaceQuery { Text = "Badhouse" }).Single();
            Assert.Equal("Light", now.Style);
            Assert.Equal(new[] { "Grotesque" }, pc.Db.GetTagsForFace(now.Id));
            Assert.Equal(new[] { now.Id }, pc.Db.GetFaces(new FaceQuery { SetId = pc.Db.GetSets().Single().Id }).Select(f => f.Id));
        }
    }

    [Fact]
    public void Active_fonts_in_a_shared_font_folder_load_from_their_own_copies()
    {
        using var a = new Computer();
        string path = a.Write("alpha.ttf", "Alpha");
        a.Add(path);
        long id = a.Font("Alpha-Regular")!.Id;

        a.Engine.Activation.Activate(new[] { id }, ActivationMode.Permanent);

        string loaded = Assert.Single(a.T.Loader.Loaded.Keys);
        Assert.False(a.Engine.Library.IsInFontFolder(loaded));
        Assert.True(File.Exists(loaded));
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(loaded));
        Assert.Equal(loaded, a.Db.GetFile(a.Font("Alpha-Regular")!.FileId)!.LoadedPath);

        // A new sign-in: the copy is refreshed from the file and loaded again.
        a.T.Loader.Loaded.Clear();
        a.T.Session.IsMarked = false;
        a.Engine.Activation.RestoreSession();
        Assert.Equal(loaded, Assert.Single(a.T.Loader.Loaded.Keys));

        // The font folder away (a drive not connected) at sign-in: the font stays active from its copy.
        a.T.Loader.Loaded.Clear();
        a.T.Session.IsMarked = false;
        string away = a.Folder + " away";
        Directory.Move(a.Folder, away);
        var restored = a.Engine.Activation.RestoreSession();
        Assert.Empty(restored.Issues);
        Assert.Equal(ActivationMode.Permanent, a.Font("Alpha-Regular")!.Activation);
        Assert.Equal(loaded, Assert.Single(a.T.Loader.Loaded.Keys));
        Directory.Move(away, a.Folder);

        a.Engine.Activation.Deactivate(new[] { id });
        Assert.Empty(a.T.Loader.Loaded);
        Assert.False(File.Exists(loaded));
        Assert.Null(a.Db.GetFile(a.Font("Alpha-Regular")!.FileId)!.LoadedPath);

        // Not shared: fonts load where they are, as before.
        a.Engine.SetSharing(false);
        a.Engine.Activation.Activate(new[] { id }, ActivationMode.Temporary);
        Assert.Equal(path, Assert.Single(a.T.Loader.Loaded.Keys));
    }

    [Fact]
    public void Turning_sharing_on_moves_fonts_already_active_onto_their_own_copies()
    {
        using var a = new Computer(share: false);
        string path = a.Write("alpha.ttf", "Alpha");
        a.Add(path);
        a.Engine.Activation.Activate(new[] { a.Font("Alpha-Regular")!.Id }, ActivationMode.Permanent);
        Assert.Equal(path, Assert.Single(a.T.Loader.Loaded.Keys));

        a.Engine.SetSharing(true);

        string loaded = Assert.Single(a.T.Loader.Loaded.Keys);
        Assert.NotEqual(path, loaded);
        Assert.Equal(ActivationMode.Permanent, a.Font("Alpha-Regular")!.Activation);
    }

    [Fact]
    public void New_files_in_the_font_folder_are_offered_not_added_and_copies_of_known_fonts_are_not_news()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        a.Add(a.Write("alpha.ttf", "Alpha"));
        Round(a, b, mirror);

        string dropped = b.Write(@"Downloads\delta.ttf", "Delta", filler: 3);
        b.Write(@"Downloads\alpha copy.ttf", "Alpha");          // the same font as one already in the library
        File.WriteAllText(Path.Combine(b.Folder, "notes.ttf"), "not a font");
        var report = b.Sync();

        Assert.Equal(new[] { dropped }, b.Engine.Sharing.NewFiles);
        Assert.Equal(1, report.NewFiles);
        Assert.Null(b.Font("Delta-Regular"));

        // The mirror carries the file; it is news on A too, until someone adds it.
        Round(a, b, mirror);
        Assert.Single(a.Engine.Sharing.NewFiles);
        a.Add(a.Engine.Sharing.NewFiles[0]);
        Round(a, b, mirror);
        Assert.NotNull(b.Font("Delta-Regular"));
        Assert.Empty(a.Engine.Sharing.NewFiles);
        Assert.Empty(b.Engine.Sharing.NewFiles);
    }

    [Fact]
    public void A_computer_joining_does_not_overrule_the_library_with_its_untouched_defaults()
    {
        using var a = new Computer();
        using var b = new Computer(share: false);
        var mirror = new Mirror(a.Folder, b.Folder);
        a.Add(a.Write("alpha.ttf", "Alpha"));
        a.Db.RenameLibrary(a.Main.Id, "Studio");
        a.Sync();
        mirror.Run();
        Thread.Sleep(20);

        // B was installed later; its "My Fonts" is newer by the clock, but nobody chose that name over "Studio".
        Assert.Equal(1, Assert.Single(b.Engine.Sharing.ComputersIn(b.Folder)).Fonts);
        b.Engine.SetSharing(true);
        Round(a, b, mirror);

        Assert.Equal("Studio", a.MainNow.Name);
        Assert.Equal("Studio", b.MainNow.Name);
        Assert.Single(b.Db.GetLibraries(), l => l.Kind == LibraryKind.Local);
        Assert.NotNull(b.Font("Alpha-Regular"));
    }

    [Fact]
    public void Libraries_smart_sets_and_links_to_other_fonts_travel()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        a.Add(a.Write("alpha.ttf", "Alpha"), a.Write("bravo.ttf", "Bravo", filler: 1));
        var editorial = a.Db.CreateLibrary("Editorial");
        var set = a.Db.CreateSet(editorial.Id, "Covers");
        // Bravo moves to Editorial; Alpha stays in the main library and is linked into Editorial's set.
        a.Db.MoveFacesToLibrary(new[] { a.Font("Bravo-Regular")!.Id }, editorial.Id);
        a.Engine.Library.Place(new[] { a.Font("Alpha-Regular")!.Id }, editorial.Id, set.Id, copy: true);
        a.Db.AddSmartSet("Editorial favourites", new FaceQuery { LibraryId = editorial.Id, Favorite = true });
        Round(a, b, mirror);

        var there = b.Db.GetLibraries().Single(l => l.Name == "Editorial");
        Assert.Equal(there.Id, b.Font("Bravo-Regular")!.LibraryId);
        Assert.Equal(b.MainNow.Id, b.Font("Alpha-Regular")!.LibraryId);
        var covers = b.Db.GetSets(there.Id).Single();
        Assert.Equal(new[] { b.Font("Alpha-Regular")!.Id }, b.Db.GetFaces(new FaceQuery { SetId = covers.Id }).Select(f => f.Id));
        Assert.Single(b.Db.GetLinkedFaces(there.Id, new[] { b.Font("Alpha-Regular")!.Id }));
        var smart = b.Db.GetSmartSets().Single(s => !s.BuiltIn);
        Assert.Equal("Editorial favourites", smart.Name);
        Assert.Equal(there.Id, smart.Query.LibraryId);
        Assert.True(smart.Query.Favorite);

        // Deleting a library and a smart set travels too.
        a.Engine.Library.DeleteLibrary(editorial.Id);
        a.Db.DeleteSmartSet(a.Db.GetSmartSets().Single(s => !s.BuiltIn).Id);
        Round(a, b, mirror);
        Assert.DoesNotContain(b.Db.GetLibraries(), l => l.Name == "Editorial");
        Assert.Null(b.Font("Bravo-Regular"));
        Assert.NotNull(b.Font("Alpha-Regular"));
        Assert.DoesNotContain(b.Db.GetSmartSets(), s => !s.BuiltIn);
    }

    [Fact]
    public void Many_removals_from_another_computer_wait_for_a_yes()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        for (int i = 0; i < 5; i++) a.Add(a.Write($"font{i}.ttf", "Font" + i, filler: (byte)i));
        Round(a, b, mirror);
        RemovalNotice? asked = null;
        bool answer = false;
        b.Engine.Sharing.AskAboveRemovals = 3;
        b.Engine.Sharing.ConfirmRemoval = notice => { asked = notice; return answer; };

        a.Engine.Library.Remove(a.Db.GetFaces(new FaceQuery { ManagedOnly = true }).Take(4).Select(f => f.Id).ToList());
        Round(a, b, mirror);

        Assert.Equal(4, asked!.Fonts);
        Assert.Equal(5, b.Db.GetCounts().Faces);          // refused: nothing removed here
        Assert.True(b.Sync().RemovalsHeld);
        Assert.Equal(1, a.Db.GetCounts().Faces);          // and A's removal is not undone by B either

        // Asked again when that computer's library next changes; this time the answer is yes.
        answer = true;
        a.Db.SetFavorite(new[] { a.Db.GetFaces(new FaceQuery { ManagedOnly = true }).Single().Id }, true);
        Round(a, b, mirror);
        Assert.Equal(1, b.Db.GetCounts().Faces);
    }

    [Fact]
    public void Removals_held_while_nobody_is_there_to_ask_go_ahead_after_a_later_yes()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        for (int i = 0; i < 6; i++) a.Add(a.Write($"font{i}.ttf", "Font" + i, filler: (byte)i));
        Round(a, b, mirror);
        var asked = new List<RemovalNotice>();
        b.Engine.Sharing.AskAboveRemovals = 3;
        // As the window does: the pass gets an answer at once and the person is asked afterwards.
        b.Engine.Sharing.ConfirmRemoval = notice => { asked.Add(notice); return false; };

        a.Engine.Library.Remove(a.Db.GetFaces(new FaceQuery { ManagedOnly = true }).Take(4).Select(f => f.Id).ToList());
        a.Add(a.Write("added.ttf", "Added"));
        Round(a, b, mirror);

        Assert.Equal(4, Assert.Single(asked).Fonts);
        Assert.Equal(7, b.Db.GetCounts().Faces);            // held, but the font added elsewhere was taken in
        Assert.NotNull(b.Font("Added-Regular"));

        b.Engine.Sharing.ApproveRemovals(asked[0]);         // the later yes
        var report = b.Sync();
        Assert.False(report.RemovalsHeld);
        Assert.Equal(3, b.Db.GetCounts().Faces);
        Assert.Single(asked);                               // not asked again
    }

    [Fact]
    public void A_later_yes_does_not_cover_more_removals_than_it_was_given_for()
    {
        using var a = new Computer();
        using var b = new Computer();
        var mirror = new Mirror(a.Folder, b.Folder);
        for (int i = 0; i < 8; i++) a.Add(a.Write($"font{i}.ttf", "Font" + i, filler: (byte)i));
        Round(a, b, mirror);
        var asked = new List<RemovalNotice>();
        b.Engine.Sharing.AskAboveRemovals = 3;
        b.Engine.Sharing.ConfirmRemoval = notice => { asked.Add(notice); return false; };

        a.Engine.Library.Remove(a.Db.GetFaces(new FaceQuery { ManagedOnly = true }).Take(4).Select(f => f.Id).ToList());
        Round(a, b, mirror);
        // That computer removes three more, and its state arrives here before the yes is acted on.
        a.Engine.Library.Remove(a.Db.GetFaces(new FaceQuery { ManagedOnly = true }).Take(3).Select(f => f.Id).ToList());
        a.Sync();
        mirror.Run();
        b.Engine.Sharing.ApproveRemovals(asked[0]);
        b.Sync();

        Assert.Equal(4, b.Db.GetCounts().Faces);            // the four agreed to are gone…
        Assert.Equal(2, asked.Count);
        Assert.Equal(3, asked[1].Fonts);                    // …and the three new ones are asked about, not covered by that yes
    }

    [Fact]
    public void Nothing_is_shared_and_no_state_is_written_until_sharing_is_turned_on()
    {
        using var a = new Computer(share: false);
        a.Add(a.Write("alpha.ttf", "Alpha"));

        var report = a.Sync();

        Assert.False(report.Ran);
        Assert.False(Directory.Exists(Path.Combine(a.Folder, SharedLibrary.FolderName)));
        Assert.Equal(0, a.Db.FactCount());

        a.Engine.SetSharing(true);
        Assert.True(a.Sync().StateWritten);
        Assert.True(File.Exists(a.Engine.Sharing.StateFile));
        // Nothing changed: the state file is left alone, so the mirror has nothing to copy.
        var written = File.GetLastWriteTimeUtc(a.Engine.Sharing.StateFile);
        Thread.Sleep(20);
        Assert.False(a.Sync().StateWritten);
        Assert.Equal(written, File.GetLastWriteTimeUtc(a.Engine.Sharing.StateFile));
    }

    [Fact]
    public void Google_downloads_move_out_of_the_font_folder_and_keep_working()
    {
        using var t = new TestEngine();
        var google = t.Engine.Database.GetOrCreateServiceLibrary(LibraryKind.Google, "Google Fonts");
        string old = Path.Combine(t.Engine.VaultFolder, "Google Fonts", "Example Sans");
        string file = TestFont.Write(old, "ExampleSans-Regular.ttf", "Example Sans");
        File.WriteAllText(Path.Combine(old, "OFL.txt"), "licence");
        var ids = t.Engine.Library.Import(google.Id, new[] { file }, copyToVault: false, storageOverride: StorageKind.Vault, sourceId: "Example Sans").FaceIds;
        t.Engine.Activation.Activate(ids, ActivationMode.Permanent);

        int moved = t.Engine.MoveGoogleDownloadsOutOfFontFolder();

        Assert.Equal(2, moved);
        var face = t.Engine.Database.GetFace(ids[0])!;
        Assert.Equal(Path.Combine(t.Engine.GoogleFonts.FamilyFolder("Example Sans"), "ExampleSans-Regular.ttf"), face.FilePath);
        Assert.False(t.Engine.Library.IsInFontFolder(face.FilePath));
        Assert.True(File.Exists(face.FilePath));
        Assert.Equal(ActivationMode.Permanent, face.Activation);
        Assert.Equal(face.FilePath, Assert.Single(t.Loader.Loaded.Keys));
        Assert.False(Directory.Exists(Path.Combine(t.Engine.VaultFolder, "Google Fonts")));

        // Deactivating a Google font still deletes its download, now that it lives outside the font folder.
        var (_, deleted) = t.Engine.Deactivate(ids);
        Assert.Equal(1, deleted);
        Assert.False(File.Exists(face.FilePath));
    }

    [Fact]
    public void Libraries_and_sets_have_ids_that_are_the_same_on_every_computer()
    {
        using var a = new Computer(share: false);
        Assert.Equal(Database.MainLibraryUid, a.Main.Uid);
        var second = a.Db.CreateLibrary("Second");
        Assert.NotEqual(Database.MainLibraryUid, second.Uid);
        Assert.Equal(32, second.Uid.Length);
        Assert.All(a.Db.GetSmartSets().Where(s => s.BuiltIn), s => Assert.StartsWith("builtin:", s.Uid));
    }
}
