using System.IO.Compression;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;
using WBFonts.Core.Sources;

namespace WBFonts.Tests;

public class RelinkTests
{
    [Fact]
    public void Fonts_are_repointed_at_copies_found_in_subfolders_and_keep_their_place()
    {
        using var t = new TestEngine();
        var db = t.Engine.Database;
        var lib = t.Engine.EnsureDefaultLibrary();
        // "old" stands for the Suitcase vault the library was imported from.
        string old = Path.Combine(t.Root, "old");
        string alpha = TestFont.Write(old, "ALPHA-REGULAR.TTF", "Alpha");
        string beta = TestFont.Write(old, "BETA-REGULAR.TTF", "Beta");
        TestFont.Write(old, "GAMMA-REGULAR.TTF", "Gamma");
        t.Engine.Library.Import(lib.Id, new[] { old }, copyToVault: false);
        var faces = db.GetFaces(new FaceQuery { LibraryId = lib.Id });
        var set = db.CreateSet(lib.Id, "Client");
        db.AddFacesToSet(set.Id, faces.Select(f => f.Id).ToList());
        db.SetFavorite(new[] { faces.Single(f => f.Family == "Alpha").Id }, true);
        t.Engine.Activation.Activate(new[] { faces.Single(f => f.Family == "Beta").Id }, ActivationMode.Permanent);

        // The user's own copies: renamed and nested, one a newer build under the same name and version, one absent.
        string local = Path.Combine(t.Root, "My Fonts");
        File.Copy(alpha, Path.Combine(Directory.CreateDirectory(Path.Combine(local, "A", "deep")).FullName, "Alpha renamed.ttf"));
        string betaLocal = Path.Combine(Directory.CreateDirectory(Path.Combine(local, "B")).FullName, "Beta.ttf");
        File.WriteAllBytes(betaLocal, TestFont.Build("Beta", filler: 7));

        var plan = t.Engine.Relink.Plan(faces, local);
        Assert.Equal((2, 1, 1, 1, 0), (plan.FilesScanned, plan.Exact.Count, plan.SameNameAndVersion.Count, plan.NotFound.Count, plan.AlreadyThere));
        Assert.Equal("Gamma", plan.NotFound[0].Family);

        // Only identical fonts move unless the looser match is accepted.
        Assert.Equal(1, t.Engine.Relink.Apply(plan, includeSameNameAndVersion: false).Relinked);
        var after = db.GetFaces(new FaceQuery { LibraryId = lib.Id });
        Assert.EndsWith("Alpha renamed.ttf", after.Single(f => f.Family == "Alpha").FilePath);
        Assert.Equal(beta, after.Single(f => f.Family == "Beta").FilePath);

        var second = t.Engine.Relink.Apply(t.Engine.Relink.Plan(after, local), includeSameNameAndVersion: true);
        Assert.Equal(1, second.Relinked);
        after = db.GetFaces(new FaceQuery { LibraryId = lib.Id });
        var relinkedBeta = after.Single(f => f.Family == "Beta");
        Assert.Equal(betaLocal, relinkedBeta.FilePath);
        // The active font was switched to the new file, same ids, same set, same favourite; nothing was deleted.
        Assert.Equal(ActivationMode.Permanent, relinkedBeta.Activation);
        Assert.Equal(new[] { betaLocal }, t.Loader.Loaded.Keys);
        Assert.Equal(faces.Select(f => f.Id).Order(), after.Select(f => f.Id).Order());
        Assert.Equal(3, db.GetFaces(new FaceQuery { SetId = set.Id }).Count);
        Assert.Equal("Alpha", Assert.Single(db.GetFaces(new FaceQuery { Favorite = true })).Family);
        Assert.True(File.Exists(alpha) && File.Exists(beta));
        Assert.Equal(2, t.Engine.Relink.Plan(after, local).AlreadyThere);
    }

