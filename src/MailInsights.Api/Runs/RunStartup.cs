using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Api.Runs;

public static partial class RunStartup
{
    public const string InterruptedMessage = "Interrupted";

    /// <summary>Applies migrations, then fails runs left Queued or Running by a previous process (stopped mid-run).</summary>
    public static async Task InitializeDatabaseAsync(IServiceProvider services, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(RunStartup));
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Marked {Count} unfinished run(s) as Failed (Interrupted)")]
    private static partial void LogInterrupted(ILogger logger, int count);
}
