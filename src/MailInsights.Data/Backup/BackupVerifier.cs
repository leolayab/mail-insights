using System.IO.Compression;
using MailInsights.Core.Backup;
using Microsoft.Data.Sqlite;

namespace MailInsights.Data.Backup;

/// <summary>Result of checking a backup archive. Errors are safe to show (no content).</summary>
public sealed record BackupVerification(bool IsValid, IReadOnlyList<string> Errors, BackupManifest? Manifest);

/// <summary>
/// Checks a backup archive without touching live data: readable zip, valid manifest of a known format, database
/// checksum and size, key files (safe names, checksums, nothing extra), <c>PRAGMA integrity_check</c> and row counts
/// equal to the manifest.
/// </summary>
public static class BackupVerifier
{
    public static async Task<BackupVerification> VerifyAsync(string archivePath, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        var work = Directory.CreateTempSubdirectory("mailinsights-verify-");
        try
        {
            return await VerifyCoreAsync(archivePath, Path.Combine(work.FullName, BackupManifest.DatabaseEntry), ct).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteFolder(work.FullName);
        }
    }

    private static async Task<BackupVerification> VerifyCoreAsync(string archivePath, string extracted, CancellationToken ct)
    {
        if (!File.Exists(archivePath))
        {
            return Invalid(null, $"Backup file not found: {Path.GetFileName(archivePath)}");
        }

        BackupManifest? manifest;
        try
        {
            using var zip = ZipFile.OpenRead(archivePath);
            var manifestEntry = zip.GetEntry(BackupManifest.ManifestEntry);
            if (manifestEntry is null)
            {
                return Invalid(null, $"The backup has no {BackupManifest.ManifestEntry}.");
            }

            await using (var stream = manifestEntry.Open())
            {
                manifest = await BackupManifestJson.ReadAsync(stream, ct).ConfigureAwait(false);
            }

            if (manifest is null)
            {
                return Invalid(null, $"{BackupManifest.ManifestEntry} is not a valid backup manifest.");
            }

            if (manifest.FormatVersion is < 1 or > BackupManifest.CurrentFormatVersion)
            {
                return Invalid(manifest, $"Backup format {manifest.FormatVersion} is not supported by this version (supports up to {BackupManifest.CurrentFormatVersion}).");
            }

            var databaseEntry = zip.GetEntry(BackupManifest.DatabaseEntry);
            if (databaseEntry is null)
            {
                return Invalid(manifest, $"The backup has no {BackupManifest.DatabaseEntry}.");
            }

            if (await KeyErrorsAsync(zip, manifest, ct).ConfigureAwait(false) is { } keyError)
            {
                return Invalid(manifest, keyError);
            }

            // Always extracted to a fixed name in our own temp folder: entry names never become paths.
            await using (var source = databaseEntry.Open())
            await using (var target = new FileStream(extracted, FileMode.CreateNew, FileAccess.Write))
            {
                await source.CopyToAsync(target, ct).ConfigureAwait(false);
            }
        }
        catch (InvalidDataException)
        {
            return Invalid(null, "The backup is not a readable zip file.");
        }

        var errors = new List<string>();
        var bytes = new FileInfo(extracted).Length;
        string sha;
        await using (var stream = File.OpenRead(extracted))
        {
            sha = await SqliteSnapshot.Sha256Async(stream, ct).ConfigureAwait(false);
        }

        if (bytes != manifest.DatabaseBytes || !string.Equals(sha, manifest.DatabaseSha256, StringComparison.OrdinalIgnoreCase))
        {
            // Do not open a database that is not the one the manifest describes.
            return Invalid(manifest, "Database checksum does not match the manifest: the backup is damaged or was modified.");
        }

        SnapshotInspection inspection;
        try
        {
            inspection = await SqliteSnapshot.InspectAsync(extracted, ct).ConfigureAwait(false);
        }
        catch (SqliteException ex)
        {
            return Invalid(manifest, $"The database in the backup cannot be read (SQLite error {ex.SqliteErrorCode}).");
        }

        if (!string.Equals(inspection.IntegrityCheck, "ok", StringComparison.Ordinal))
        {
            errors.Add($"Integrity check failed: {Truncate(inspection.IntegrityCheck)}");
        }

        if (!string.Equals(inspection.LastMigration, manifest.LastMigration, StringComparison.Ordinal))
        {
            errors.Add($"Last migration {inspection.LastMigration ?? "(none)"} does not match the manifest ({manifest.LastMigration ?? "(none)"}).");
        }

        var tables = inspection.RowCounts.Keys.Union(manifest.RowCounts.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            var actual = inspection.RowCounts.TryGetValue(table, out var a) ? a : (long?)null;
            var expected = manifest.RowCounts.TryGetValue(table, out var e) ? e : (long?)null;
            if (actual != expected)
            {
                errors.Add($"Row count for {table} is {actual?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "missing"}, the manifest says {expected?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "missing"}.");
            }
        }

        return new BackupVerification(errors.Count == 0, errors, manifest);
    }

    /// <summary>The first problem with the key files, or null when they match the manifest.</summary>
    private static async Task<string?> KeyErrorsAsync(System.IO.Compression.ZipArchive zip, BackupManifest manifest, CancellationToken ct)
    {
        var listed = manifest.Keys ?? [];
        foreach (var key in listed)
        {
            if (key is null)
            {
                return "The manifest lists an invalid key file.";
            }

            if (!BackupKeyFile.IsSafeName(key.Name))
            {
                return "The manifest lists a key file with an unsafe name.";
            }

            var entry = zip.GetEntry(BackupManifest.KeysFolder + key.Name);
            if (entry is null)
            {
                return $"Key file {key.Name} is missing from the backup.";
            }

            await using var stream = entry.Open();
            if (!string.Equals(await SqliteSnapshot.Sha256Async(stream, ct).ConfigureAwait(false), key.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return $"Key file {key.Name} does not match the manifest: the backup is damaged or was modified.";
            }
        }

        var names = listed.Select(k => BackupManifest.KeysFolder + k.Name).ToHashSet(StringComparer.Ordinal);
        return zip.Entries.Any(e => e.FullName.StartsWith(BackupManifest.KeysFolder, StringComparison.Ordinal) && !names.Contains(e.FullName))
            ? "The backup holds key files the manifest does not list."
            : null;
    }

    internal static void TryDeleteFolder(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temp folder left behind is harmless.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static BackupVerification Invalid(BackupManifest? manifest, string error) => new(false, [error], manifest);

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200] + "...";
}
