using System.IO.Compression;
using System.Text.Json;
using WBFonts.Core.Activation;
using WBFonts.Core.Data;

namespace WBFonts.Core.Library;

public sealed record ArchiveManifest(int Format, string Created, string VaultRoot, int Faces, int Files, bool IncludesFontsLeftInPlace);

public sealed record ArchiveResult(string Path, int FontFiles, long Bytes);

public sealed record RestoreResult(string? BackupFolder, int Faces, int MissingFiles);

/// <summary>
/// Vault archives: one file holding the catalogue (libraries, sets, tags, favourites, notes) and the
/// font files in the vault, for backing up or moving to another computer. Restoring replaces the
/// catalogue and vault in a data folder; whatever was there is moved aside into a Backup folder, not deleted.
/// </summary>
public static class ArchiveService
{
    public const int Format = 1;
    private const string ManifestName = "manifest.json", CatalogueName = "wbfonts.db", VaultPrefix = "Vault/";
    private const string PendingFile = "restore.pending";

    /// <param name="includeInPlace">Also pack fonts that were left in place, so the archive is complete on its own.</param>
    public static ArchiveResult Create(Database db, string vaultRoot, string archivePath, bool includeInPlace,
        IProgress<ImportProgress>? progress = null, CancellationToken cancel = default)
    {
        if (File.Exists(archivePath)) throw new IOException("A file with that name already exists.");
        string work = Path.Combine(Path.GetTempPath(), "wbfonts-archive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string copy = Path.Combine(work, CatalogueName);
            db.BackupTo(copy);
            var extra = new List<(string Source, string Entry)>();
            int faces, files;
            using (var snapshot = new Database(copy))
            {
                if (includeInPlace)
                {
                    // In the archived catalogue these fonts become vault fonts under Vault\Restored.
                    foreach (var f in snapshot.GetFiles(StorageKind.InPlace))
                    {
                        if (!File.Exists(f.Path)) continue;
                        var record = snapshot.GetFile(f.Id)!;
                        string relative = Path.Combine("Restored", f.Id.ToString(), Path.GetFileName(f.Path));
                        extra.Add((f.Path, VaultPrefix + relative.Replace('\\', '/')));
                        string? companion = null;
                        if (record.CompanionPath is not null && File.Exists(record.CompanionPath))
                        {
                            string companionRelative = Path.Combine("Restored", f.Id.ToString(), Path.GetFileName(record.CompanionPath));
                            extra.Add((record.CompanionPath, VaultPrefix + companionRelative.Replace('\\', '/')));
                            companion = Path.Combine(vaultRoot, companionRelative);
                        }
                        snapshot.RelinkFile(f.Id, Path.Combine(vaultRoot, relative), companion, StorageKind.Vault);
                    }
                }
                var counts = snapshot.GetCounts();
                (faces, files) = (counts.Faces, counts.Files);
            }

            var vaultFiles = Directory.Exists(vaultRoot)
                ? Directory.EnumerateFiles(vaultRoot, "*", SearchOption.AllDirectories).ToList() : new List<string>();
            int total = vaultFiles.Count + extra.Count, done = 0;
            using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                var manifest = new ArchiveManifest(Format, DateTime.UtcNow.ToString("o"), vaultRoot, faces, files, includeInPlace);
                using (var writer = new StreamWriter(zip.CreateEntry(ManifestName).Open())) writer.Write(JsonSerializer.Serialize(manifest));
                zip.CreateEntryFromFile(copy, CatalogueName, CompressionLevel.Fastest);
                foreach (string file in vaultFiles)
                {
                    cancel.ThrowIfCancellationRequested();
                    progress?.Report(new ImportProgress(done++, total, file));
                    zip.CreateEntryFromFile(file, VaultPrefix + Path.GetRelativePath(vaultRoot, file).Replace('\\', '/'), CompressionLevel.Fastest);
                }
                foreach (var (source, entry) in extra)
                {
                    cancel.ThrowIfCancellationRequested();
                    progress?.Report(new ImportProgress(done++, total, source));
                    zip.CreateEntryFromFile(source, entry, CompressionLevel.Fastest);
                }
            }
            progress?.Report(new ImportProgress(total, total, ""));
            return new ArchiveResult(archivePath, total, new FileInfo(archivePath).Length);
        }
        catch
        {
            try { File.Delete(archivePath); } catch (IOException) { }
            throw;
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static ArchiveManifest ReadManifest(string archivePath)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        var entry = zip.GetEntry(ManifestName) ?? throw new InvalidDataException("This file is not a WBFonts archive.");
        using var reader = new StreamReader(entry.Open());
        var manifest = JsonSerializer.Deserialize<ArchiveManifest>(reader.ReadToEnd()) ?? throw new InvalidDataException("The archive's manifest is unreadable.");
        if (manifest.Format > Format) throw new InvalidDataException("This archive was made by a newer WBFonts.");
        if (zip.GetEntry(CatalogueName) is null) throw new InvalidDataException("The archive has no catalogue.");
        return manifest;
    }

