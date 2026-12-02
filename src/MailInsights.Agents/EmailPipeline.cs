using System.Diagnostics;
using MailInsights.Agents.Telemetry;
using MailInsights.Core;
using MailInsights.Core.Categories;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Rules;
using MailInsights.Core.Validation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailInsights.Agents;

public sealed class PipelineOptions
{
    public const string SectionName = "Pipeline";

    /// <summary>Most emails one run reads (newest first), capped at <see cref="MailLimits.MaxListLimit"/>.</summary>
    public int MaxEmailsPerRun { get; set; } = 100;

    /// <summary>Below this confidence an email goes to review.</summary>
    public double MinConfidence { get; set; } = 0.7;
}

/// <summary>
/// Deterministic orchestration: clean -> rules -> classifier (only when rules are unsure or the sender is
/// suspicious) -> extractor (only categories with Purchase or Statement extraction, never for suspicious or injected
/// emails) -> evidence validation -> in-run dedup by OrderId. The agents never choose the next step. Anything uncertain
/// sets NeedsReview with a reason. Logs ids (email and category), sources, reasons and tokens only; never category
/// names, which are user data.
/// </summary>
public sealed partial class EmailPipeline
{
    private readonly IMailSource _source;
    private readonly CategorySet _categories;
    private readonly RuleClassifier _rules;
    private readonly ClassifierAgent _classifier;
    private readonly ExtractorAgent _extractor;
    private readonly EvidenceValidator _validator;
    private readonly PipelineOptions _options;
    private readonly ILogger _logger;
    private readonly Func<AgentCall, decimal?>? _costOf;

    /// <param name="costOf">Estimated cost of one model call (null when unknown), for the mailinsights.llm.cost metric.</param>
    /// <param name="categories">The active categories for this run (the same snapshot the rules and classifier use).</param>
    public EmailPipeline(
        IMailSource source,
        CategorySet categories,
        RuleClassifier rules,
        ClassifierAgent classifier,
        ExtractorAgent extractor,
        EvidenceValidator validator,
        PipelineOptions options,
        ILogger<EmailPipeline>? logger = null,
        Func<AgentCall, decimal?>? costOf = null)
    {
        _costOf = costOf;
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _categories = categories ?? throw new ArgumentNullException(nameof(categories));
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _classifier = classifier ?? throw new ArgumentNullException(nameof(classifier));
        _extractor = extractor ?? throw new ArgumentNullException(nameof(extractor));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        if (options.MaxEmailsPerRun <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxEmailsPerRun must be positive.");
        }
    }

    /// <summary>Reads the newest <see cref="PipelineOptions.MaxEmailsPerRun"/> emails and processes them.</summary>
    public async Task<IReadOnlyList<PipelineResult>> RunAsync(DateTimeOffset? since, CancellationToken ct)
    {
        var limit = Math.Min(_options.MaxEmailsPerRun, MailLimits.MaxListLimit);
        var summaries = await _source.ListMessagesAsync(since, limit, ct).ConfigureAwait(false);

        var messages = new List<EmailMessage>(summaries.Count);
        foreach (var summary in summaries)
        {
            var message = await _source.GetMessageAsync(summary.Id, ct).ConfigureAwait(false);
            if (message is null)
            {
                LogMissing(summary.Id);
                continue;
            }

            messages.Add(message);
        }

        return await ProcessAsync(messages, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Processes at most MaxEmailsPerRun messages, oldest first, so the first copy of an order is the one kept and
    /// later copies are flagged as duplicates.
    /// </summary>
    public async Task<IReadOnlyList<PipelineResult>> ProcessAsync(IEnumerable<EmailMessage> messages, CancellationToken ct)
    {
        var results = new List<PipelineResult>();
        await foreach (var result in ProcessStreamAsync(messages, ct).ConfigureAwait(false))
        {
            results.Add(result);
        }

        return results;
    }

    /// <summary>
    /// Same as <see cref="ProcessAsync"/>, but yields each result as soon as it is ready, so a caller can save it
    /// (and report progress) before the next email is processed. In-run duplicate detection is kept across the stream.
    /// </summary>
    /// <param name="afterEach">
    /// Optional step run for every result before it is yielded, inside the email's email.process span as email.save
    /// (the caller's save). It returns the review state actually saved (null: as the pipeline decided), which the
    /// span's review tags and the review metric use. An exception fails the span and ends the stream.
    /// </param>
    public async IAsyncEnumerable<PipelineResult> ProcessStreamAsync(
        IEnumerable<EmailMessage> messages,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,
        Func<PipelineResult, CancellationToken, Task<SavedReview?>>? afterEach = null)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var ordered = messages
            .OrderBy(m => m.ReceivedAt)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .Take(_options.MaxEmailsPerRun)
            .ToList();

        var seenOrders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var message in ordered)
        {
            ct.ThrowIfCancellationRequested();

            // The whole email (steps and save) completes before the yield: Activity.Current does not survive a yield.
            var result = await ProcessTracedAsync(message, seenOrders, afterEach, ct).ConfigureAwait(false);
            LogResult(
                result.EmailId,
                result.CategoryId,
                result.Source,
                result.NeedsReview ? string.Join(",", result.ReviewReasons) : "none",
                result.Tokens?.TotalTokens ?? 0);
            yield return result;
        }
    }

