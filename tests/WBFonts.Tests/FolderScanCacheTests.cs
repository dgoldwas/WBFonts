using WBFonts.Core.Fonts;
using WBFonts.Core.Library;

namespace WBFonts.Tests;

public class FolderScanCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wbfonts-tests", Guid.NewGuid().ToString("N"));
    private string Fonts => Path.Combine(_root, "Fonts");
    private string Data => Path.Combine(_root, "data");

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Searches the folder as the window does; returns the faces found and how many files were read rather than reused.</summary>
    private (List<FontFaceInfo> Faces, int Read) Search(string folder)
    {
        var cache = FolderScanCache.Load(folder, Data);
        var faces = new List<FontFaceInfo>();
        int read = 0;
        foreach (var file in cache.CollectFontFiles())
        {
            if (!cache.TryGet(file, out var found))
            {
                read++;
                try { found = FontReader.ReadFile(file.FullName); } catch (FontParseException) { found = null; }
                cache.Put(file, found);
            }
            if (found is not null) faces.AddRange(found);
        }
        cache.Save(complete: true);
        return (faces, read);
    }

    [Fact]
    public void Searching_a_folder_again_reads_only_new_and_changed_files()
    {
        TestFont.Write(Path.Combine(Fonts, "A"), "a.ttf", "Alpha", "Regular", "Alpha-Regular");
        string b = TestFont.Write(Path.Combine(Fonts, "B"), "b.ttf", "Bravo", "Regular", "Bravo-Regular");
        File.WriteAllText(Path.Combine(Fonts, "broken.otf"), "not a font");

        var first = Search(Fonts);
        Assert.Equal(3, first.Read);
        Assert.Equal(2, first.Faces.Count);
        Assert.True(File.Exists(FolderScanCache.PathFor(Fonts)), "the cache is kept in the searched folder");
        Assert.True(FolderScanCache.ExistsFor(Fonts, Data));

        var second = Search(Fonts);
        Assert.Equal(0, second.Read);
        var alpha = second.Faces.Single(f => f.PostScriptName == "Alpha-Regular");
        Assert.Equal(Path.Combine(Fonts, "A", "a.ttf"), alpha.FilePath);
        Assert.Equal(first.Faces.Single(f => f.PostScriptName == "Alpha-Regular").Fingerprint, alpha.Fingerprint);

        // A changed file is read again, a new one is read, a deleted one is gone.
        File.Delete(b);
        TestFont.Write(Path.Combine(Fonts, "B"), "b.ttf", "Bravo", "Bold", "Bravo-Bold", filler: 7);
        File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddMinutes(1));
        TestFont.Write(Fonts, "c.ttf", "Charlie", "Regular", "Charlie-Regular");
        File.Delete(Path.Combine(Fonts, "A", "a.ttf"));

        var third = Search(Fonts);
        Assert.Equal(2, third.Read);
        Assert.Equal(new[] { "Bravo-Bold", "Charlie-Regular" }, third.Faces.Select(f => f.PostScriptName).OrderBy(n => n));
    }

    [Fact]
    public void The_cache_still_works_after_the_folder_moves()
    {
        TestFont.Write(Fonts, "a.ttf", "Alpha", "Regular", "Alpha-Regular");
        Search(Fonts);
        string moved = Path.Combine(_root, "Elsewhere");
        Directory.Move(Fonts, moved);

        var again = Search(moved);
        Assert.Equal(0, again.Read);
        Assert.Equal(Path.Combine(moved, "a.ttf"), again.Faces.Single().FilePath);
    }
}
