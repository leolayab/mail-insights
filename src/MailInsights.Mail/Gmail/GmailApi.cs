using System.Net;
using Google;
using Google.Apis.Gmail.v1;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Http;
using Google.Apis.Requests;

namespace MailInsights.Mail.Gmail;

/// <summary>One page of message ids from users.messages.list.</summary>
public sealed record GmailIdPage(IReadOnlyList<string> Ids, string? NextPageToken);

public enum GmailFormat
{
    /// <summary>Headers From, To, Subject plus internalDate and snippet; no body.</summary>
    Metadata,

    /// <summary>The parsed MIME tree with text bodies; attachment bodies are never included (only their ids).</summary>
    Full,
}

/// <summary>
/// The ONLY Gmail calls MailInsights makes. All of them are reads (users.messages.list, users.messages.get,
/// users.getProfile) under the gmail.readonly scope. Never add a method that modifies, trashes, deletes, sends or
/// labels mail: a test fails if this folder mentions one.
/// </summary>
public interface IGmailApi
{
    /// <summary>users.messages.list with q, spam and trash excluded, up to 500 ids per page (newest first).</summary>
    Task<GmailIdPage> ListIdsAsync(string query, string? pageToken, CancellationToken ct);

    /// <summary>users.messages.get for up to <see cref="GoogleGmailApi.MaxBatchSize"/> ids in one batch call; ids that are gone are left out.</summary>
    Task<IReadOnlyList<Message>> GetBatchAsync(IReadOnlyList<string> ids, GmailFormat format, CancellationToken ct);

    /// <summary>users.getProfile: the mailbox address.</summary>
    Task<string> GetProfileAddressAsync(CancellationToken ct);
}

/// <summary>A Gmail call failed for a reason other than rate limiting or an expired connection. Holds no email content.</summary>
public sealed class GmailApiException : Exception
{
    public GmailApiException()
    {
    }

    public GmailApiException(string message)
        : base(message)
    {
    }

    public GmailApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// <see cref="IGmailApi"/> over the official client. Rate-limited batch items (429, or 403 rateLimitExceeded /
/// userRateLimitExceeded) are retried with backoff; whole calls are retried by <see cref="RateLimitRetryHandler"/>.
/// A 401 refreshes the access token once; a refresh that fails surfaces as <see cref="MailConnectionExpiredException"/>.
/// </summary>
public sealed class GoogleGmailApi(GmailService service, ITokenProvider tokens, RetryPolicy? policy = null, RetryDelay? delay = null) : IGmailApi
{
    /// <summary>Google recommends at most 50 calls per batch request.</summary>
    public const int MaxBatchSize = 50;

    public const string ProviderName = "Gmail";

    private static readonly string[] MetadataHeaders = ["From", "To", "Subject"];

    private readonly RetryPolicy _policy = policy ?? RetryPolicy.Default;
    private readonly RetryDelay _delay = delay ?? ((d, ct) => Task.Delay(d, ct));

    public Task<GmailIdPage> ListIdsAsync(string query, string? pageToken, CancellationToken ct) => WithAuthRetryAsync(async () =>
    {
        var request = service.Users.Messages.List("me");
        request.Q = query;
        request.IncludeSpamTrash = false;
        request.MaxResults = 500;
        request.PageToken = pageToken;
        var response = await request.ExecuteAsync(ct).ConfigureAwait(false);
        return new GmailIdPage(
            (response.Messages ?? []).Select(m => m.Id).Where(id => !string.IsNullOrEmpty(id)).ToList(),
            string.IsNullOrEmpty(response.NextPageToken) ? null : response.NextPageToken);
    });

    public Task<string> GetProfileAddressAsync(CancellationToken ct) => WithAuthRetryAsync(async () =>
    {
        var profile = await service.Users.GetProfile("me").ExecuteAsync(ct).ConfigureAwait(false);
        return profile.EmailAddress ?? string.Empty;
    });

    public async Task<IReadOnlyList<Message>> GetBatchAsync(IReadOnlyList<string> ids, GmailFormat format, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count > MaxBatchSize)
        {
            throw new ArgumentOutOfRangeException(nameof(ids), $"At most {MaxBatchSize} ids per batch.");
        }

        var found = new Dictionary<string, Message>(StringComparer.Ordinal);
        var pending = ids.Distinct(StringComparer.Ordinal).ToList();
        var authRetried = false;
        for (var attempt = 1; pending.Count > 0; attempt++)
        {
            var outcome = await ExecuteBatchAsync(pending, format, found, ct).ConfigureAwait(false);
            if (outcome.Unauthorized)
            {
                if (authRetried)
                {
                    throw new MailConnectionExpiredException(ProviderName);
                }

                authRetried = true;
                tokens.Invalidate();
                continue;
            }

            if (outcome.FailedStatus is { } status)
            {
                throw new GmailApiException($"Gmail messages.get failed with HTTP {(int)status}.");
            }

            pending = outcome.RateLimited;
            if (pending.Count == 0)
            {
                break;
            }

            if (attempt >= _policy.MaxAttempts)
            {
                throw new GmailApiException($"Gmail is still rate limiting after {attempt} attempts.");
            }

            await _delay(_policy.DelayFor(attempt, Random.Shared.NextDouble()), ct).ConfigureAwait(false);
        }

        return ids.Distinct(StringComparer.Ordinal).Where(found.ContainsKey).Select(id => found[id]).ToList();
    }

