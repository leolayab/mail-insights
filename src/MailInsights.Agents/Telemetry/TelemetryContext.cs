using System.Diagnostics;

namespace MailInsights.Agents.Telemetry;

/// <summary>Who started a run, as telemetry sees it. <paramref name="TriggeredBy"/> is a pseudonymous id, never an email address.</summary>
public sealed record RunTelemetry(string RunId, string TriggeredBy);

/// <summary>
/// Ambient (AsyncLocal) ids for the run, email and model call in progress, so every span of a run can carry run.id
/// and run.triggered_by and every model span its email.id and invocation reason, without passing them through
/// every signature. Deliberately NOT OpenTelemetry Baggage: baggage is propagated as an HTTP header and would reach
/// the model provider. Holds ids and reasons only.
/// </summary>
public static class TelemetryContext
{
    private static readonly AsyncLocal<RunTelemetry?> CurrentRun = new();
    private static readonly AsyncLocal<string?> CurrentEmail = new();
    private static readonly AsyncLocal<string?> CurrentReason = new();

    public static RunTelemetry? Run => CurrentRun.Value;

    public static string? EmailId => CurrentEmail.Value;

    public static string? InvocationReason => CurrentReason.Value;

    /// <summary>Sets the run for this async flow until the returned scope is disposed.</summary>
    public static IDisposable BeginRun(RunTelemetry run) => Set(CurrentRun, run);

    public static IDisposable BeginEmail(string emailId) => Set(CurrentEmail, emailId);

    public static IDisposable BeginModelCall(string invocationReason) => Set(CurrentReason, invocationReason);

    /// <summary>Adds run.id and run.triggered_by to any span started during a run.</summary>
    public static void AddRunTags(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (CurrentRun.Value is { } run)
        {
            activity.SetTag(PipelineTelemetry.Tags.RunId, run.RunId);
            activity.SetTag(PipelineTelemetry.Tags.TriggeredBy, run.TriggeredBy);
        }
    }

    /// <summary>Adds the run, email and invocation reason of the model call in progress.</summary>
    public static void AddModelCallTags(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        AddRunTags(activity);
        if (CurrentEmail.Value is { } emailId)
        {
            activity.SetTag(PipelineTelemetry.Tags.EmailId, emailId);
        }

        if (CurrentReason.Value is { } reason)
        {
            activity.SetTag(PipelineTelemetry.Tags.InvocationReason, reason);
        }
    }

    private static IDisposable Set<T>(AsyncLocal<T?> slot, T value)
        where T : class
    {
        var previous = slot.Value;
        slot.Value = value;
        return new Restore(() => slot.Value = previous);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        private Action? _restore = restore;

        public void Dispose() => Interlocked.Exchange(ref _restore, null)?.Invoke();
    }
}
