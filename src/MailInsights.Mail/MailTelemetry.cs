using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MailInsights.Mail;

/// <summary>
/// Spans and metrics of mailbox access ("MailInsights.Mail"). PRIVACY: counts, durations, provider and outcome only;
/// never a subject, an address, a body, a snippet, a query, a token or the account email.
/// </summary>
public static class MailTelemetry
{
    public const string SourceName = "MailInsights.Mail";

    public static readonly ActivitySource Source = new(SourceName);
    public static readonly Meter Meter = new(SourceName);

    /// <summary>One per HTTP call to a provider, including retries, to watch rate limiting.</summary>
    public static readonly Counter<long> Requests = Meter.CreateCounter<long>(
        "mailinsights.mail.requests", unit: "{request}", description: "HTTP calls to mail providers, by provider, operation and outcome.");

    public static class Spans
    {
        public const string List = "mail.list";
        public const string GetBatch = "mail.get_batch";
    }

    public static class Tags
    {
        public const string Provider = "mail.provider";
        public const string Operation = "operation";
        public const string Outcome = "outcome";
        public const string PageCount = "mail.page_count";
        public const string MessageCount = "mail.message_count";
        public const string BatchSize = "mail.batch_size";
        public const string Attempts = "mail.attempts";
    }

    public static class Outcomes
    {
        public const string Success = "success";
        public const string RateLimited = "rate_limited";
        public const string NotFound = "not_found";
        public const string AuthExpired = "auth_expired";
        public const string Error = "error";
    }

    public static void CountRequest(string provider, string operation, string outcome) =>
        Requests.Add(
            1,
            new KeyValuePair<string, object?>(Tags.Provider, provider),
            new KeyValuePair<string, object?>(Tags.Operation, operation),
            new KeyValuePair<string, object?>(Tags.Outcome, outcome));
}
