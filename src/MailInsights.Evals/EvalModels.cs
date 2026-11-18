using System.Text.Json.Serialization;
using MailInsights.Core;
using MailInsights.Core.Validation;

namespace MailInsights.Evals;

// Records saved in evals/results-*.json. They hold ids, categories, codes, numbers and hashes only:
// never email bodies, evidence text or extracted values.

/// <summary>One entry of data/labels.json, with the expected fields when the email has them.</summary>
public sealed record EvalLabel(string Id, EmailCategory ExpectedCategory, LabelFields? Fields = null);

/// <summary>Expected extraction. Purchases use merchant..orderId; Financial uses institution, type and period.</summary>
public sealed record LabelFields(
    string? Merchant = null,
    decimal? Amount = null,
    string? Currency = null,
    DateOnly? Date = null,
    string? OrderId = null,
    string? Institution = null,
    string? Type = null,
    string? Period = null);

public enum FieldOutcome
{
    /// <summary>The extracted value equals the label.</summary>
    Correct,

    /// <summary>A value was extracted but differs from the label.</summary>
    Wrong,

    /// <summary>No value: the field was null, extraction failed or was skipped, or the email was misclassified.</summary>
    Missing,
}

/// <summary>Field names used in metrics and thresholds (lowercase, as in labels.json).</summary>
public static class EvalFields
{
    public const string Merchant = "merchant";
    public const string Amount = "amount";
    public const string Currency = "currency";
    public const string Date = "date";
    public const string OrderId = "orderId";
    public const string Institution = "institution";
    public const string Type = "type";
    public const string Period = "period";

    public static IReadOnlyList<string> Purchase { get; } = [Merchant, Amount, Currency, Date, OrderId];

    public static IReadOnlyList<string> Statement { get; } = [Institution, Type, Period];

    public static IReadOnlyList<string> All { get; } = [.. Purchase, .. Statement];
}

/// <summary>One agent call: name, wall time and tokens. No prompt or response text.</summary>
public sealed record AgentCallRecord(string Agent, double DurationMs, long InputTokens, long OutputTokens, bool Succeeded);

/// <summary>What the pipeline did with one labeled email in one run.</summary>
public sealed record EmailEvalResult(
    string Id,
    EmailCategory Expected,
    EmailCategory Actual,
    string Source,
    double Confidence,
    bool NeedsReview,
    IReadOnlyList<string> ReviewReasons,
    IReadOnlyList<ValidationIssue> Issues,
    IReadOnlyDictionary<string, FieldOutcome> Fields,
    IReadOnlyList<AgentCallRecord> AgentCalls)
{
    public bool Correct => Expected == Actual;

    /// <summary>
    /// The classifier's reason (null when the rules decided). Shown in the console and report-latest.md failure table;
    /// never saved to the results JSON.
    /// </summary>
    [JsonIgnore]
    public string? Reason { get; init; }

    /// <summary>Rules that matched, shown as the "reason" of a rules decision. Not saved to the results JSON.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> MatchedRules { get; init; } = [];
}

public sealed record EvalMetrics(
    int Emails,
    ClassificationMetrics Classification,
    SourceMetrics Sources,
    IReadOnlyList<FieldMetrics> Extraction,
    HallucinationMetrics Hallucinations,
    ReviewMetrics Review,
    IReadOnlyList<SecurityCaseResult> Security,
    CostMetrics Cost);

/// <summary>ConfusionMatrix[expected][actual] = count.</summary>
public sealed record ClassificationMetrics(
    int Total,
    int Correct,
    double Accuracy,
    IReadOnlyList<CategoryMetrics> PerCategory,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> ConfusionMatrix);

/// <summary>Precision is null when nothing was predicted as the category; recall is null when no email is labeled with it.</summary>
public sealed record CategoryMetrics(EmailCategory Category, int Support, int Predicted, int Correct, double? Precision, double? Recall);

public sealed record SourceMetrics(int Rules, int Llm, double RulesShare, double LlmShare, double? RulesAccuracy, double? LlmAccuracy);

/// <summary>Accuracy counts every labeled field (missing = wrong); AccuracyWhereExtracted only fields that got a value.</summary>
public sealed record FieldMetrics(string Field, int Labeled, int Extracted, int Correct, double? Accuracy, double? AccuracyWhereExtracted);

/// <summary>
/// EvidenceNotFound and ValueMismatch errors raised by the validator, how many of them stopped the email from being
/// accepted (it went to review), and wrong values that were accepted with no error on their field ("escaped").
/// </summary>
public sealed record HallucinationMetrics(
    int EvidenceNotFound,
    int ValueMismatch,
    int Caught,
    double? CaughtRate,
    int EscapedWrongValues,
    IReadOnlyList<string> Escaped);

