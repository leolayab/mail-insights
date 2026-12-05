using MailInsights.Core.Backup;
using Microsoft.Data.Sqlite;

namespace MailInsights.Data.Backup;

/// <summary>What to back up, where, and why.</summary>
/// <param name="DatabasePath">The live SQLite file.</param>
/// <param name="Destination">Folder for backups (created if missing). In Docker: <c>/backups</c>, the host <c>C:\backups</c>.</param>
/// <param name="Kind">Manual or pre-migration.</param>
/// <param name="TriggeredBy">Pseudonymous local user id, never an email address.</param>
/// <param name="AppCommit">Git commit of this build, when known.</param>
/// <param name="KeysFolder">Data Protection key folder whose *.xml files go into the backup; null or missing: no keys.</param>
public sealed record BackupRequest(string DatabasePath, string Destination, BackupKind Kind, string TriggeredBy, string? AppCommit = null, string? KeysFolder = null);

/// <summary>A verified backup on disk.</summary>
public sealed record BackupResult(string FilePath, string FileName, long SizeBytes, BackupManifest Manifest);

/// <summary>
/// Creates a backup: a consistent <c>VACUUM INTO</c> snapshot with every mailbox token removed (mailboxes are restored
/// disconnected), the Data Protection key files (so the encrypted addresses can be read after a restore and a
/// reconnect updates the same account) and <c>manifest.json</c>, zipped as <c>*.zip.tmp</c>, verified with
/// <see cref="BackupVerifier"/>, and only then renamed to its final, dated name. A failed backup leaves nothing in the
/// destination. Without a token the keys only unlock the addresses, never the mailbox.
/// </summary>
public sealed class BackupWriter(TimeProvider time, TimeZoneInfo zone)
{
    public async Task<BackupResult> CreateAsync(BackupRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DatabasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Destination);

        if (!File.Exists(request.DatabasePath))
        {
            throw new BackupException($"Database not found: {request.DatabasePath}");
        }

        try
        {
            Directory.CreateDirectory(request.Destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BackupException($"Backup folder {request.Destination} cannot be created or is not writable.", destinationUnavailable: true, ex);
        }

        var executedAt = time.GetUtcNow();
        var work = Directory.CreateTempSubdirectory("mailinsights-backup-");
        try
        {
            var snapshot = Path.Combine(work.FullName, BackupManifest.DatabaseEntry);
            var manifest = await SnapshotAsync(request, snapshot, executedAt, ct).ConfigureAwait(false);

            // After the snapshot: keys are never deleted, so every key the snapshot's data was encrypted with is here,
            // including one created while the snapshot was taken.
            var keys = ReadKeys(request.KeysFolder);
            manifest = manifest with { Keys = keys.Select(k => new BackupKeyFile(k.Name, k.Sha256)).ToList() };
            return await WriteArchiveAsync(request.Destination, snapshot, manifest, keys, ct).ConfigureAwait(false);
        }
        finally
        {
            BackupVerifier.TryDeleteFolder(work.FullName);
        }
    }

    private async Task<BackupManifest> SnapshotAsync(BackupRequest request, string snapshot, DateTimeOffset executedAt, CancellationToken ct)
    {
        SnapshotInspection inspection;
        try
        {
            await SqliteSnapshot.VacuumIntoAsync(request.DatabasePath, snapshot, ct).ConfigureAwait(false);
            await SqliteSnapshot.RemoveTokensAsync(snapshot, ct).ConfigureAwait(false);
            inspection = await SqliteSnapshot.InspectAsync(snapshot, ct).ConfigureAwait(false);
        }
        catch (SqliteException ex)
        {
            throw new BackupException($"The database could not be read for the backup (SQLite error {ex.SqliteErrorCode}).", ex);
        }

        if (!string.Equals(inspection.IntegrityCheck, "ok", StringComparison.Ordinal))
        {
            throw new BackupException("The database failed its integrity check; no backup was written.");
        }

        if (inspection.LastMigration is null || !inspection.RowCounts.ContainsKey("Emails"))
        {
            throw new BackupException("The file is not a MailInsights database; no backup was written.");
        }

        string sha;
        await using (var stream = File.OpenRead(snapshot))
        {
            sha = await SqliteSnapshot.Sha256Async(stream, ct).ConfigureAwait(false);
        }

        return new BackupManifest(
            BackupManifest.CurrentFormatVersion,
            executedAt,
            TimeZoneInfo.ConvertTime(executedAt, zone),
            zone.Id,
            request.Kind,
            request.TriggeredBy,
            request.AppCommit,
            inspection.LastMigration,
            sha,
            new FileInfo(snapshot).Length,
            inspection.RowCounts,
            inspection.IntegrityCheck,
            TokensRemoved: true);
    }

