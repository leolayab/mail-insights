using System.Diagnostics;
using MailInsights.Api.Runs;
using MailInsights.Api.Telemetry;
using MailInsights.Core.Backup;
using MailInsights.Data;
using MailInsights.Data.Backup;
using Microsoft.Extensions.Options;

namespace MailInsights.Api.Backups;

/// <summary>A backup file in the folder. CreatedAt is UTC (from the local time in its name).</summary>
public sealed record BackupDto(string FileName, BackupKind Kind, DateTimeOffset CreatedAt, long SizeBytes);

/// <summary>A new, verified backup: row counts in it and the old backups retention deleted.</summary>
public sealed record BackupCreatedDto(BackupDto Backup, IReadOnlyDictionary<string, long> RowCounts, IReadOnlyList<string> Deleted);

/// <summary>Why the last backup failed (cleared by the next successful one). At is UTC.</summary>
public sealed record BackupErrorDto(string Message, DateTimeOffset At);

/// <summary>Backups, newest first, the folder as seen on the host, retention and the last error.</summary>
public sealed record BackupsDto(string Folder, int RetentionDays, bool InProgress, IReadOnlyList<BackupDto> Backups, BackupErrorDto? LastError);

/// <summary>Outcome of a manual backup request: Created, or why it did not start.</summary>
public sealed record ManualBackupOutcome(BackupStart Start, BackupCreatedDto? Created);