    /// <summary>
    /// Replaces the catalogue and vault in <paramref name="dataFolder"/> with the archive's. The folder must
    /// not be open in a running WBFonts. Nothing is active afterwards except fonts marked to stay active,
    /// which load the next time WBFonts starts.
    /// </summary>
    public static RestoreResult Restore(string archivePath, string dataFolder, IProgress<ImportProgress>? progress = null)
    {
        var manifest = ReadManifest(archivePath);
        dataFolder = Path.GetFullPath(dataFolder);
        Directory.CreateDirectory(dataFolder);
        string staging = Path.Combine(dataFolder, "Restore-" + Guid.NewGuid().ToString("N"));
        string stagingRoot = staging + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(staging);
        try
        {
            using (var zip = ZipFile.OpenRead(archivePath))
            {
                int done = 0;
                foreach (var entry in zip.Entries)
                {
                    progress?.Report(new ImportProgress(done++, zip.Entries.Count, entry.FullName));
                    if (entry.FullName.EndsWith('/') || entry.FullName == ManifestName) continue;
                    if (entry.FullName != CatalogueName && !entry.FullName.StartsWith(VaultPrefix, StringComparison.Ordinal)) continue;
                    string target = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                    // An archive must never write outside the folder it is being restored into.
                    if (!target.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The archive contains an unsafe path.");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    entry.ExtractToFile(target, true);
                }
            }

            string? backup = null;
            string currentDb = Path.Combine(dataFolder, CatalogueName), currentVault = Path.Combine(dataFolder, "Vault");
            if (File.Exists(currentDb) || Directory.Exists(currentVault))
            {
                backup = Path.Combine(dataFolder, "Backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                Directory.CreateDirectory(backup);
                foreach (string suffix in new[] { "", "-wal", "-shm" })
                    if (File.Exists(currentDb + suffix)) File.Move(currentDb + suffix, Path.Combine(backup, CatalogueName + suffix));
                if (Directory.Exists(currentVault)) Directory.Move(currentVault, Path.Combine(backup, "Vault"));
            }
            File.Move(Path.Combine(staging, CatalogueName), currentDb);
            if (Directory.Exists(Path.Combine(staging, "Vault"))) Directory.Move(Path.Combine(staging, "Vault"), currentVault);
            else Directory.CreateDirectory(currentVault);

            int faces, missing = 0;
            using (var db = new Database(currentDb))
            {
                db.RebasePaths(manifest.VaultRoot, currentVault);
                db.SetSetting(Engine.FontFolderSetting, ""); // the restored fonts are in the Vault folder here, whatever folder they came from
                db.ResetSharing(); // and that folder isn't the one the archive's library was shared through
                db.ClearManagedActivation(keepPermanent: true);
                db.SetSetting(ActivationService.ReapplySetting, "true");
                foreach (var storage in new[] { StorageKind.Vault, StorageKind.InPlace })
                    foreach (var file in db.GetFiles(storage))
                    {
                        bool gone = !File.Exists(file.Path);
                        db.SetFileMissing(file.Id, gone);
                        if (gone) missing++;
                    }
                faces = db.GetCounts().Faces;
            }
            progress?.Report(new ImportProgress(1, 1, ""));
            return new RestoreResult(backup, faces, missing);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // The desktop app cannot swap its own catalogue while it is open, so it leaves a note and restarts.

    public static void SchedulePendingRestore(string dataFolder, string archivePath) =>
        File.WriteAllText(Path.Combine(dataFolder, PendingFile), archivePath);

    /// <summary>Carries out a restore scheduled before the last exit. Returns null when none was pending.</summary>
    public static (RestoreResult? Result, string? Error)? RunPendingRestore(string dataFolder)
    {
        string marker = Path.Combine(dataFolder, PendingFile);
        if (!File.Exists(marker)) return null;
        string archive = File.ReadAllText(marker).Trim();
        File.Delete(marker);
        try { return (Restore(archive, dataFolder), null); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return (null, ex.Message);
        }
    }
}