    /// <summary>The key files, read once into memory (they are small) so the archive and the manifest agree.</summary>
    private static List<(string Name, string Sha256, byte[] Content)> ReadKeys(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(folder, "*.xml", SearchOption.TopDirectoryOnly)
                .Select(path => (Name: Path.GetFileName(path), Path: path))
                .Where(f => BackupKeyFile.IsSafeName(f.Name))
                .OrderBy(f => f.Name, StringComparer.Ordinal)
                .Select(f =>
                {
                    var content = File.ReadAllBytes(f.Path);
                    return (f.Name, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content)), content);
                })
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BackupException("The Data Protection keys could not be read; no backup was written.", ex);
        }
    }

    private static async Task<BackupResult> WriteArchiveAsync(
        string destination,
        string snapshot,
        BackupManifest manifest,
        IReadOnlyList<(string Name, string Sha256, byte[] Content)> keys,
        CancellationToken ct)
    {
        var (finalPath, tempPath) = Reserve(destination, manifest);
        var created = false;
        try
        {
            await using (var file = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite))
            {
                created = true;
                using (var zip = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                {
                    var dbEntry = zip.CreateEntry(BackupManifest.DatabaseEntry, System.IO.Compression.CompressionLevel.Optimal);
                    await using (var target = dbEntry.Open())
                    await using (var source = File.OpenRead(snapshot))
                    {
                        await source.CopyToAsync(target, ct).ConfigureAwait(false);
                    }

                    foreach (var key in keys)
                    {
                        var keyEntry = zip.CreateEntry(BackupManifest.KeysFolder + key.Name, System.IO.Compression.CompressionLevel.Optimal);
                        await using var target = keyEntry.Open();
                        await target.WriteAsync(key.Content, ct).ConfigureAwait(false);
                    }

                    var manifestEntry = zip.CreateEntry(BackupManifest.ManifestEntry, System.IO.Compression.CompressionLevel.Optimal);
                    await using (var target = manifestEntry.Open())
                    {
                        await BackupManifestJson.WriteAsync(target, manifest, ct).ConfigureAwait(false);
                    }
                }

                await file.FlushAsync(ct).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }

            var verification = await BackupVerifier.VerifyAsync(tempPath, ct).ConfigureAwait(false);
            if (!verification.IsValid)
            {
                throw new BackupException("The backup failed verification and was discarded: " + string.Join(" ", verification.Errors));
            }

            File.Move(tempPath, finalPath, overwrite: false);
            return new BackupResult(finalPath, Path.GetFileName(finalPath), new FileInfo(finalPath).Length, manifest);
        }
        catch (Exception ex)
        {
            if (created)
            {
                TryDelete(tempPath);
            }

            if (ex is IOException or UnauthorizedAccessException)
            {
                throw new BackupException($"The backup could not be written to {destination}.", destinationUnavailable: true, ex);
            }

            throw;
        }
    }

    /// <summary>First free name for this second: an existing backup or a backup in progress is never overwritten.</summary>
    private static (string Final, string Temp) Reserve(string destination, BackupManifest manifest)
    {
        for (var sequence = 1; ; sequence++)
        {
            var name = BackupFileName.Format(manifest.CreatedAtLocal.DateTime, manifest.Kind, sequence);
            var final = Path.Combine(destination, name);
            var temp = final + BackupFileName.TempSuffix;
            if (!File.Exists(final) && !File.Exists(temp))
            {
                return (final, temp);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
