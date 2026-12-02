using MailInsights.Core.Validation;

namespace MailInsights.Core.Pipeline;

/// <summary>
/// What the pipeline decided for one email. Holds no email body or evidence text beyond <see cref="Extraction"/>,
/// so everything except Extraction is safe to log.
/// </summary>
/// <param name="Source"><see cref="PipelineSources.Rules"/> or <see cref="PipelineSources.Llm"/>.</param>
/// <param name="Extraction"><see cref="Extraction.PurchaseData"/>, <see cref="Extraction.StatementData"/> or null.</param>
/// <param name="ClassifierReason">The classifier agent's one-sentence reason; null when the rules decided.</param>
/// <param name="AgentCalls">Every agent call made for this email, in order; empty when no model was used.</param>
public sealed record PipelineResult(
    string EmailId,
    int CategoryId,
    string Source,
    double Confidence,
    IReadOnlyList<string> MatchedRules,
    object? Extraction,
    ValidationResult? Validation,
    bool NeedsReview,
    IReadOnlyList<string> ReviewReasons,
    TokenUsage? Tokens,
    string? ClassifierReason = null,
    IReadOnlyList<AgentCall>? AgentCalls = null);

/// <summary>
/// The review state actually saved for an email. Saving can differ from the pipeline's result: it adds DuplicateOrder
/// for an order saved by an earlier run, and keeps an existing human review decision.
/// </summary>
public sealed record SavedReview(bool NeedsReview, IReadOnlyList<string> Reasons);

public static class PipelineSources
{
    public const string Rules = "Rules";
    public const string Llm = "Llm";
}

/// <summary>Why an email went to the review queue. Validation errors add "ValidationFailed:&lt;code&gt;".</summary>
public static class ReviewReasons
{
    public const string Suspicious = "Suspicious";
    public const string InjectionDetected = "InjectionDetected";
    public const string LowConfidence = "LowConfidence";
    public const string DuplicateOrder = "DuplicateOrder";
    public const string ParseError = "ParseError";
    public const string ModelError = "ModelError";

    /// <summary>
    /// The model chose a category with Statement extraction for a suspicious or injected email; it was changed to
    /// Other. The code keeps its historical name so stored rows and evals keep their meaning.
    /// </summary>
    public const string FinancialDowngraded = "FinancialDowngraded";

    /// <summary>The model answered an id that is not an active category; the email was put in Other.</summary>
    public const string UnknownCategory = "UnknownCategory";

    /// <summary>Set by the UserCategories migration on every row classified before categories became user-defined.</summary>
    public const string CategoryReset = "CategoryReset";

    /// <summary>The category a row had before the reset ("CategoryReset:Purchases"), as a hint for the reviewer.</summary>
    public const string CategoryResetPrefix = "CategoryReset:";

    public const string ValidationFailedPrefix = "ValidationFailed:";

    public static string ValidationFailed(string code) => ValidationFailedPrefix + code;
}
