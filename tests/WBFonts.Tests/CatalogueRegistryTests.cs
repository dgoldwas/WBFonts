using System.Text.Json.Nodes;
using WBFonts.Core;

namespace WBFonts.Tests;

/// <summary>catalogues.json, which says which library database to open, while another program holds it.</summary>
[Collection("ui")] // the start window reads the same file
public sealed class CatalogueRegistryTests : IDisposable
{
    private static string FilePath => Path.Combine(Engine.DefaultDataFolder, "catalogues.json");
    private const string Mine = @"C:\nowhere\Mine.wbfonts", Other = @"C:\nowhere\Other.wbfonts", Next = @"C:\nowhere\Next.wbfonts";
    private readonly string? _before = File.Exists(FilePath) ? File.ReadAllText(FilePath) : null;

    public CatalogueRegistryTests()
    {
        Directory.CreateDirectory(Engine.DefaultDataFolder);
        File.Delete(FilePath);
        CatalogueRegistry.SetCurrent(Other);
        CatalogueRegistry.SetCurrent(Mine);
    }

    public void Dispose()
    {
        if (_before is null) File.Delete(FilePath); else File.WriteAllText(FilePath, _before);
    }

    private static string[] Listed() => JsonNode.Parse(File.ReadAllText(FilePath))!["Recent"]!.AsArray().Select(n => (string)n!).ToArray();

    private static void WhileBrieflyHeld(FileShare share, Action act)
    {
        var held = File.Open(FilePath, FileMode.Open, FileAccess.Read, share);
        var release = new Thread(() => { Thread.Sleep(60); held.Dispose(); });
        release.Start();
        try { act(); }
        finally { release.Join(); }
    }

    [Fact]
    public void The_open_database_is_found_when_the_file_is_briefly_held() =>
        WhileBrieflyHeld(FileShare.None, () => Assert.Equal(Mine, CatalogueRegistry.Current));

    [Theory]
    [InlineData(FileShare.None)] // refuses reading
    [InlineData(FileShare.Read)] // refuses replacing
    public void A_change_waits_for_the_file_and_keeps_the_recent_ones(FileShare share)
    {
        WhileBrieflyHeld(share, () => CatalogueRegistry.SetCurrent(Next));
        Assert.Equal(Next, CatalogueRegistry.Current);
        Assert.Equal([Next, Mine, Other], Listed());
        WhileBrieflyHeld(share, () => CatalogueRegistry.Forget(Other));
        Assert.Equal([Next, Mine], Listed());
    }

    [Theory]
    [InlineData(FileShare.None)]
    [InlineData(FileShare.Delete)] // can't be read, but could be replaced
    public void A_file_that_cant_be_read_is_never_replaced(FileShare share)
    {
        string before = File.ReadAllText(FilePath);
        using (File.Open(FilePath, FileMode.Open, FileAccess.Read, share))
        {
            CatalogueRegistry.SetCurrent(Next);
            CatalogueRegistry.SetCurrent(null);
            CatalogueRegistry.Forget(Other);
        }
        Assert.Equal(before, File.ReadAllText(FilePath));
    }

    [Fact]
    public void Another_database_is_not_opened_when_the_file_cant_be_read()
    {
        // As WBFonts does when it starts: open what the file names, and record that as the open one.
        string? opened;
        using (File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try { opened = CatalogueRegistry.Current; }
            catch (IOException ex) { Assert.Contains("catalogues.json", ex.Message); return; }
        }
        CatalogueRegistry.SetCurrent(opened);
        Assert.Equal(Mine, CatalogueRegistry.Current);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    public void A_damaged_file_starts_over(string damage)
    {
        File.WriteAllText(FilePath, damage);
        Assert.Equal(CatalogueRegistry.DefaultCatalogue, CatalogueRegistry.Current);
        CatalogueRegistry.SetCurrent(Next);
        Assert.Equal([Next], Listed());
    }
}
