using System.Globalization;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.Core.Sources;

public sealed record SourceRefresh(int Added, int Removed, int Total, int Unreadable)
{
    // Replacements and activation changes can leave the file count unchanged.
    public bool Updated { get; init; }
    public bool Changed => Added != 0 || Removed != 0 || Updated;
}

/// <summary>
/// Mirrors the fonts installed in Windows (for all users and for the current user) into a read-only
/// library, so they can be browsed and so activation can detect name clashes with them. Fonts that
/// WBFonts has turned off stay in the library, shown as off.
/// </summary>
public sealed class SystemFontsSource(Database db, IFontRegistry registry)
{
    public const string LibraryName = "Windows Fonts";
    public const string InstalledState = "Installed in Windows";
    public const string TurnedOffState = "Turned off in Windows";

    private static bool IsOutlineFont(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Equals(".ttf", StringComparison.OrdinalIgnoreCase) || ext.Equals(".otf", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ttc", StringComparison.OrdinalIgnoreCase) || ext.Equals(".otc", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Font files Windows lists, mapped to whether each is on (true) or turned off by WBFonts (false).</summary>
    public IReadOnlyDictionary<string, bool> ListedFiles()
    {
        var files = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (bool turnedOff in new[] { true, false }) // read "on" last so a font listed both ways counts as on
            foreach (bool machine in new[] { true, false })
                foreach (var (_, file) in registry.Read(machine, turnedOff))
                {
                    string path = SystemFontSwitch.ResolvePath(file);
                    if (IsOutlineFont(path) && File.Exists(path)) files[path] = !turnedOff;
                }
        return files;
    }

    public SourceRefresh Refresh()
    {
        var library = db.GetOrCreateServiceLibrary(LibraryKind.System, LibraryName);
        var listed = ListedFiles();
        var known = db.GetFiles(StorageKind.System).ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        int added = 0, unreadable = 0;
        bool updated = false;
        db.InTransaction(() =>
        {
            foreach (var (path, on) in listed)
            {
                var info = new FileInfo(path);
                string modified = info.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture);
                var mode = on ? ActivationMode.External : ActivationMode.Inactive;
                string state = on ? InstalledState : TurnedOffState;
                if (known.TryGetValue(path, out var existing))
                {
                    if (existing.Size == info.Length && existing.Modified == modified)
                    {
                        if (existing.Activation != mode)
                        {
                            db.SetFileExternalState(existing.Id, mode, state);
                            updated = true;
                        }
                        continue;
                    }
                    updated = true;
                    db.RemoveFile(existing.Id); // the file was replaced: read it again
                }
                else if (db.FindFileId(path) is not null) continue; // already catalogued by the user as an in-place font
                try
                {
                    db.AddFile(library.Id, FontReader.ReadFile(path), StorageKind.System, mode, externalState: state);
                    added++;
                }
                catch (FontParseException) { unreadable++; }
            }
        });
        int removed = db.RemoveFilesNotIn(StorageKind.System, listed.Keys.ToList());
        return new SourceRefresh(added, removed, listed.Count, unreadable) { Updated = updated };
    }
}
