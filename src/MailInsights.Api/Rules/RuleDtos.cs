using MailInsights.Core.Rules;

namespace MailInsights.Api.Rules;

/// <summary>A rule of one category. Times are UTC.</summary>
public sealed record RuleDto(
    int Id,
    int CategoryId,
    RuleType Type,
    string Value,
    double Weight,
    bool IsExclusion,
    bool IsActive,
    string? Note,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Create (type, value and weight required) or update (omitted fields keep their value) a rule.</summary>
public sealed record RuleRequest(RuleType? Type, string? Value, double? Weight, bool? IsExclusion, bool? IsActive, string? Note);

public sealed record TrustedSenderDto(int Id, string Domain, string OrganizationName, SenderKind Kind);

/// <summary>Create (all required) or update (omitted fields keep their value) a trusted sender.</summary>
public sealed record TrustedSenderRequest(string? Domain, string? OrganizationName, SenderKind? Kind);

/// <summary>When the rules may decide without the model.</summary>
public sealed record ClassificationSettingsDto(double MinConfidence, double MinMargin, double MinEvidence);

/// <summary>Per rule: matches in classifications of the last 30 days (by ClassifiedAt).</summary>
public sealed record RuleFiredCount(int RuleId, int CategoryId, int Count);

/// <summary>Per category: who decided its emails in the last 30 days.</summary>
public sealed record CategoryDecisionShare(int CategoryId, int Emails, int ByRules, int ByLlm, double ByRulesPercent, double ByLlmPercent);

public sealed record RuleStatsDto(DateTimeOffset Since, IReadOnlyList<RuleFiredCount> Rules, IReadOnlyList<CategoryDecisionShare> Categories);

/// <summary>"Always classify sender {Domain} as category {CategoryId}?" Created only when the person accepts it.</summary>
public sealed record RuleSuggestionDto(int CategoryId, RuleType Type, string Value, double Weight);

/// <summary>One email of the latest run, re-read and re-scored by the current rules (no model, nothing saved).</summary>
/// <param name="Changed">The rules now decide differently than last time (another category, or rules now decide or no longer do).</param>
public sealed record RulePreviewItem(
    string EmailId,
    DateTimeOffset ReceivedAt,
    string FromAddress,
    string Subject,
    int? RulesCategoryId,
    double Confidence,
    IReadOnlyList<int> MatchedRuleIds,
    bool Suspicious,
    int PreviousCategoryId,
    string PreviousSource,
    bool Changed);

/// <param name="Skipped">Emails that could not be read again (mailbox not ready, connection expired, email gone).</param>
public sealed record RulePreviewDto(Guid? RunId, int Requested, int Skipped, IReadOnlyList<RulePreviewItem> Items);
