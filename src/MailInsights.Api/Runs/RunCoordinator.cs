using System.Diagnostics;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Api.Runs;

/// <summary>
/// Result of asking for a run: the new run's id, or the id of the run that is already active. When a backup is in
/// progress no run starts: <see cref="BackupInProgress"/> is true and <see cref="RunId"/> is empty.
/// </summary>
public sealed record RunRequest(Guid RunId, bool Started, bool BackupInProgress = false);

/// <summary>Result of asking to start a backup.</summary>
public enum BackupStartStatus
{
    Started,
    RunActive,
    BackupRunning,
}

/// <param name="ActiveRunId">The run that blocks the backup, for <see cref="BackupStartStatus.RunActive"/>.</param>
public sealed record BackupStart(BackupStartStatus Status, Guid? ActiveRunId = null);

/// <summary>
/// Creates runs one at a time (of any kind): a new run is refused while another is Queued or Running. Runs and
/// backups never overlap either: a backup is refused while a run is active and no run starts during a backup, so a
/// backup always captures a settled state, never half a run.
/// </summary>
public sealed class RunCoordinator(IServiceScopeFactory scopes, RunQueue queue, TimeProvider time, RunIdentity identity) : IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    // Changed only under _lock; read without it for display.
    private volatile bool _backupRunning;

    /// <summary>True while a backup started with <see cref="TryBeginBackupAsync"/> has not ended.</summary>
    public bool BackupRunning => _backupRunning;

    /// <summary>Starts a backup unless a run is Queued/Running or another backup is running. Call <see cref="EndBackupAsync"/> when done.</summary>
    public async Task<BackupStart> TryBeginBackupAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_backupRunning)
            {
                return new BackupStart(BackupStartStatus.BackupRunning);
            }

            if (await ActiveRunIdAsync(ct).ConfigureAwait(false) is { } activeId)
            {
                return new BackupStart(BackupStartStatus.RunActive, activeId);
            }

            _backupRunning = true;
            return new BackupStart(BackupStartStatus.Started);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task EndBackupAsync()
    {
        // Never cancelled: a backup that is not ended would block every run until the API restarts.
        await _lock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            _backupRunning = false;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<RunRequest> RequestAsync(CancellationToken ct) => await RequestAsync(RunKind.NewEmails, ct).ConfigureAwait(false);

    public Task<RunRequest> RequestAsync(RunKind kind, CancellationToken ct) => RequestAsync(kind, identity.For(null), ct);

    /// <param name="trigger">Recorded on the run and its pipeline.run span (who and from where).</param>
    public async Task<RunRequest> RequestAsync(RunKind kind, RunTrigger trigger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_backupRunning)
            {
                return new RunRequest(Guid.Empty, Started: false, BackupInProgress: true);
            }

            if (await ActiveRunIdAsync(ct).ConfigureAwait(false) is { } activeId)
            {
                return new RunRequest(activeId, Started: false);
            }

            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var run = new PipelineRun
            {
                Id = Guid.NewGuid(),
                Status = RunStatus.Queued,
                Kind = kind,
                StartedAt = time.GetUtcNow().UtcDateTime,
                TriggerSource = trigger.Source,
                TriggeredBy = trigger.TriggeredBy,
            };
            db.Runs.Add(run);

            // From here on the request's cancellation is ignored: a saved run must always be queued, or it would stay
            // Queued forever and every later request would get 409 until the API restarts.
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            queue.Enqueue(run.Id, Activity.Current?.Context ?? default);
            return new RunRequest(run.Id, Started: true);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<Guid?> ActiveRunIdAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Runs
            .Where(r => r.Status == RunStatus.Queued || r.Status == RunStatus.Running)
            .OrderBy(r => r.StartedAt)
            .Select(r => (Guid?)r.Id)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
    }

    public void Dispose() => _lock.Dispose();
}
