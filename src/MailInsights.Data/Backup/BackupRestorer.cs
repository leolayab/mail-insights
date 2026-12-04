using System.Globalization;
using System.IO.Compression;
using MailInsights.Core.Backup;

namespace MailInsights.Data.Backup;

/// <summary>A restore that could not be done. Nothing was changed unless the message says otherwise.</summary>
public sealed class RestoreException : Exception
{
    public RestoreException()
    {
    }

    public RestoreException(string message)
        : base(message)
    {
    }

    public RestoreException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>What a restore did.</summary>
/// <param name="Manifest">The restored backup's manifest (date, counts, migration).</param>
/// <param name="SafetyCopyFolder">Where the replaced database was moved (null when there was none).</param>
public sealed record RestoreResult(BackupManifest Manifest, string? SafetyCopyFolder);

/// <summary>
/// Replaces the live database with the one in a backup. The API must be stopped (the caller checks). Order: verify
/// the archive; refuse a backup whose last migration this build does not know (a newer version made it); extract
/// next to the live file and switch it to WAL (the snapshot is in rollback mode, and the API's read-only existence check
/// cannot switch it); move the live database and its -wal/-shm to <c>pre-restore-&lt;UTC time&gt;/</c> (never
/// deleted automatically, so a restore can be undone); rename the extracted file into place. If anything fails after
/// the live files were moved, they are moved back.
/// </summary>
public static class BackupRestorer
{
    public const string SafetyCopyPrefix = "pre-restore-";

    private static readonly string[] SqliteSuffixes = ["", "-wal", "-shm"];

    /// <summary>Checks a backup without touching live data: archive, checksum, integrity and a migration this build knows.</summary>
    public static async Task<BackupVerification> VerifyAsync(string archivePath, IReadOnlyCollection<string> knownMigrations, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(knownMigrations);
        var verification = await BackupVerifier.VerifyAsync(archivePath, ct).ConfigureAwait(false);
        if (!verification.IsValid || verification.Manifest is not { } manifest)
        {
            return verification;
        }

        if (manifest.LastMigration is not { } migration || !knownMigrations.Contains(migration, StringComparer.Ordinal))
        {
            return verification with
            {
                IsValid = false,
                Errors = [$"The backup's database version ({manifest.LastMigration ?? "none"}) is newer than this version of MailInsights, or unknown. Update MailInsights first, then restore."],
            };
        }

        return verification;
    }

    public static async Task<RestoreResult> RestoreAsync(
        string archivePath,
        string databasePath,
        IReadOnlyCollection<string> knownMigrations,
        TimeProvider time,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(time);

        var verification = await VerifyAsync(archivePath, knownMigrations, ct).ConfigureAwait(false);
        if (!verification.IsValid)
        {
            throw new RestoreException("The backup was not restored: " + string.Join(" ", verification.Errors));
        }

        var manifest = verification.Manifest!;
        databasePath = Path.GetFullPath(databasePath);
        var folder = Path.GetDirectoryName(databasePath)!;
        Directory.CreateDirectory(folder);

        // Extract next to the live file (same file system), so the final step is an atomic rename.
        var staged = databasePath + ".restore-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await ExtractAsync(archivePath, staged, manifest, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            // From here on nothing is cancelled: the live files are moved and must end up in a consistent place.
            var safetyCopy = MoveLiveFilesAside(databasePath, folder, time);
            try
            {
                File.Move(staged, databasePath, overwrite: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (safetyCopy is not null)
                {
                    MoveBack(safetyCopy, databasePath);
                }

                throw new RestoreException("The backup could not be put in place; the previous database was put back.", ex);
            }

            return new RestoreResult(manifest, safetyCopy);
        }
        finally
        {
            TryDelete(staged);
        }
    }

    private static async Task ExtractAsync(string archivePath, string target, BackupManifest manifest, CancellationToken ct)
    {
        using (var zip = ZipFile.OpenRead(archivePath))
        {
            var entry = zip.GetEntry(BackupManifest.DatabaseEntry)
                ?? throw new RestoreException($"The backup has no {BackupManifest.DatabaseEntry}.");
            await using var source = entry.Open();
            await using var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            await source.CopyToAsync(file, ct).ConfigureAwait(false);
            await file.FlushAsync(ct).ConfigureAwait(false);
            file.Flush(flushToDisk: true);
        }

        // The archive could have changed since it was verified: check the bytes that are actually restored.
        string sha;
        await using (var stream = File.OpenRead(target))
        {
            sha = await SqliteSnapshot.Sha256Async(stream, ct).ConfigureAwait(false);
        }

        if (!string.Equals(sha, manifest.DatabaseSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new RestoreException("The extracted database does not match the manifest checksum; nothing was changed.");
        }

        await SqliteSnapshot.UseWalAsync(target, ct).ConfigureAwait(false);
    }

    /// <summary>Moves the live database files (if any) to a new pre-restore folder and returns it, or null when there were none.</summary>
    private static string? MoveLiveFilesAside(string databasePath, string folder, TimeProvider time)
    {
        var existing = SqliteSuffixes.Select(s => databasePath + s).Where(File.Exists).ToList();
        if (existing.Count == 0)
        {
            return null;
        }

        var stamp = time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) + "Z";
        var safety = Path.Combine(folder, SafetyCopyPrefix + stamp);
        for (var n = 2; Directory.Exists(safety); n++)
        {
            safety = Path.Combine(folder, $"{SafetyCopyPrefix}{stamp}-{n}");
        }

        Directory.CreateDirectory(safety);
        var moved = new List<string>();
        try
        {
            foreach (var file in existing)
            {
                File.Move(file, Path.Combine(safety, Path.GetFileName(file)));
                moved.Add(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MoveBack(safety, databasePath);
            throw new RestoreException("The current database could not be moved aside (is the API still running?); nothing was changed.", ex);
        }

        return safety;
    }

    private static void MoveBack(string safety, string databasePath)
    {
        foreach (var suffix in SqliteSuffixes)
        {
            var saved = Path.Combine(safety, Path.GetFileName(databasePath) + suffix);
            if (File.Exists(saved) && !File.Exists(databasePath + suffix))
            {
                File.Move(saved, databasePath + suffix);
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
