namespace MailInsights.Api.Runs;

/// <summary>Processes queued runs one after another. Stopping the host cancels the active run.</summary>
public sealed partial class RunProcessor(RunQueue queue, IServiceScopeFactory scopes, ILogger<RunProcessor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var queued in queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                using var scope = scopes.CreateScope();
                var executor = scope.ServiceProvider.GetRequiredService<RunExecutor>();
                await executor.ExecuteAsync(queued.RunId, queued.RequestedBy, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            LogStopping();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Run processor stopping")]
    private partial void LogStopping();
}
