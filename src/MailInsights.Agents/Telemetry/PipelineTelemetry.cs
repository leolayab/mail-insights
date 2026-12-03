using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MailInsights.Agents.Telemetry;

/// <summary>
/// The pipeline's ActivitySource and Meter (both "MailInsights.Pipeline") and the agents' source name
/// ("MailInsights.Agents"). BCL only: with no listener (evals, unit tests) nothing is created or recorded.
/// PRIVACY: tags hold ids, domains, categories, sources, reasons, counts and model names only; never a subject, a
/// full address, a body, a snippet, evidence or a model response.
/// </summary>
public static class PipelineTelemetry
{
    public const string SourceName = "MailInsights.Pipeline";
    public const string AgentsSourceName = "MailInsights.Agents";

    /// <summary>Meter the Agent Framework uses for its own gen_ai metrics (wildcard, for MeterProvider.AddMeter).</summary>
    public const string FrameworkMeterPattern = "*Microsoft.Agents.AI";

    public static readonly ActivitySource Source = new(SourceName);
    public static readonly Meter Meter = new(SourceName);

    public static readonly Counter<long> EmailsProcessed = Meter.CreateCounter<long>(
        "mailinsights.emails.processed", unit: "{email}", description: "Emails processed by the pipeline.");

    public static readonly Counter<long> EmailsReview = Meter.CreateCounter<long>(
        "mailinsights.emails.review", unit: "{email}", description: "Emails sent to review, once per reason.");

    public static readonly Counter<long> LlmTokens = Meter.CreateCounter<long>(
        "mailinsights.llm.tokens", unit: "{token}", description: "Model tokens spent, by agent, direction and invocation reason.");

    public static readonly Counter<double> LlmCost = Meter.CreateCounter<double>(
        "mailinsights.llm.cost", unit: "{currency}", description: "Estimated model cost (pricing.json currency), by agent.");

    public static readonly Histogram<double> EmailDuration = Meter.CreateHistogram<double>(
        "mailinsights.email.duration", unit: "ms", description: "Time to process and save one email.");

    public static readonly Histogram<double> RunDuration = Meter.CreateHistogram<double>(
        "mailinsights.run.duration", unit: "s", description: "Time for a whole run.");

    /// <summary>Span and tag names (one place, so tests and dashboards agree).</summary>
    public static class Spans
    {
        public const string Run = "pipeline.run";
        public const string Email = "email.process";
        public const string Clean = "email.clean";
        public const string Rules = "email.rules";
        public const string Classify = "email.classify";
        public const string Extract = "email.extract";
        public const string Validate = "email.validate";
        public const string Save = "email.save";
    }

    public static class Tags
    {
        public const string RunId = "run.id";
        public const string RunKind = "run.kind";
        public const string TriggerSource = "run.trigger_source";
        public const string TriggeredBy = "run.triggered_by";
        public const string EmailsRead = "emails.read";
        public const string EmailsProcessed = "emails.processed";
        public const string Status = "status";
        public const string EmailId = "email.id";
        public const string SenderDomain = "sender.domain";
        /// <summary>The category id. Never the name: names are user data and can reveal personal information.</summary>
        public const string CategoryId = "category.id";
        public const string Source = "source";
        public const string Confidence = "confidence";
        public const string NeedsReview = "needs_review";
        public const string ReviewReasons = "review.reasons";
        public const string Reason = "reason";
        public const string Agent = "agent";
        public const string Direction = "direction";
        public const string InvocationReasonMetric = "invocation.reason";
        public const string AgentName = "gen_ai.agent.name";
        public const string RequestModel = "gen_ai.request.model";
        public const string InvocationReason = "mailinsights.invocation.reason";
        public const string PromptVersion = "mailinsights.prompt.version";
        public const string ExtractionKind = "mailinsights.extraction.kind";
        public const string ErrorType = "error.type";
    }

    /// <summary>"classifier" or "extractor" for any of the pipeline's agent names (telemetry groups both extractors).</summary>
    public static string AgentGroup(string agentName) =>
        agentName == ClassifierAgent.Name ? ClassifierAgent.Name : ExtractorAgent.TelemetryName;

    /// <summary>
    /// Marks the span failed with the exception TYPE only. Exception messages can echo model output or email text,
    /// so they never go to telemetry.
    /// </summary>
    public static void RecordFailure(Activity? activity, Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        if (activity is null)
        {
            return;
        }

        var type = ex.GetType().Name;
        activity.SetTag(Tags.ErrorType, type);
        activity.SetStatus(ActivityStatusCode.Error, type);
        activity.AddEvent(new ActivityEvent("exception", tags: new ActivityTagsCollection { ["exception.type"] = ex.GetType().FullName }));
    }

    /// <summary>Marks the span failed for a pipeline reason (e.g. ModelError, ParseError) without an exception.</summary>
    public static void RecordFailure(Activity? activity, string reason)
    {
        if (activity is null)
        {
            return;
        }

        activity.SetTag(Tags.ErrorType, reason);
        activity.SetStatus(ActivityStatusCode.Error, reason);
    }

    /// <summary>
    /// The sender's domain, lower-cased, only when it is a plain DNS host name (letters, digits, hyphens; at least two
    /// labels of 1-63 characters; at most 253 characters). Anything else (comments, spaces, IP literals, junk after the
    /// "@") returns null and the tag is left out: the address is untrusted input. Never the local part.
    /// </summary>
    public static string? DomainOf(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        var text = address.Trim();
        var open = text.LastIndexOf('<');
        if (open >= 0 && text.EndsWith('>'))
        {
            text = text[(open + 1)..^1];
        }

        var at = text.LastIndexOf('@');
        if (at < 0)
        {
            return null;
        }

        var domain = text[(at + 1)..].ToLowerInvariant();
        return IsHostName(domain) ? domain : null;
    }

    private static bool IsHostName(string domain)
    {
        if (domain.Length is 0 or > 253)
        {
            return false;
        }

        var labels = domain.Split('.');
        return labels.Length >= 2 && labels.All(IsLabel) && !labels[^1].All(char.IsAsciiDigit);
    }

    private static bool IsLabel(string label) =>
        label.Length is >= 1 and <= 63
        && label[0] != '-'
        && label[^1] != '-'
        && label.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');
}