    [Fact]
    public void Relinking_a_vault_font_drops_the_vault_copy_and_never_merges_into_another_entry()
    {
        using var t = new TestEngine();
        var db = t.Engine.Database;
        var lib = t.Engine.EnsureDefaultLibrary();
        string source = TestFont.Write(t.Fonts, "alpha.ttf", "Alpha");
        t.Engine.Library.Import(lib.Id, new[] { source }, copyToVault: true);
        var face = Assert.Single(db.GetFaces(new FaceQuery { LibraryId = lib.Id }));
        string vaultCopy = face.FilePath;

        var result = t.Engine.Relink.Apply(t.Engine.Relink.Plan(new[] { face }, t.Fonts), false);
        Assert.Equal((1, 1), (result.Relinked, result.VaultCopiesDeleted));
        Assert.False(File.Exists(vaultCopy));
        face = db.GetFace(face.Id)!;
        Assert.Equal((source, StorageKind.InPlace), (face.FilePath, face.Storage));

        // A second library entry cannot be pointed at a file that is already catalogued.
        var other = db.CreateLibrary("Other");
        string twin = TestFont.Write(Path.Combine(t.Root, "twin"), "alpha copy.ttf", "Alpha");
        var twinId = t.Engine.Library.Import(other.Id, new[] { twin }, copyToVault: false).FaceIds.Single();
        var blocked = t.Engine.Relink.Apply(t.Engine.Relink.Plan(new[] { db.GetFace(twinId)! }, t.Fonts), false);
        Assert.Equal(0, blocked.Relinked);
        Assert.Single(blocked.Skipped);
    }
}

public class SystemFontSwitchTests
{
    private static (TestEngine T, string Mine, string User) Setup()
    {
        var t = new TestEngine();
        string mine = TestFont.Write(Path.Combine(t.Root, "allusers"), "Bespoke-Regular.ttf", "Bespoke");
        string user = TestFont.Write(Path.Combine(t.Root, "peruser"), "Personal-Regular.ttf", "Personal");
        t.Registry.Write(true, false, "Bespoke (TrueType)", mine);
        t.Registry.Write(false, false, "Personal (TrueType)", user);
        t.Engine.SystemFonts.Refresh();
        return (t, mine, user);
    }

    [Fact]
    public void Turning_a_font_off_moves_its_registry_line_aside_and_back_again()
    {
        var (t, mine, user) = Setup();
        using var _ = t;
        var db = t.Engine.Database;
        Assert.False(t.Engine.SystemFonts.Refresh().Changed);
        t.Loader.Add(mine);

        var off = t.Engine.SystemSwitch.TurnOff(new[] { mine, user });
        Assert.Equal(2, off.Changed);
        Assert.Empty(t.Registry.Read(true, false));
        Assert.Equal(("Bespoke (TrueType)", mine), Assert.Single(t.Registry.Read(true, true)));
        Assert.Empty(t.Loader.Loaded);
        Assert.True(File.Exists(mine));

        // The fonts stay in the Windows library, shown as off, and no longer block a managed font of the same name.
        Assert.True(t.Engine.SystemFonts.Refresh().Changed);
        Assert.False(t.Engine.SystemFonts.Refresh().Changed);
        var listed = db.GetFaces(new FaceQuery { LibraryKind = LibraryKind.System });
        Assert.Equal(2, listed.Count);
        Assert.All(listed, f => Assert.Equal((ActivationMode.Inactive, SystemFontsSource.TurnedOffState), (f.Activation, f.ExternalState)));
        string same = TestFont.Write(t.Fonts, "bespoke.ttf", "Bespoke", version: "Version 2.000");
        var ids = t.Engine.Library.Import(t.Engine.EnsureDefaultLibrary().Id, new[] { same }, false).FaceIds;
        Assert.True(t.Engine.Activation.Activate(ids, ActivationMode.Temporary).Succeeded);

        var on = t.Engine.SystemSwitch.TurnOnAll();
        Assert.Equal(2, on.Changed);
        Assert.Equal(("Bespoke (TrueType)", mine), Assert.Single(t.Registry.Read(true, false)));
        Assert.Empty(t.Registry.Read(true, true));
        Assert.Empty(t.Registry.Read(false, true));
        Assert.True(t.Loader.Loaded.ContainsKey(mine));
        t.Engine.SystemFonts.Refresh();
        Assert.All(db.GetFaces(new FaceQuery { LibraryKind = LibraryKind.System }), f => Assert.Equal(ActivationMode.External, f.Activation));
    }

