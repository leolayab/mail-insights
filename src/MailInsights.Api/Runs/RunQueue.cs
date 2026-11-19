using System.Threading.Channels;

namespace MailInsights.Api.Runs;

/// <summary>Run ids waiting for the background processor.</summary>
public sealed class RunQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>
    /// Queues a run. Never blocks (unbounded channel) and takes no cancellation token on purpose: once a run row is
    /// saved it must reach the processor, or it would stay Queued and block every later run.
    /// </summary>
    public void Enqueue(Guid runId)
    {
        if (!_channel.Writer.TryWrite(runId))
        {
            throw new InvalidOperationException("The run queue is closed.");
        }
    }

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}
