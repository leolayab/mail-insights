using System.Net;

namespace MailInsights.Mail;

/// <summary>Exponential backoff with jitter for rate-limited calls.</summary>
public sealed record RetryPolicy
{
    public static RetryPolicy Default { get; } = new();

    /// <summary>Total tries, the first one included.</summary>
    public int MaxAttempts { get; init; } = 5;

    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(32);

    /// <summary>
    /// Wait before retry number <paramref name="retry"/> (1-based): BaseDelay * 2^(retry-1), capped at MaxDelay, then
    /// scaled by a jitter factor in [0.5, 1) so many clients do not retry in lock step.
    /// </summary>
    public TimeSpan DelayFor(int retry, double random)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(retry, 1);
        var exponential = BaseDelay.TotalMilliseconds * Math.Pow(2, Math.Min(retry - 1, 20));
        var capped = Math.Min(exponential, MaxDelay.TotalMilliseconds);
        var jitter = 0.5 + (Math.Clamp(random, 0, 1) / 2);
        return TimeSpan.FromMilliseconds(capped * jitter);
    }
}

/// <summary>Waits between retries; tests replace it so they never sleep.</summary>
public delegate Task RetryDelay(TimeSpan delay, CancellationToken ct);

/// <summary>
/// Retries a provider call that was rate limited (as the provider's predicate decides), with exponential backoff and
/// jitter, honouring Retry-After when the provider sends one. Counts every attempt in mailinsights.mail.requests
/// (provider, operation, outcome). Never logs or tags URLs, queries or bodies.
/// </summary>
public sealed class RateLimitRetryHandler : DelegatingHandler
{
    private readonly string _provider;
    private readonly Func<HttpRequestMessage, string> _operationOf;
    private readonly Func<HttpStatusCode, string, bool> _isRateLimited;
    private readonly RetryPolicy _policy;
    private readonly RetryDelay _delay;
    private readonly Func<double> _random;

    /// <param name="isRateLimited">Status code and response body (error JSON) to "should retry".</param>
    public RateLimitRetryHandler(
        string provider,
        Func<HttpRequestMessage, string> operationOf,
        Func<HttpStatusCode, string, bool> isRateLimited,
        RetryPolicy? policy = null,
        RetryDelay? delay = null,
        Func<double>? random = null)
    {
        _provider = provider;
        _operationOf = operationOf;
        _isRateLimited = isRateLimited;
        _policy = policy ?? RetryPolicy.Default;
        _delay = delay ?? ((d, ct) => Task.Delay(d, ct));
        _random = random ?? Random.Shared.NextDouble;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var operation = _operationOf(request);
        for (var attempt = 1; ; attempt++)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (attempt < _policy.MaxAttempts && await IsRateLimitedAsync(response, cancellationToken).ConfigureAwait(false))
            {
                MailTelemetry.CountRequest(_provider, operation, MailTelemetry.Outcomes.RateLimited);
                var wait = RetryAfter(response) ?? _policy.DelayFor(attempt, _random());
                response.Dispose();
                await _delay(wait, cancellationToken).ConfigureAwait(false);
                continue;
            }

            MailTelemetry.CountRequest(_provider, operation, OutcomeOf(response.StatusCode));
            return response;
        }
    }

    public static string OutcomeOf(HttpStatusCode status) => status switch
    {
        >= HttpStatusCode.OK and < HttpStatusCode.MultipleChoices => MailTelemetry.Outcomes.Success,
        HttpStatusCode.Unauthorized => MailTelemetry.Outcomes.AuthExpired,
        HttpStatusCode.NotFound => MailTelemetry.Outcomes.NotFound,
        HttpStatusCode.TooManyRequests => MailTelemetry.Outcomes.RateLimited,
        _ => MailTelemetry.Outcomes.Error,
    };

    private async Task<bool> IsRateLimitedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return false;
        }

        var body = string.Empty;
        if (response.Content is { } content)
        {
            await content.LoadIntoBufferAsync(ct).ConfigureAwait(false);
            body = await content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }

        return _isRateLimited(response.StatusCode, body);
    }

    /// <summary>Retry-After in seconds or as a date, capped at the policy's MaxDelay.</summary>
    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        TimeSpan? wait = header?.Delta ?? (header?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        if (wait is not { } value)
        {
            return null;
        }

        return value < TimeSpan.Zero ? TimeSpan.Zero : value > _policy.MaxDelay ? _policy.MaxDelay : value;
    }
}