    [Fact]
    public void All_users_fonts_wait_for_elevation_and_fonts_windows_needs_are_refused()
    {
        var (t, mine, user) = Setup();
        using var _ = t;
        t.Registry.CanWriteMachine = false;
        var r = t.Engine.SystemSwitch.TurnOff(new[] { mine, user });
        Assert.Equal(1, r.Changed);
        Assert.Equal(mine, Assert.Single(r.NeedElevation));
        Assert.Single(t.Registry.Read(true, false)); // untouched

        string windowsFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        Assert.True(SystemFontSwitch.IsProtected(Path.Combine(windowsFonts, "segoeui.ttf")));
        Assert.True(SystemFontSwitch.IsProtected(Path.Combine(windowsFonts, "arialbd.ttf")));
        Assert.True(SystemFontSwitch.IsProtected(Path.Combine(windowsFonts, "8514fix.fon")));
        Assert.False(SystemFontSwitch.IsProtected(Path.Combine(windowsFonts, "Raleway-Bold.ttf")));
        Assert.False(SystemFontSwitch.IsProtected(mine));
        string segoe = Path.Combine(windowsFonts, "segoeui.ttf");
        t.Registry.CanWriteMachine = true;
        t.Registry.Write(true, false, "Segoe UI (TrueType)", "segoeui.ttf");
        Assert.Equal(segoe, Assert.Single(t.Engine.SystemSwitch.TurnOff(new[] { segoe }).Protected));
        Assert.Contains(t.Registry.Read(true, false), v => v.Name == "Segoe UI (TrueType)");
    }
}

public class ShapeMatcherTests
{
    private static byte[] Glyph(int size, Func<int, int, bool> ink)
    {
        var bitmap = new byte[size * size];
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) if (ink(x, y)) bitmap[y * size + x] = 255;
        return bitmap;
    }

    private static byte[] Font(int stroke)
    {
        var features = new byte[ShapeMatcher.Length];
        byte[] bar = Glyph(64, (x, y) => x is >= 10 and < 50 && y is >= 8 and < 56 && (x < 10 + stroke || x >= 50 - stroke)); // an "H" without its crossbar
        for (int i = 0; i < ShapeMatcher.Characters.Length; i++)
            ShapeMatcher.Encode(bar, 64, 64, ShapeMatcher.InkHeight(bar, 64, 64), features.AsSpan(i * ShapeMatcher.PerCharacter));
        return features;
    }

    [Fact]
    public void Closer_weights_rank_closer_and_size_or_position_do_not_matter()
    {
        byte[] light = Font(4), medium = Font(8), heavy = Font(16);
        Assert.Equal(0, ShapeMatcher.Distance(light, light));
        Assert.True(ShapeMatcher.Distance(light, medium) < ShapeMatcher.Distance(light, heavy));

        var ranked = ShapeMatcher.Rank(light, new Dictionary<long, byte[]> { [1] = light, [2] = heavy, [3] = medium, [4] = Array.Empty<byte>() }, 10, exclude: 1);
        Assert.Equal(new long[] { 3, 2 }, ranked.Select(r => r.FaceId));

        // The same shape drawn twice as large and somewhere else reduces to the same features.
        byte[] small = Glyph(64, (x, y) => x is >= 4 and < 24 && y is >= 4 and < 44);
        byte[] large = Glyph(128, (x, y) => x is >= 60 and < 100 && y is >= 30 and < 110);
        var a = new byte[ShapeMatcher.PerCharacter];
        var b = new byte[ShapeMatcher.PerCharacter];
        Assert.True(ShapeMatcher.Encode(small, 64, 64, 40, a));
        Assert.True(ShapeMatcher.Encode(large, 128, 128, 80, b));
        Assert.Equal(a, b);
        Assert.False(ShapeMatcher.Encode(new byte[64 * 64], 64, 64, 40, a));
    }
}

public class CollectAndArchiveTests
{
    [Fact]
    public void Collecting_copies_the_fonts_and_writes_a_report()
    {
        using var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary();
        TestFont.Write(t.Fonts, "a.ttf", "Alpha", "Regular");
        TestFont.Write(t.Fonts, "b.ttf", "Alpha", "Bold");
        var ids = t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: true).FaceIds;
        string output = Path.Combine(t.Root, "out");
        Directory.CreateDirectory(output);

        var folder = t.Engine.Library.Collect(ids, output, "Job 42", zip: false);
        Assert.Equal((2, 2, 0, 0), (folder.FilesCopied, folder.FontsListed, folder.AdobeLeftOut, folder.Missing));
        Assert.True(File.Exists(Path.Combine(folder.Location, "Alpha", "Alpha-Bold.ttf")));
        string report = File.ReadAllText(Path.Combine(folder.Location, "Fonts in this collection.txt"));
        Assert.Contains("Alpha-Regular", report);