    private sealed record BatchOutcome(List<string> RateLimited, bool Unauthorized, HttpStatusCode? FailedStatus);

    private async Task<BatchOutcome> ExecuteBatchAsync(List<string> ids, GmailFormat format, Dictionary<string, Message> found, CancellationToken ct)
    {
        var rateLimited = new List<string>();
        var unauthorized = false;
        HttpStatusCode? failed = null;
        var batch = new BatchRequest(service);
        foreach (var id in ids)
        {
            var request = service.Users.Messages.Get("me", id);
            if (format == GmailFormat.Metadata)
            {
                request.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Metadata;
                request.MetadataHeaders = MetadataHeaders;
            }
            else
            {
                request.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Full;
            }

            batch.Queue<Message>(request, (message, error, _, response) =>
            {
                var status = response.StatusCode;
                if (error is null && message is not null)
                {
                    found[id] = message;
                    MailTelemetry.CountRequest("gmail", "get", MailTelemetry.Outcomes.Success);
                }
                else if (status == HttpStatusCode.NotFound)
                {
                    MailTelemetry.CountRequest("gmail", "get", MailTelemetry.Outcomes.NotFound);
                }
                else if (GmailRateLimit.IsRateLimited(status, error))
                {
                    rateLimited.Add(id);
                    MailTelemetry.CountRequest("gmail", "get", MailTelemetry.Outcomes.RateLimited);
                }
                else if (status == HttpStatusCode.Unauthorized)
                {
                    unauthorized = true;
                    MailTelemetry.CountRequest("gmail", "get", MailTelemetry.Outcomes.AuthExpired);
                }
                else
                {
                    failed ??= status;
                    MailTelemetry.CountRequest("gmail", "get", MailTelemetry.Outcomes.Error);
                }
            });
        }

        try
        {
            await batch.ExecuteAsync(ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.InnerException is GoogleApiException { HttpStatusCode: HttpStatusCode.Unauthorized })
        {
            return new BatchOutcome([], Unauthorized: true, null);
        }
        catch (HttpRequestException ex) when (ex.InnerException is GoogleApiException api)
        {
            throw new GmailApiException($"Gmail batch request failed with HTTP {(int)api.HttpStatusCode}.");
        }

        return new BatchOutcome(rateLimited, unauthorized, failed);
    }

    /// <summary>Runs a call; on 401 forgets the access token and tries once more (the refresh may then report expiry).</summary>
    private async Task<T> WithAuthRetryAsync<T>(Func<Task<T>> call)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await call().ConfigureAwait(false);
            }
            catch (GoogleApiException ex) when (ex.HttpStatusCode == HttpStatusCode.Unauthorized)
            {
                if (attempt >= 2)
                {
                    throw new MailConnectionExpiredException(ProviderName);
                }

                tokens.Invalidate();
            }
            catch (GoogleApiException ex)
            {
                throw new GmailApiException($"Gmail request failed with HTTP {(int)ex.HttpStatusCode}.");
            }
        }
    }
}

/// <summary>Gmail's rate-limit signals: 429, or 403 with reason rateLimitExceeded / userRateLimitExceeded.</summary>
public static class GmailRateLimit
{
    private static readonly string[] Reasons = ["rateLimitExceeded", "userRateLimitExceeded"];

    public static bool IsRateLimited(HttpStatusCode status, string body) =>
        status == HttpStatusCode.TooManyRequests
        || (status == HttpStatusCode.Forbidden && Reasons.Any(r => body.Contains($"\"{r}\"", StringComparison.Ordinal)));

    public static bool IsRateLimited(HttpStatusCode status, RequestError? error) =>
        status == HttpStatusCode.TooManyRequests
        || (error?.Code ?? (int)status) == 429
        || (status == HttpStatusCode.Forbidden && (error?.Errors ?? []).Any(e => Reasons.Contains(e.Reason, StringComparer.Ordinal)));

    /// <summary>Operation name for mailinsights.mail.requests, from the request path only.</summary>
    public static string OperationOf(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var path = request.RequestUri?.AbsolutePath ?? string.Empty;
        if (path.StartsWith("/batch", StringComparison.Ordinal))
        {
            return "get_batch";
        }

        if (path.EndsWith("/profile", StringComparison.Ordinal))
        {
            return "profile";
        }

        return path.EndsWith("/messages", StringComparison.Ordinal) ? "list" : "get";
    }
}

/// <summary>Adds "Authorization: Bearer" from the account's token provider to every Gmail request.</summary>
internal sealed class BearerTokenInitializer(ITokenProvider tokens) : IConfigurableHttpClientInitializer, IHttpExecuteInterceptor
{
    public void Initialize(ConfigurableHttpClient httpClient) => httpClient.MessageHandler.AddExecuteInterceptor(this);

    public async Task InterceptAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = await tokens.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
    }
}

/// <summary>Builds the client's handler chain: rate-limit retries over the app's primary handler.</summary>
internal sealed class GmailHttpClientFactory(Func<HttpMessageHandler> primary, RetryPolicy policy, RetryDelay? delay) : Google.Apis.Http.HttpClientFactory
{
    protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) =>
        new RateLimitRetryHandler("gmail", GmailRateLimit.OperationOf, GmailRateLimit.IsRateLimited, policy, delay)
        {
            InnerHandler = primary(),
        };
}
