using System.Text.Json;
using MailInsights.Agents.Providers;
using MailInsights.Core.Pipeline;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailInsights.Agents;

/// <summary>
/// Runs one structured-output agent call with a per-attempt timeout, one retry on transient errors and one retry
/// on invalid JSON. Caller cancellation is never retried; it propagates. Logs only ids, agent names, attempt
/// numbers and exception types, never prompts, responses or exception messages.
/// </summary>
public sealed partial class ResilientAgentCall
{
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _retryDelay;
    private readonly ILogger _logger;
    private readonly ILlmProviderStrategy _provider;
    private readonly TimeProvider _time;

    public ResilientAgentCall(LlmOptions options, ILogger? logger = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _provider = LlmProviders.For(options);
        _timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        _retryDelay = TimeSpan.FromMilliseconds(options.RetryDelayMilliseconds);
        _logger = logger ?? NullLogger.Instance;
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <param name="validate">Extra check of the parsed value; false counts as invalid output (ParseError).</param>
    public async Task<AgentOutcome<T>> RunAsync<T>(
        string emailId,
        string agentName,
        Func<CancellationToken, Task<AgentResponse<T>>> call,
        Func<T, bool>? validate,
        CancellationToken ct)
        where T : class
    {
        var started = _time.GetTimestamp();
        var outcome = await RunAttemptsAsync(emailId, agentName, call, validate, ct).ConfigureAwait(false);
        return outcome with { Duration = _time.GetElapsedTime(started) };
    }

    private async Task<AgentOutcome<T>> RunAttemptsAsync<T>(
        string emailId,
        string agentName,
        Func<CancellationToken, Task<AgentResponse<T>>> call,
        Func<T, bool>? validate,
        CancellationToken ct)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(call);

        var transientRetries = 1;
        var parseRetries = 1;
        TokenUsage? tokens = null;

        for (var attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptCts.CancelAfter(_timeout);

            string failure;
            try
            {
                var response = await call(attemptCts.Token).ConfigureAwait(false);
                tokens = TokenUsage.Add(tokens, ToTokenUsage(response.Usage));

                if (TryRead(response, validate, out var value))
                {
                    return AgentOutcome<T>.Success(value, tokens);
                }

                if (parseRetries-- > 0)
                {
                    LogRetry(emailId, agentName, attempt, ReviewReasons.ParseError);
                    continue;
                }

                failure = ReviewReasons.ParseError;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsTransient(ex, _provider))
            {
                if (transientRetries-- > 0)
                {
                    LogRetry(emailId, agentName, attempt, ex.GetType().Name);
                    await Task.Delay(_retryDelay, ct).ConfigureAwait(false);
                    continue;
                }

                failure = ReviewReasons.ModelError;
                LogFailed(emailId, agentName, attempt, ex.GetType().Name);
                return AgentOutcome<T>.Failed(failure, tokens);
            }
            catch (Exception ex)
            {
                // Not transient (bad request, auth, content filter, bug): no retry, send the email to review.
                LogFailed(emailId, agentName, attempt, ex.GetType().Name);
                return AgentOutcome<T>.Failed(ReviewReasons.ModelError, tokens);
            }

            LogFailed(emailId, agentName, attempt, failure);
            return AgentOutcome<T>.Failed(failure, tokens);
        }
    }

    private static bool TryRead<T>(AgentResponse<T> response, Func<T, bool>? validate, out T value)
        where T : class
    {
        value = null!;
        try
        {
            if (response.Result is not { } result || (validate is not null && !validate(result)))
            {
                return false;
            }

            value = result;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            // No JSON text in the response at all.
            return false;
        }
    }

    /// <summary>
    /// Timeouts and network failures for any provider, plus what the provider strategy marks as transient
    /// (408, 429, 5xx and SDK network errors).
    /// </summary>
    public static bool IsTransient(Exception ex, ILlmProviderStrategy provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return ex switch
        {
            OperationCanceledException or TimeoutException or HttpRequestException { StatusCode: null } => true,
            HttpRequestException { StatusCode: { } status } => LlmSettings.IsTransientStatus((int)status),
            _ => provider.IsTransient(ex),
        };
    }

    private static TokenUsage? ToTokenUsage(UsageDetails? usage) => usage is null
        ? null
        : new TokenUsage(
            usage.InputTokenCount ?? 0,
            usage.OutputTokenCount ?? 0,
            usage.TotalTokenCount ?? (usage.InputTokenCount ?? 0) + (usage.OutputTokenCount ?? 0));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Email {EmailId}: {Agent} attempt {Attempt} failed ({Reason}), retrying once")]
    private partial void LogRetry(string emailId, string agent, int attempt, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Email {EmailId}: {Agent} gave up after attempt {Attempt} ({Reason})")]
    private partial void LogFailed(string emailId, string agent, int attempt, string reason);
}