    /// <summary>One email in its email.process span (child of the caller's span, normally pipeline.run), plus metrics.</summary>
    private async Task<PipelineResult> ProcessTracedAsync(
        EmailMessage message,
        HashSet<string> seenOrders,
        Func<PipelineResult, CancellationToken, Task<SavedReview?>>? afterEach,
        CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        using var emailScope = TelemetryContext.BeginEmail(message.Id);
        using var span = StartSpan(PipelineTelemetry.Spans.Email);
        span?.SetTag(PipelineTelemetry.Tags.EmailId, message.Id);
        try
        {
            var result = await ProcessOneAsync(message, seenOrders, span, ct).ConfigureAwait(false);
            span?.SetTag(PipelineTelemetry.Tags.CategoryId, result.CategoryId);
            span?.SetTag(PipelineTelemetry.Tags.Source, result.Source.ToLowerInvariant());
            span?.SetTag(PipelineTelemetry.Tags.Confidence, result.Confidence);

            SavedReview? saved = null;
            if (afterEach is not null)
            {
                using var save = StartSpan(PipelineTelemetry.Spans.Save);
                try
                {
                    saved = await afterEach(result, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    PipelineTelemetry.RecordFailure(save, ex);
                    throw;
                }
            }

            // Review tags and metrics describe what was saved, which can differ from the pipeline's own decision.
            var review = saved ?? new SavedReview(result.NeedsReview, result.ReviewReasons);
            span?.SetTag(PipelineTelemetry.Tags.NeedsReview, review.NeedsReview);
            if (review.NeedsReview)
            {
                span?.SetTag(PipelineTelemetry.Tags.ReviewReasons, string.Join(",", review.Reasons));
            }

            RecordMetrics(result, review);
            return result;
        }
        catch (Exception ex)
        {
            PipelineTelemetry.RecordFailure(span, ex);
            throw;
        }
        finally
        {
            PipelineTelemetry.EmailDuration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static void RecordMetrics(PipelineResult result, SavedReview review)
    {
        PipelineTelemetry.EmailsProcessed.Add(
            1,
            new KeyValuePair<string, object?>(PipelineTelemetry.Tags.CategoryId, result.CategoryId),
            new KeyValuePair<string, object?>(PipelineTelemetry.Tags.Source, result.Source.ToLowerInvariant()));
        foreach (var reason in review.Reasons.Distinct(StringComparer.Ordinal))
        {
            PipelineTelemetry.EmailsReview.Add(1, new KeyValuePair<string, object?>(PipelineTelemetry.Tags.Reason, reason));
        }
    }

    /// <summary>
    /// Tokens and estimated cost of one model call, recorded as soon as the call returns, so spend is counted even if
    /// a later step (validation, save) fails or the run is cancelled.
    /// </summary>
    private void RecordModelCall(AgentCall call)
    {
        var input = call.Tokens?.InputTokens ?? 0;
        var output = call.Tokens?.OutputTokens ?? 0;
        var agent = new KeyValuePair<string, object?>(PipelineTelemetry.Tags.Agent, PipelineTelemetry.AgentGroup(call.Agent));
        var reason = new KeyValuePair<string, object?>(PipelineTelemetry.Tags.InvocationReasonMetric, call.InvocationReason ?? "unknown");
        PipelineTelemetry.LlmTokens.Add(input, agent, new(PipelineTelemetry.Tags.Direction, "input"), reason);
        PipelineTelemetry.LlmTokens.Add(output, agent, new(PipelineTelemetry.Tags.Direction, "output"), reason);
        if (_costOf?.Invoke(call) is { } cost)
        {
            PipelineTelemetry.LlmCost.Add((double)cost, agent);
        }
    }

    private static Activity? StartSpan(string name) => PipelineTelemetry.Source.StartActivity(name);

    private static async Task<T> InSpanAsync<T>(string name, Func<Activity?, Task<T>> step)
    {
        using var span = StartSpan(name);
        try
        {
            return await step(span).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            PipelineTelemetry.RecordFailure(span, ex);
            throw;
        }
    }

    private static T InSpan<T>(string name, Func<T> step)
    {
        using var span = StartSpan(name);
        try
        {
            return step();
        }
        catch (Exception ex)
        {
            PipelineTelemetry.RecordFailure(span, ex);
            throw;
        }
    }

    private async Task<PipelineResult> ProcessOneAsync(EmailMessage message, HashSet<string> seenOrders, Activity? emailSpan, CancellationToken ct)
    {
        var clean = InSpan(PipelineTelemetry.Spans.Clean, () => EmailCleaner.Clean(message));
        emailSpan?.SetTag(PipelineTelemetry.Tags.SenderDomain, PipelineTelemetry.DomainOf(clean.From.Address));
        var rules = InSpan(PipelineTelemetry.Spans.Rules, () => _rules.Classify(clean));
        var reasons = new List<string>();
        var calls = new List<AgentCall>();
        string? classifierReason = null;
        TokenUsage? tokens = null;

        int category;
        string source;
        double confidence;
        var injection = false;

        if (rules.CategoryId is { } ruleCategory && !rules.Suspicious)
        {
            (category, source, confidence) = (ruleCategory, PipelineSources.Rules, rules.Confidence);
        }
        else
        {
            source = PipelineSources.Llm;
            var invocation = rules.Suspicious ? InvocationReasons.SuspiciousSender : InvocationReasons.RulesUnsure;
            var outcome = await InSpanAsync(PipelineTelemetry.Spans.Classify, async span =>
            {
                span?.SetTag(PipelineTelemetry.Tags.InvocationReason, invocation);
                using var call = TelemetryContext.BeginModelCall(invocation);
                var o = await _classifier.ClassifyAsync(clean, rules, _rules.TrustedSenderOf(clean.From), ct).ConfigureAwait(false);
                if (o.Value is null)
                {
                    PipelineTelemetry.RecordFailure(span, o.Failure ?? ReviewReasons.ModelError);
                }

                return o;
            }).ConfigureAwait(false);
            tokens = TokenUsage.Add(tokens, outcome.Tokens);
            var classifyCall = new AgentCall(ClassifierAgent.Name, outcome.Duration, outcome.Tokens, outcome.Value is not null, invocation);
            RecordModelCall(classifyCall);
            calls.Add(classifyCall);
            if (outcome.Value is { } classification)
            {
                (confidence, injection) = (classification.Confidence, classification.InjectionDetected);
                classifierReason = classification.Reason;

                // The schema restricts the id to active categories, but the answer is checked anyway: an unknown,
                // archived or malformed id goes to Other and to review, never to a guess.
                if (_categories.Resolve(classification.CategoryId) is { } resolved)
                {
                    category = resolved.Id;
                }
                else
                {
                    category = _categories.Other.Id;
                    reasons.Add(ReviewReasons.UnknownCategory);
                }

                if (confidence < _options.MinConfidence)
                {
                    reasons.Add(ReviewReasons.LowConfidence);
                }
            }
            else
            {
                (category, confidence) = (_categories.Other.Id, 0);
                reasons.Add(outcome.Failure ?? ReviewReasons.ModelError);
            }
        }

        if (rules.Suspicious)
        {
            reasons.Add(ReviewReasons.Suspicious);
        }

        if (injection)
        {
            reasons.Add(ReviewReasons.InjectionDetected);
        }

        var untrusted = rules.Suspicious || injection;
        if (untrusted && _categories.ExtractionOf(category) == ExtractionType.Statement)
        {
            // Never count a spoofed or manipulated email as a statement or account alert, whatever the model said.
            category = _categories.Other.Id;
            reasons.Add(ReviewReasons.FinancialDowngraded);
        }

        object? extraction = null;
        ValidationResult? validation = null;
        var extractionType = _categories.ExtractionOf(category);
        if (!untrusted && extractionType != ExtractionType.None)
        {
            (extraction, validation, var extractCall, var failure) = await ExtractAsync(clean, extractionType, ct).ConfigureAwait(false);
            tokens = TokenUsage.Add(tokens, extractCall.Tokens);
            RecordModelCall(extractCall);
            calls.Add(extractCall);

            if (failure is not null)
            {
                reasons.Add(failure);
            }

            if (validation is not null)
            {
                reasons.AddRange(validation.Issues
                    .Where(i => i.Severity == IssueSeverity.Error)
                    .Select(i => i.Code)
                    .Distinct()
                    .Select(ReviewReasons.ValidationFailed));
            }

            if (IsDuplicateOrder(extraction, validation, seenOrders))
            {
                reasons.Add(ReviewReasons.DuplicateOrder);
            }
        }

        return new PipelineResult(
            clean.Id,
            category,
            source,
            confidence,
            rules.MatchedRules,
            extraction,
            validation,
            reasons.Count > 0,
            reasons,
            tokens,
            classifierReason,
            calls);
    }

    private async Task<(object? Extraction, ValidationResult? Validation, AgentCall Call, string? Failure)> ExtractAsync(
        CleanEmail clean,
        ExtractionType extractionType,
        CancellationToken ct)
    {
        const string invocation = InvocationReasons.ExtractionRequired;
        if (extractionType == ExtractionType.Purchase)
        {
            var outcome = await ExtractTracedAsync("purchase", () => _extractor.ExtractPurchaseAsync(clean, ct)).ConfigureAwait(false);
            var call = new AgentCall(ExtractorAgent.PurchaseName, outcome.Duration, outcome.Tokens, outcome.Value is not null, invocation);
            return outcome.Value is { } purchase
                ? (purchase, InSpan(PipelineTelemetry.Spans.Validate, () => _validator.Validate(purchase, clean)), call, null)
                : (null, null, call, outcome.Failure);
        }

        var statementOutcome = await ExtractTracedAsync("statement", () => _extractor.ExtractStatementAsync(clean, ct)).ConfigureAwait(false);
        var statementCall = new AgentCall(ExtractorAgent.StatementName, statementOutcome.Duration, statementOutcome.Tokens, statementOutcome.Value is not null, invocation);
        return statementOutcome.Value is { } statement
            ? (statement, InSpan(PipelineTelemetry.Spans.Validate, () => _validator.Validate(statement, clean)), statementCall, null)
            : (null, null, statementCall, statementOutcome.Failure);
    }

    private static Task<AgentOutcome<T>> ExtractTracedAsync<T>(string kind, Func<Task<AgentOutcome<T>>> extract)
        where T : class =>
        InSpanAsync(PipelineTelemetry.Spans.Extract, async span =>
        {
            span?.SetTag(PipelineTelemetry.Tags.InvocationReason, InvocationReasons.ExtractionRequired);
            span?.SetTag(PipelineTelemetry.Tags.ExtractionKind, kind);
            using var call = TelemetryContext.BeginModelCall(InvocationReasons.ExtractionRequired);
            var outcome = await extract().ConfigureAwait(false);
            if (outcome.Value is null)
            {
                PipelineTelemetry.RecordFailure(span, outcome.Failure ?? ReviewReasons.ModelError);
            }

            return outcome;
        });

    /// <summary>
    /// Only an order id that passed validation counts, so a fabricated id cannot mark a real order as a duplicate.
    /// The first email with an id is kept; later ones are flagged.
    /// </summary>
    private static bool IsDuplicateOrder(object? extraction, ValidationResult? validation, HashSet<string> seenOrders)
    {
        if (extraction is not PurchaseData { OrderId.Value: { } orderId } || string.IsNullOrWhiteSpace(orderId))
        {
            return false;
        }

        if (validation?.Issues.Any(i => i.Field == "OrderId" && i.Severity == IssueSeverity.Error) == true)
        {
            return false;
        }

        return !seenOrders.Add(orderId.Trim());
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Email {EmailId}: category {CategoryId} via {Source}, review {Reasons}, tokens {Tokens}")]
    private partial void LogResult(string emailId, int categoryId, string source, string reasons, long tokens);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Email {EmailId} was listed but could not be read; skipped")]
    private partial void LogMissing(string emailId);
}