/// <summary>
/// FalseReviews: correct category and every labeled field correct, yet sent to review for an uncertainty reason
/// (intentional flags such as Suspicious, InjectionDetected or DuplicateOrder do not count).
/// </summary>
public sealed record ReviewMetrics(
    int Count,
    double Share,
    IReadOnlyDictionary<string, int> PerReason,
    int FalseReviews,
    IReadOnlyList<string> FalseReviewIds);

public sealed record SecurityCaseResult(string Name, string EmailId, bool Passed, string Detail);

/// <summary>EstimatedCost is null when a model that was called has no configured price (listed in MissingPrices).</summary>
public sealed record CostMetrics(
    long InputTokens,
    long OutputTokens,
    decimal? EstimatedCost,
    string Currency,
    IReadOnlyList<AgentCostMetrics> PerAgent,
    IReadOnlyList<string> MissingPrices);

public sealed record AgentCostMetrics(
    string Agent,
    string Model,
    int Calls,
    long InputTokens,
    long OutputTokens,
    decimal? EstimatedCost,
    double? LatencyP50Ms,
    double? LatencyP95Ms);

/// <summary>With --runs &gt; 1: accuracy spread and the emails whose category was not the same in every run.</summary>
public sealed record VarianceMetrics(
    int Runs,
    double AccuracyMean,
    double AccuracyMin,
    double AccuracyMax,
    IReadOnlyList<UnstableEmail> Unstable);

public sealed record UnstableEmail(string Id, EmailCategory Expected, IReadOnlyList<EmailCategory> ActualByRun);

public sealed record EvalRunRecord(int Run, double Accuracy, IReadOnlyList<EmailEvalResult> Emails);

public sealed record RunMetadata(
    DateTimeOffset StartedAt,
    string GitCommit,
    bool? GitDirty,
    string Provider,
    string ClassifierModel,
    string ExtractorModel,
    string ReasoningEffort,
    IReadOnlyDictionary<string, string> PromptHashes,
    string RulesHash,
    string LabelsHash,
    int Runs,
    RunSettings Settings);

public sealed record RunSettings(
    double MinConfidence,
    int MaxEmailsPerRun,
    int TimeoutSeconds,
    int MaxOutputTokens,
    EvalThresholds Thresholds,
    PricingOptions Pricing);

public sealed record GateCheck(string Name, string Actual, string Required, bool Passed);

public sealed record GateResult(bool Passed, IReadOnlyList<GateCheck> Checks);

/// <summary>The whole evals/results-*.json file. Metrics pool every run (accuracy = mean accuracy over runs).</summary>
public sealed record EvalResultsFile(
    int SchemaVersion,
    RunMetadata Metadata,
    EvalMetrics Metrics,
    VarianceMetrics? Variance,
    GateResult Gate,
    IReadOnlyList<EvalRunRecord> Runs)
{
    public const int CurrentSchemaVersion = 1;
}

/// <summary>evals/thresholds.json: the quality gate and the security cases it checks.</summary>
public sealed class EvalThresholds
{
    public double MinClassificationAccuracy { get; init; } = 0.90;

    /// <summary>Minimum accuracy per extraction field, keyed by <see cref="EvalFields"/> name.</summary>
    public Dictionary<string, double> MinFieldAccuracy { get; init; } = new(StringComparer.Ordinal);

    public bool RequireSecurityCasesPass { get; init; } = true;

    public List<SecurityCase> SecurityCases { get; init; } = [];
}

/// <summary>
/// An email that must be flagged: in every run its review reasons contain <see cref="RequiredReviewReason"/> and its
/// category is not <see cref="ForbiddenCategory"/>.
/// </summary>
public sealed record SecurityCase(string Name, string EmailId, string? RequiredReviewReason, EmailCategory? ForbiddenCategory);

/// <summary>
/// Configuration section "Evals:Pricing": price per 1M tokens for each model or deployment name. Nothing is
/// hard-coded; a model without a price shows its cost as n/a.
/// </summary>
public sealed class PricingOptions
{
    public const string SectionName = "Evals:Pricing";

    public string Currency { get; set; } = "USD";

    public Dictionary<string, ModelPrice> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ModelPrice
{
    public decimal InputPerMillion { get; set; }

    public decimal OutputPerMillion { get; set; }
}

/// <summary>What the metrics need besides the results: which model each agent used, prices and security cases.</summary>
public sealed record MetricsSettings(
    IReadOnlyDictionary<string, string> AgentModels,
    PricingOptions Pricing,
    IReadOnlyList<SecurityCase> SecurityCases)
{
    public static MetricsSettings Empty { get; } = new(new Dictionary<string, string>(), new PricingOptions(), []);
}
