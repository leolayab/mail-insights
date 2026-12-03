namespace MailInsights.Core.Rules;

/// <summary>Who a trusted sender is. It says WHO sent an email, never WHAT it is.</summary>
public enum SenderKind
{
    Bank,
    Store,
    Education,
    Other,
}

public sealed record TrustedSender(string Organization, SenderKind Kind);

public sealed record Keyword(string Term, double Weight);

public sealed record CategoryKeywords(IReadOnlyList<Keyword> Subject, IReadOnlyList<Keyword> Body);

/// <summary>
/// Rule data loaded from config/rules.json. Weights and keyword groups are keyed by CATEGORY NAME (case-insensitive)
/// and only apply to an active category with that name; groups for other names are ignored.
/// <see cref="MinEvidence"/> is the total score below which confidence is scaled down,
/// so a little evidence (a trusted domain or a single keyword) never reaches the threshold.
/// </summary>
public sealed record RulesConfig(
    double MinEvidence,
    IReadOnlyDictionary<string, TrustedSender> TrustedSenders,
    IReadOnlyDictionary<SenderKind, IReadOnlyDictionary<string, double>> KindWeights,
    IReadOnlyDictionary<string, CategoryKeywords> Keywords);