/// <summary>
/// Creates manual and pre-migration backups of the live SQLite file into the backup folder, applies retention after
/// each verified backup, and lists the folder. Manual backups never overlap a run (see <see cref="RunCoordinator"/>).
/// </summary>
public sealed partial class BackupService(
    RunCoordinator coordinator,
    IOptions<BackupOptions> options,
    IOptions<DatabaseOptions> database,
    IConfiguration configuration,
    IHostEnvironment environment,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    TimeZoneInfo zone,
    RunIdentity identity,
    ILogger<BackupService> logger)
{
    private BackupErrorDto? _lastError;

    /// <summary>Absolute backup folder the API writes to.</summary>
    public string Folder { get; } = options.Value.ResolveFolder(environment.ContentRootPath);

    /// <summary>The folder as the user sees it (BACKUP_DIR on the host in Docker).</summary>
    public string DisplayFolder => string.IsNullOrWhiteSpace(options.Value.HostPath) ? Folder : options.Value.HostPath.Trim();

    public int RetentionDays => options.Value.RetentionDays;

    private string DatabasePath => Path.GetFullPath(database.Value.Path, environment.ContentRootPath);

    /// <summary>
    /// Back up now. The backup runs to the end even if the HTTP request is aborted (only API shutdown cancels it).
    /// Throws <see cref="BackupException"/> when the backup fails.
    /// </summary>
    public async Task<ManualBackupOutcome> CreateManualAsync(CancellationToken ct)
    {
        var start = await coordinator.TryBeginBackupAsync(ct).ConfigureAwait(false);
        if (start.Status != BackupStartStatus.Started)
        {
            return new ManualBackupOutcome(start, null);
        }

        try
        {
            return new ManualBackupOutcome(start, await CreateAsync(BackupKind.Manual, lifetime.ApplicationStopping).ConfigureAwait(false));
        }
        finally
        {
            await coordinator.EndBackupAsync().ConfigureAwait(false);
        }
    }

    /// <summary>At startup, before pending migrations; nothing else runs yet. Throws <see cref="BackupException"/> on failure.</summary>
    public Task<BackupCreatedDto> CreatePreMigrationAsync(CancellationToken ct) => CreateAsync(BackupKind.PreMigration, ct);

    public BackupsDto List() => new(DisplayFolder, RetentionDays, coordinator.BackupRunning, ReadFolder().Select(ToDto).ToList(), _lastError);

    private async Task<BackupCreatedDto> CreateAsync(BackupKind kind, CancellationToken ct)
    {
        using var activity = BackupTelemetry.Source.StartActivity(BackupTelemetry.CreateSpan);
        activity?.SetTag("backup.kind", kind.ToString());
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var result = await new BackupWriter(time, zone)
                .CreateAsync(new BackupRequest(DatabasePath, Folder, kind, identity.TriggeredBy, AppCommit(), Accounts.MailProvidersSetup.KeysFolder(configuration, environment.ContentRootPath)), ct)
                .ConfigureAwait(false);
            var deleted = ApplyRetention();
            _lastError = null;

            Record(kind, "success", stopwatch, result.SizeBytes);
            activity?.SetTag("backup.file", result.FileName);
            activity?.SetTag("backup.size", result.SizeBytes);
            activity?.SetTag("backup.deleted", deleted.Count);
            LogCreated(logger, kind, result.FileName, result.SizeBytes, deleted.Count);

            var dto = new BackupDto(result.FileName, kind, result.Manifest.CreatedAtUtc.ToUniversalTime(), result.SizeBytes);
            return new BackupCreatedDto(dto, result.Manifest.RowCounts, deleted);
        }
        catch (BackupException ex)
        {
            _lastError = new BackupErrorDto(ex.Message, time.GetUtcNow().ToUniversalTime());
            Record(kind, "failure", stopwatch, null);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            LogFailed(logger, kind, ex.Message);
            throw;
        }
    }

    /// <summary>Deletes backups older than the retention days (never the newest, never other files). Returns their names.</summary>
    private List<string> ApplyRetention()
    {
        var nowLocal = TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).DateTime;
        var deleted = new List<string>();
        foreach (var backup in BackupRetention.SelectForDeletion(ReadFolder(), nowLocal, RetentionDays))
        {
            try
            {
                File.Delete(Path.Combine(Folder, backup.FileName));
                deleted.Add(backup.FileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogRetentionFailed(logger, backup.FileName, ex.GetType().Name);
            }
        }

        return deleted;
    }

    private List<BackupFileInfo> ReadFolder()
    {
        if (!Directory.Exists(Folder))
        {
            return [];
        }

        return Directory.EnumerateFiles(Folder, BackupFileName.Prefix + "*" + BackupFileName.Extension, SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Select(name => BackupFileName.TryParse(name, out var info) ? info : null)
            .OfType<BackupFileInfo>()
            .OrderByDescending(b => b.LocalTime)
            .ThenByDescending(b => b.Sequence)
            .ToList();
    }

    private BackupDto ToDto(BackupFileInfo info)
    {
        var path = Path.Combine(Folder, info.FileName);
        var size = File.Exists(path) ? new FileInfo(path).Length : 0;
        var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(info.LocalTime, DateTimeKind.Unspecified), zone);
        return new BackupDto(info.FileName, info.Kind, new DateTimeOffset(utc), size);
    }

    private static string? AppCommit() =>
        Environment.GetEnvironmentVariable("GIT_COMMIT") is { Length: > 0 } commit ? commit : null;

    private static void Record(BackupKind kind, string outcome, Stopwatch stopwatch, long? size)
    {
        var tags = new TagList { { "kind", kind.ToString() }, { "outcome", outcome } };
        BackupTelemetry.Runs.Add(1, tags);
        BackupTelemetry.Duration.Record(stopwatch.Elapsed.TotalSeconds, tags);
        if (size is { } bytes)
        {
            BackupTelemetry.Size.Record(bytes, new TagList { { "kind", kind.ToString() } });
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Kind} backup {File} created ({Bytes} bytes); retention deleted {Deleted} old backup(s)")]
    private static partial void LogCreated(ILogger logger, BackupKind kind, string file, long bytes, int deleted);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Kind} backup failed: {Reason}")]
    private static partial void LogFailed(ILogger logger, BackupKind kind, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retention could not delete old backup {File} ({Error})")]
    private static partial void LogRetentionFailed(ILogger logger, string file, string error);
}
