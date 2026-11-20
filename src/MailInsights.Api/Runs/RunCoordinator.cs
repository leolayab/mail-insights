using System.Diagnostics;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Api.Runs;

/// <summary>Result of asking for a run: the new run's id, or the id of the run that is already active.</summary>
public sealed record RunRequest(Guid RunId, bool Started);

/// <summary>Creates runs one at a time (of any kind): a new run is refused while another is Queued or Running.</summary>
public sealed class RunCoordinator(IServiceScopeFactory scopes, RunQueue queue, TimeProvider time, RunIdentity identity) : IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public async Task<RunRequest> RequestAsync(CancellationToken ct) => await RequestAsync(RunKind.NewEmails, ct).ConfigureAwait(false);

    public Task<RunRequest> RequestAsync(RunKind kind, CancellationToken ct) => RequestAsync(kind, identity.For(null), ct);

    /// <param name="trigger">Recorded on the run and its pipeline.run span (who and from where).</param>
    public async Task<RunRequest> RequestAsync(RunKind kind, RunTrigger trigger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var active = await db.Runs
                .Where(r => r.Status == RunStatus.Queued || r.Status == RunStatus.Running)
                .OrderBy(r => r.StartedAt)
                .Select(r => (Guid?)r.Id)
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);
            if (active is { } activeId)
            {
                return new RunRequest(activeId, Started: false);
            }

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

    public void Dispose() => _lock.Dispose();
}
