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
/// <param name="TokensRemoved">Mailboxes that still had a token in the backup (format 1) and were disconnected.</param>
/// <param name="KeysAdded">Key files copied into the key folder (existing ones are never replaced).</param>
/// <param name="BackupHadKeys">False for format 1 backups: on a new machine a reconnect cannot match the old account.</param>
public sealed record RestoreResult(BackupManifest Manifest, string? SafetyCopyFolder, int TokensRemoved, int KeysAdded, bool BackupHadKeys);

/// <summary>
/// Replaces the live database with the one in a backup. The API must be stopped (the caller checks). Order: verify
/// the archive; refuse a backup whose last migration this build does not know (a newer version made it); extract
/// next to the live file, remove any mailbox token (format 1 backups may hold one: every restored mailbox is
/// disconnected) and switch it to WAL (the snapshot is in rollback mode, and the API's read-only existence check
/// cannot switch it); move the live database and its -wal/-shm to <c>pre-restore-&lt;UTC time&gt;/</c> (never
/// deleted automatically, so a restore can be undone); rename the extracted file into place. If anything fails after
/// the live files were moved, they are moved back. Finally the backup's key files are added to the key folder; a key
/// file that already exists is never replaced and no key is ever deleted (extra keys are harmless).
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
        string keysFolder,
        IReadOnlyCollection<string> knownMigrations,
        TimeProvider time,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keysFolder);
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
            var tokensRemoved = await ExtractAsync(archivePath, staged, manifest, ct).ConfigureAwait(false);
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

            var keysAdded = await AddKeysAsync(archivePath, manifest, keysFolder).ConfigureAwait(false);
            return new RestoreResult(manifest, safetyCopy, tokensRemoved, keysAdded, manifest.Keys is { Count: > 0 });
        }
        finally
        {
            TryDelete(staged);
        }
    }

    /// <summary>Extracts and checks the database, removes any token and switches it to WAL. Returns the tokens removed.</summary>
    private static async Task<int> ExtractAsync(string archivePath, string target, BackupManifest manifest, CancellationToken ct)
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

        var removed = await SqliteSnapshot.RemoveTokensAsync(target, ct).ConfigureAwait(false);
        await SqliteSnapshot.UseWalAsync(target, ct).ConfigureAwait(false);
        return removed;
    }

    /// <summary>
    /// Copies the backup's key files into <paramref name="keysFolder"/>: only files that do not exist yet (written to a
    /// temp name, then renamed), never replacing or deleting one. Names were validated by the verifier.
    /// </summary>
    private static async Task<int> AddKeysAsync(string archivePath, BackupManifest manifest, string keysFolder)
    {
        if (manifest.Keys is not { Count: > 0 } keys)
        {
            return 0;
        }

        Directory.CreateDirectory(keysFolder);
        var added = 0;
        using var zip = ZipFile.OpenRead(archivePath);
        foreach (var key in keys.Where(k => BackupKeyFile.IsSafeName(k.Name)))
        {
            var target = Path.Combine(keysFolder, key.Name);
            if (File.Exists(target) || zip.GetEntry(BackupManifest.KeysFolder + key.Name) is not { } entry)
            {
                continue;
            }

            var temp = target + ".restore-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var source = entry.Open())
                await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    // Not cancellable: the database is already in place, its keys must follow.
                    await source.CopyToAsync(file, CancellationToken.None).ConfigureAwait(false);
                }

                File.Move(temp, target, overwrite: false);
                added++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDelete(temp);
                throw new RestoreException($"The database was restored, but key file {key.Name} could not be added to {keysFolder}. Mailbox addresses may not be readable: fix the folder and run the restore again.", ex);
            }
        }

        return added;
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
