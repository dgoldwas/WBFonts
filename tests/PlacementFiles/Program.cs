using System.IO;
using WBFonts.App;

var folder = Directory.CreateTempSubdirectory();
try
{
    Environment.SetEnvironmentVariable("WBFONTS_DATA", folder.FullName);
    var path = WindowPlacement.FilePath;
    if (!path.StartsWith(folder.FullName + Path.DirectorySeparatorChar)) throw new InvalidOperationException();
    var rect = new PixelRect(10, 20, 800, 600);
    var place = new SavedPlacement(rect, false, "screen", rect, 1);
    void Save(string name) => WindowPlacement.Save(name, place);
    bool Found(string name) => WindowPlacement.Load(name) == place;

    Save("main");
    Hold(path, FileShare.None, () => Check(Found("main"), "read"));
    Hold(path, FileShare.Read, () => Save("help"));
    Check(Found("help"), "replace");
    Hold(path, FileShare.None, () => Save("prefs"));
    Check(Found("main") && Found("prefs"), "merge");
    // Delete sharing permits replacement while denying reads.
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Delete)) Save("unreadable");
    Check(Found("main") && !Found("unreadable"), "refused read must not erase other windows");
    var before = File.ReadAllText(path);
    using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) Save("blocked");
    Check(File.ReadAllText(path) == before, "persistent lock");
    Parallel.Invoke(() => Save("first"), () => Save("second"));
    Check(Found("first") && Found("second"), "two windows");
    foreach (var damage in new[] { "", "{" })
    {
        File.WriteAllText(path, damage);
        Check(!Found("main"), "damaged");
    }
}
finally { folder.Delete(true); }

static void Hold(string path, FileShare share, Action action)
{
    using var held = File.Open(path, FileMode.Open, FileAccess.Read, share);
    var release = new Thread(() => { Thread.Sleep(60); held.Dispose(); });
    release.Start();
    try { action(); }
    finally { release.Join(); }
}

static void Check(bool ok, string name)
{
    Console.WriteLine($"{name}: {ok}");
    if (!ok) Environment.ExitCode = 1;
}
