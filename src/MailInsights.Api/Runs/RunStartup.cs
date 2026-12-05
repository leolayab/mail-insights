using MailInsights.Api.Backups;
using MailInsights.Data;
using MailInsights.Data.Backup;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Api.Runs;

public static partial class RunStartup
{
    public const string InterruptedMessage = "Interrupted";

    /// <summary>
    /// Takes a pre-migration backup when migrations are pending on an existing database (Backup:PreMigration), applies
    /// migrations, then fails runs left Queued or Running by a previous process (stopped mid-run). If the backup fails,
    /// startup stops and nothing is migrated.
    /// </summary>
    public static async Task InitializeDatabaseAsync(IServiceProvider services, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(RunStartup));
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        await BackUpBeforeMigrationsAsync(scope.ServiceProvider, db, logger, ct).ConfigureAwait(false);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);

        var now = time.GetUtcNow().UtcDateTime;
        var interrupted = await db.Runs
            .Where(r => r.Status == RunStatus.Queued || r.Status == RunStatus.Running)
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.Status, RunStatus.Failed)
                    .SetProperty(r => r.ErrorMessage, InterruptedMessage)
                    .SetProperty(r => r.FinishedAt, now),
                ct)
            .ConfigureAwait(false);
        await db.RunAccounts
            .Where(r => r.Status == RunStatus.Queued || r.Status == RunStatus.Running)
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.Status, RunStatus.Failed)
                    .SetProperty(r => r.ErrorMessage, InterruptedMessage)
                    .SetProperty(r => r.ProcessedTo, (DateTime?)null)
                    .SetProperty(r => r.ProcessedToEmailId, (string?)null)
                    .SetProperty(r => r.FinishedAt, now),
                ct)
            .ConfigureAwait(false);
        if (interrupted > 0)
        {
            LogInterrupted(logger, interrupted);
        }
    }

    private static async Task BackUpBeforeMigrationsAsync(IServiceProvider services, AppDbContext db, ILogger logger, CancellationToken ct)
    {
        if (!services.GetRequiredService<Microsoft.Extensions.Options.IOptions<BackupOptions>>().Value.PreMigration)
        {
            return;
        }

        var pending = (await db.Database.GetPendingMigrationsAsync(ct).ConfigureAwait(false)).ToList();
        if (pending.Count == 0)
        {
            return;
        }

        // A brand-new database (first start) has nothing to protect.
        var applied = await db.Database.GetAppliedMigrationsAsync(ct).ConfigureAwait(false);
        if (!applied.Any())
        {
            return;
        }

        LogPreMigration(logger, pending.Count, pending[^1]);
        try
        {
            await services.GetRequiredService<BackupService>().CreatePreMigrationAsync(ct).ConfigureAwait(false);
        }
        catch (BackupException ex)
        {
            throw new InvalidOperationException(
                $"Pre-migration backup failed, so no migration was applied: {ex.Message} Fix the backup folder (BACKUP_DIR / Backup__Path) or set Backup__PreMigration=false to skip this backup.",
                ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} database migration(s) pending (latest {Migration}); taking a pre-migration backup first")]
    private static partial void LogPreMigration(ILogger logger, int count, string migration);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Marked {Count} unfinished run(s) as Failed (Interrupted)")]
    private static partial void LogInterrupted(ILogger logger, int count);
}