        var zipped = t.Engine.Library.Collect(ids, output, "Job 42", zip: true);
        Assert.EndsWith("Job 42 (2).zip", zipped.Location);
        using var zip = ZipFile.OpenRead(zipped.Location);
        Assert.Equal(3, zip.Entries.Count);
    }

    [Fact]
    public void An_archive_restores_the_catalogue_and_fonts_into_another_folder()
    {
        using var t = new TestEngine();
        var db = t.Engine.Database;
        var lib = db.CreateLibrary("Clients");
        string vaulted = TestFont.Write(t.Fonts, "alpha.ttf", "Alpha");
        string inPlace = TestFont.Write(Path.Combine(t.Root, "elsewhere"), "beta.ttf", "Beta");
        var alphaId = t.Engine.Library.Import(lib.Id, new[] { vaulted }, copyToVault: true).FaceIds.Single();
        var betaId = t.Engine.Library.Import(lib.Id, new[] { inPlace }, copyToVault: false).FaceIds.Single();
        var set = db.CreateSet(lib.Id, "Acme");
        db.AddFacesToSet(set.Id, new[] { alphaId, betaId });
        db.AddTag(new[] { alphaId }, "headline");
        t.Engine.Activation.Activate(new[] { alphaId }, ActivationMode.Permanent);
        t.Engine.Activation.Activate(new[] { betaId }, ActivationMode.Temporary);

        string archive = Path.Combine(t.Root, "backup.wbfonts");
        var created = ArchiveService.Create(db, t.Engine.VaultFolder, archive, includeInPlace: true);
        Assert.Equal(2, created.FontFiles);
        Assert.Equal((2, true), (ArchiveService.ReadManifest(archive).Faces, ArchiveService.ReadManifest(archive).IncludesFontsLeftInPlace));
        Assert.Throws<IOException>(() => ArchiveService.Create(db, t.Engine.VaultFolder, archive, true)); // never overwrites

        // Restore on "another computer": a different data folder that already holds something.
        string elsewhere = Path.Combine(t.Root, "second machine");
        Directory.CreateDirectory(Path.Combine(elsewhere, "Vault"));
        File.WriteAllText(Path.Combine(elsewhere, "Vault", "old.txt"), "previous vault");
        var restored = ArchiveService.Restore(archive, elsewhere);
        Assert.Equal((2, 0), (restored.Faces, restored.MissingFiles));
        Assert.True(File.Exists(Path.Combine(restored.BackupFolder!, "Vault", "old.txt")));

        using (var copy = new Database(Path.Combine(elsewhere, "wbfonts.db")))
        {
            var faces = copy.GetFaces(new FaceQuery { SetId = copy.GetSets().Single(s => s.Name == "Acme").Id });
            Assert.Equal(new[] { "Alpha", "Beta" }, faces.Select(f => f.Family));
            Assert.All(faces, f =>
            {
                Assert.Equal(StorageKind.Vault, f.Storage);
                Assert.StartsWith(Path.Combine(elsewhere, "Vault"), f.FilePath);
                Assert.True(File.Exists(f.FilePath));
            });
            Assert.Equal("Alpha", Assert.Single(copy.GetFaces(new FaceQuery { Tag = "headline" })).Family);
            // Fonts kept active stay marked and load at the next start; temporary ones are simply off.
            Assert.Equal(ActivationMode.Permanent, faces.Single(f => f.Family == "Alpha").Activation);
            Assert.Equal(ActivationMode.Inactive, faces.Single(f => f.Family == "Beta").Activation);
            Assert.Equal("true", copy.GetSetting(WBFonts.Core.Activation.ActivationService.ReapplySetting));
        }
        // The original catalogue is untouched by archiving.
        Assert.Equal(StorageKind.InPlace, db.GetFace(betaId)!.Storage);
    }

    [Fact]
    public void A_restore_refuses_archives_that_are_not_ours_or_try_to_escape_the_folder()
    {
        using var t = new TestEngine();
        string notOurs = Path.Combine(t.Root, "random.zip");
        using (var zip = ZipFile.Open(notOurs, ZipArchiveMode.Create)) zip.CreateEntry("hello.txt");
        Assert.Throws<InvalidDataException>(() => ArchiveService.Restore(notOurs, Path.Combine(t.Root, "target")));

        string good = Path.Combine(t.Root, "good.wbfonts");
        ArchiveService.Create(t.Engine.Database, t.Engine.VaultFolder, good, false);
        string evil = Path.Combine(t.Root, "evil.wbfonts");
        File.Copy(good, evil);
        using (var zip = ZipFile.Open(evil, ZipArchiveMode.Update)) zip.CreateEntry("Vault/../../escaped.txt");
        string target = Path.Combine(t.Root, "target2");
        Assert.Throws<InvalidDataException>(() => ArchiveService.Restore(evil, target));
        Assert.False(File.Exists(Path.Combine(t.Root, "escaped.txt")));
        Assert.False(File.Exists(Path.Combine(target, "wbfonts.db"))); // nothing was put in place
    }

    [Fact]
    public void A_restored_catalogue_reloads_its_kept_active_fonts_once()
    {
        using var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary();
        string font = TestFont.Write(t.Fonts, "alpha.ttf", "Alpha");
        var id = t.Engine.Library.Import(lib.Id, new[] { font }, false).FaceIds;
        t.Engine.Activation.Activate(id, ActivationMode.Permanent);
        t.Loader.Loaded.Clear();                       // as if the catalogue had just been restored in a running session
        t.Session.IsMarked = true;
        t.Engine.Database.SetSetting(WBFonts.Core.Activation.ActivationService.ReapplySetting, "true");
        t.Engine.Activation.RestoreSession();
        Assert.Equal(1, t.Loader.Loaded[font]);
        t.Engine.Activation.RestoreSession();
        Assert.Equal(1, t.Loader.Loaded[font]);
    }
}

