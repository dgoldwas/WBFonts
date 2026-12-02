using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;

namespace WBFonts.Tests;

public class VerifyTests
{
    private static (TestEngine T, long Lib) Library(params string[] families)
    {
        var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary().Id;
        for (int i = 0; i < families.Length; i++) TestFont.Write(t.Fonts, $"{families[i]}.ttf", families[i], filler: (byte)i);
        t.Engine.Library.Import(lib, new[] { t.Fonts }, copyToVault: true);
        return (t, lib);
    }

    private static FaceRow Font(TestEngine t, string family) => t.Engine.Database.GetFaces(new FaceQuery()).Single(f => f.Family == family);

    [Fact]
    public void A_sound_library_verifies_clean()
    {
        var (t, _) = Library("Alpha", "Bravo");
        using var _ = t;
        Assert.Empty(t.Engine.Verify.VerifyDatabase().Issues);
    }

    [Fact]
    public void Verify_database_finds_moved_missing_and_changed_fonts_and_fixes_them()
    {
        var (t, lib) = Library("Alpha", "Bravo", "Charlie", "Delta");
        using var _ = t;
        var db = t.Engine.Database;
        string vault = t.Engine.VaultFolder;
        var alpha = Font(t, "Alpha");
        string movedTo = Path.Combine(vault, "elsewhere", "alpha.ttf");
        Directory.CreateDirectory(Path.GetDirectoryName(movedTo)!);
        File.Move(alpha.FilePath, movedTo);
        File.Delete(Font(t, "Bravo").FilePath);
        var charlie = Font(t, "Charlie");
        File.WriteAllBytes(charlie.FilePath, TestFont.Build("Charlie", "Bold", filler: 9));
        TestFont.Write(Path.Combine(vault, "E"), "echo.ttf", "Echo", filler: 7);
        db.SetFavorite(new[] { alpha.Id }, true);

        var report = t.Engine.Verify.VerifyDatabase();
        var moved = Assert.Single(report.Issues, i => i.Problem == VerifyProblem.Moved);
        Assert.Equal(movedTo, moved.FoundAt);
        Assert.Single(report.Issues, i => i.Problem == VerifyProblem.Missing && i.Font.StartsWith("Bravo"));
        Assert.Single(report.Issues, i => i.Problem == VerifyProblem.Changed && i.FileId == charlie.FileId);
        Assert.DoesNotContain(report.Issues, i => i.Path.EndsWith("echo.ttf"));
        Assert.True(db.GetFace(Font(t, "Bravo").Id)!.Missing);

        var (fixedCount, failed) = t.Engine.Verify.Fix(report.Issues);
        Assert.Equal(2, fixedCount);
        Assert.Empty(failed);
        var now = db.GetFace(alpha.Id)!;
        Assert.Equal(movedTo, now.FilePath);
        Assert.True(now.Favorite);
        Assert.Equal("Bold", db.GetFace(charlie.Id)!.Style);

        var again = t.Engine.Verify.VerifyDatabase();
        Assert.DoesNotContain(again.Issues, i => i.Problem is VerifyProblem.Moved or VerifyProblem.Changed);
    }

    [Fact]
    public void A_file_that_was_only_touched_is_not_reported()
    {
        var (t, _) = Library("Alpha");
        using var _ = t;
        File.SetLastWriteTimeUtc(Font(t, "Alpha").FilePath, DateTime.UtcNow.AddDays(-3));
        Assert.Empty(t.Engine.Verify.VerifyDatabase().Issues);
        Assert.Empty(t.Engine.Verify.VerifyDatabase().Issues);
    }

    [Fact]
    public void Verify_font_folder_finds_damaged_duplicate_and_junk_files()
    {
        var (t, _) = Library("Alpha", "Bravo");
        using var _ = t;
        string vault = t.Engine.VaultFolder;
        var bravo = Font(t, "Bravo");
        var bytes = File.ReadAllBytes(bravo.FilePath);
        File.WriteAllBytes(bravo.FilePath, bytes[..(bytes.Length / 2)]);
        File.Copy(Font(t, "Alpha").FilePath, Path.Combine(vault, "copy of alpha.ttf"));
        File.WriteAllText(Path.Combine(vault, ".DS_Store"), "x");
        File.WriteAllText(Path.Combine(vault, "OFL.txt"), "licence");

        var report = t.Engine.Verify.VerifyFontFolder();
        Assert.Single(report.Issues, i => i.Problem == VerifyProblem.Unreadable && i.Path == bravo.FilePath);
        Assert.Single(report.Issues, i => i.Problem == VerifyProblem.Duplicate && i.Path.EndsWith("copy of alpha.ttf"));
        Assert.DoesNotContain(report.Issues, i => i.Problem == VerifyProblem.NotInLibrary);
        var junk = Assert.Single(report.Issues, i => i.Problem == VerifyProblem.Junk);
        Assert.EndsWith(".DS_Store", junk.Path);

        t.Engine.Verify.Fix(new[] { junk });
        Assert.False(File.Exists(junk.Path));
        Assert.True(File.Exists(Path.Combine(vault, "OFL.txt")));
    }

    [Fact]
    public void Verify_font_folder_finds_fonts_no_library_holds()
    {
        var (t, _) = Library("Alpha");
        using var _ = t;
        TestFont.Write(Path.Combine(t.Engine.VaultFolder, "E"), "echo.ttf", "Echo", filler: 7);
        var report = t.Engine.Verify.VerifyFontFolder();
        Assert.Single(report.Issues, i => i.Problem == VerifyProblem.NotInLibrary && i.Path.EndsWith("echo.ttf"));
        Assert.Empty(t.Engine.Verify.VerifyDatabase().Issues);
    }

    [Fact]
    public void A_real_windows_font_passes_the_structure_check_and_a_cut_short_one_fails()
    {
        string arial = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
        if (!File.Exists(arial)) return;
        var bytes = File.ReadAllBytes(arial);
        Assert.DoesNotContain(FontCheck.Check(bytes), p => p.Severity != CheckSeverity.Info);
        Assert.Contains(FontCheck.Check(bytes[..(bytes.Length * 2 / 3)]), p => p.Severity == CheckSeverity.Error);
        var noLoca = (byte[])bytes.Clone();
        // Point the glyph index at nonsense: the glyph index check must notice.
        int tables = (noLoca[4] << 8) | noLoca[5];
        for (int i = 0; i < tables; i++)
        {
            int rec = 12 + i * 16;
            if (System.Text.Encoding.ASCII.GetString(noLoca, rec, 4) != "loca") continue;
            int off = (noLoca[rec + 8] << 24) | (noLoca[rec + 9] << 16) | (noLoca[rec + 10] << 8) | noLoca[rec + 11];
            for (int b = 0; b < 16; b++) noLoca[off + 8 + b] = 0xFF;
        }
        Assert.Contains(FontCheck.Check(noLoca), p => p.Text.Contains("loca"));
    }
}
