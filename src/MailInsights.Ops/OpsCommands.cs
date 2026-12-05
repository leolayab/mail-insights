using System.Globalization;
using MailInsights.Core.Backup;
using MailInsights.Data;
using MailInsights.Data.Backup;

namespace MailInsights.Ops;

/// <summary>
/// list | verify &lt;file&gt; | restore &lt;file&gt;. A file is a path, or a bare name looked up in the backup folder.
/// Output names files and counts only (no email content). Exit codes: 0 ok, 1 failed or refused, 2 usage.
/// </summary>
public sealed class OpsCommands(OpsOptions options, TextWriter output, TextWriter error, Func<CancellationToken, Task<bool>> apiIsRunning, TimeProvider time)
{
    public const string Usage = """
        MailInsights ops: database backups (stop the API before restoring).

          list               Backups in the backup folder, newest first.
          verify <file>      Check a backup without touching live data.
          restore <file>     Replace the database with a backup. The API must be stopped.
                             The replaced database is kept in pre-restore-<time>/ next to it.

        <file> is a path, or a file name in the backup folder.
        Docker:
          docker compose stop api
          docker compose run --rm ops restore mailinsights-backup-2026-12-04_14-35-12.zip
          docker compose start api
        """;

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);
        switch (args)
        {
            case ["list"]:
                return List();
            case ["verify", var file]:
                return await VerifyAsync(Resolve(file), ct).ConfigureAwait(false);
            case ["restore", var file]:
                return await RestoreAsync(Resolve(file), ct).ConfigureAwait(false);
            default:
                await error.WriteLineAsync(Usage).ConfigureAwait(false);
                return 2;
        }
    }

    private int List()
    {
        output.WriteLine($"Backups in {options.BackupFolder}:");
        var backups = Directory.Exists(options.BackupFolder)
            ? Directory.EnumerateFiles(options.BackupFolder)
                .Select(path => BackupFileName.TryParse(Path.GetFileName(path), out var info) ? (Info: info, Size: new FileInfo(path).Length) : default)
                .Where(b => b.Info is not null)
                .OrderByDescending(b => b.Info!.LocalTime)
                .ThenByDescending(b => b.Info!.Sequence)
                .ToList()
            : [];
        if (backups.Count == 0)
        {
            output.WriteLine("  (none)");
            return 0;
        }

        foreach (var (info, size) in backups)
        {
            var kind = info!.Kind == BackupKind.PreMigration ? "  before migration" : string.Empty;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {info.FileName}  {size,12:N0} bytes{kind}"));
        }

        return 0;
    }

    private async Task<int> VerifyAsync(string file, CancellationToken ct)
    {
        var verification = await BackupRestorer.VerifyAsync(file, DataSetup.KnownMigrations(), ct).ConfigureAwait(false);
        if (verification.Manifest is { } manifest)
        {
            Describe(Path.GetFileName(file), manifest);
        }

        if (!verification.IsValid)
        {
            foreach (var problem in verification.Errors)
            {
                await error.WriteLineAsync("  " + problem).ConfigureAwait(false);
            }

            await error.WriteLineAsync("Not a usable backup.").ConfigureAwait(false);
            return 1;
        }

        output.WriteLine("OK: the backup is complete and can be restored by this version.");
        return 0;
    }

    private async Task<int> RestoreAsync(string file, CancellationToken ct)
    {
        if (options.ApiUrl is null)
        {
            output.WriteLine("MAILINSIGHTS_API_URL is empty: not checking that the API is stopped. Make sure it is.");
        }
        else if (await apiIsRunning(ct).ConfigureAwait(false))
        {
            await error.WriteLineAsync($"The API is running or did not answer in time ({options.ApiUrl}). Make sure it is stopped (docker compose stop api), then restore. Nothing was changed.").ConfigureAwait(false);
            return 1;
        }

        RestoreResult result;
        try
        {
            result = await BackupRestorer.RestoreAsync(file, options.DatabasePath, options.KeysFolder, DataSetup.KnownMigrations(), time, ct).ConfigureAwait(false);
        }
        catch (RestoreException ex)
        {
            await error.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 1;
        }

        output.WriteLine($"Restored {Path.GetFileName(file)} into {options.DatabasePath}.");
        Describe(Path.GetFileName(file), result.Manifest);
        output.WriteLine(result.SafetyCopyFolder is { } safety
            ? $"The replaced database was moved to {safety} (delete it once you no longer need it)."
            : "There was no database to replace.");
        if (result.TokensRemoved > 0)
        {
            output.WriteLine($"Removed the connection of {result.TokensRemoved} mailbox(es) that this older backup still held.");
        }

        if (result.BackupHadKeys)
        {
            output.WriteLine($"Keys: {result.KeysAdded} added to {options.KeysFolder} (existing keys are never replaced).");
        }
        else
        {
            output.WriteLine("WARNING: this backup was made before keys were included. On the machine it came from, reconnecting works as usual;");
            output.WriteLine("         on a new machine a reconnected mailbox becomes a new account and its emails are read again. Prefer a newer backup.");
        }

        output.WriteLine("Next: start the API (docker compose start api), then reconnect each mailbox in Settings (connections are never in backups; Settings is red until you do).");
        return 0;
    }

    private void Describe(string name, BackupManifest manifest)
    {
        var local = TimeZoneInfo.ConvertTime(manifest.CreatedAtUtc, options.TimeZone);
        var counts = string.Join(", ", manifest.RowCounts.Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.Key} {c.Value:N0}")));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {name}: {manifest.Kind} backup of {local:yyyy-MM-dd HH:mm:ss zzz} ({options.TimeZone.Id})"));
        output.WriteLine($"  Rows: {counts}");
        output.WriteLine($"  Database version: {manifest.LastMigration ?? "(none)"}");
    }

    /// <summary>An existing path as given, otherwise the name inside the backup folder.</summary>
    private string Resolve(string file) =>
        File.Exists(file) || Path.IsPathRooted(file) || file.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal) || file.Contains('/', StringComparison.Ordinal)
            ? Path.GetFullPath(file)
            : Path.Combine(options.BackupFolder, file);
}