public class UpdateTests
{
    private static string Release(string tag, bool draft = false, bool prerelease = false, string asset = "WBFonts-2026.12.01.1-Setup.exe", string? digest = "sha256:ABCDEF") =>
        "{\"tag_name\":\"" + tag + "\",\"name\":\"WBFonts " + tag.TrimStart('v') + "\",\"draft\":" + (draft ? "true" : "false") + ",\"prerelease\":" + (prerelease ? "true" : "false") +
        ",\"html_url\":\"https://github.com/dgoldwas/WBFonts/releases/tag/" + tag + "\",\"assets\":[{\"name\":\"notes.txt\",\"url\":\"https://api.github.com/a/1\",\"size\":10}," +
        "{\"name\":\"" + asset + "\",\"url\":\"https://api.github.com/a/2\",\"size\":97000000" + (digest is null ? "" : ",\"digest\":\"" + digest + "\"") + "}]}";

    [Fact]
    public void A_newer_release_with_an_installer_is_offered()
    {
        var update = WBFonts.Core.Updates.UpdateService.ParseLatestRelease(Release("v2026.12.01.1"), "2026.11.27.2");
        Assert.NotNull(update);
        Assert.Equal(("2026.12.01.1", "WBFonts-2026.12.01.1-Setup.exe", "https://api.github.com/a/2", 97000000L, "abcdef"),
            (update!.Version, update.AssetName, update.AssetApiUrl, update.Size, update.Sha256));
        Assert.Null(WBFonts.Core.Updates.UpdateService.ParseLatestRelease(Release("v2026.12.01.1", digest: null), "2026.11.27.2")!.Sha256);
    }

    [Fact]
    public void Same_older_draft_prerelease_and_installerless_releases_are_not()
    {
        var parse = WBFonts.Core.Updates.UpdateService.ParseLatestRelease;
        Assert.Null(parse(Release("v2026.11.27.2"), "2026.11.27.2"));
        Assert.Null(parse(Release("v2026.11.01.9"), "2026.11.27.2"));
        Assert.Null(parse(Release("v2026.12.01.1", draft: true), "2026.11.27.2"));
        Assert.Null(parse(Release("v2026.12.01.1", prerelease: true), "2026.11.27.2"));
        Assert.Null(parse(Release("v2026.12.01.1", asset: "WBFonts-portable.zip"), "2026.11.27.2"));
    }

    [Fact]
    public void Versions_compare_by_number_not_as_text()
    {
        Assert.True(WBFonts.Core.Updates.UpdateService.IsNewer("2026.11.27.10", "2026.11.27.9"));
        Assert.False(WBFonts.Core.Updates.UpdateService.IsNewer("2026.11.27.2", "2026.11.27.2"));
        Assert.False(WBFonts.Core.Updates.UpdateService.IsNewer("not-a-version", "2026.11.27.2"));
        Assert.True(WBFonts.Core.Updates.UpdateService.IsNewer("2026.11.27.2", "unknown"));
    }
}
