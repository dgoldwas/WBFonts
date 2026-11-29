using System.Globalization;

namespace WBFonts.Core.Data;

// What Verify database asks of the catalogue itself.
public sealed partial class Database
{
    /// <summary>What SQLite's own integrity and foreign-key checks report; empty when the catalogue is sound.</summary>
    public IReadOnlyList<string> IntegrityProblems()
    {
        var problems = Query("PRAGMA integrity_check", r => r.GetString(0)).Where(s => s != "ok").Take(20).ToList();
        foreach (var (table, parent) in Query("PRAGMA foreign_key_check", r => (r.GetString(0), r.GetString(2))).Distinct().Take(20))
            problems.Add($"Rows in '{table}' point at '{parent}' rows that don't exist.");
        return problems;
    }

    /// <summary>File records no font refers to.</summary>
    public IReadOnlyList<(long Id, string Path)> GetFilesWithoutFaces() =>
        Query("SELECT id, path FROM font_file f WHERE NOT EXISTS (SELECT 1 FROM face WHERE face.file_id=f.id)", r => (r.GetInt64(0), r.GetString(1)));

    /// <summary>Records a file's current size and date, after finding it unchanged inside.</summary>
    public void UpdateFileStamp(long fileId)
    {
        string path = Scalar<string?>("SELECT path FROM font_file WHERE id=@p0", fileId) ?? "";
        var info = new FileInfo(path);
        if (!info.Exists) return;
        Exec("UPDATE font_file SET size=@p1, modified=@p2 WHERE id=@p0", fileId, info.Length, info.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture));
    }

    /// <summary>Forgets that a corrected font's original was kept, when that file is gone. The names it had are still remembered.</summary>
    public void ForgetOriginalRecord(long fileId) => Exec("DELETE FROM file_original WHERE file_id=@p0", fileId);
}
