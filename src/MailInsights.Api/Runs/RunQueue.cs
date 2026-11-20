using System.Diagnostics;
using System.Threading.Channels;

namespace MailInsights.Api.Runs;

/// <summary>A queued run and the trace context of the request that asked for it (linked from pipeline.run).</summary>
public readonly record struct QueuedRun(Guid RunId, ActivityContext RequestedBy);

/// <summary>Run ids waiting for the background processor.</summary>
public sealed class RunQueue
{
    private readonly Channel<QueuedRun> _channel = Channel.CreateUnbounded<QueuedRun>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>
    /// Queues a run. Never blocks (unbounded channel) and takes no cancellation token on purpose: once a run row is
    /// saved it must reach the processor, or it would stay Queued and block every later run.
    /// </summary>
    public void Enqueue(Guid runId, ActivityContext requestedBy = default)
    {
        if (!_channel.Writer.TryWrite(new QueuedRun(runId, requestedBy)))
        {
            throw new InvalidOperationException("The run queue is closed.");
        }
    }

    public IAsyncEnumerable<QueuedRun> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}
