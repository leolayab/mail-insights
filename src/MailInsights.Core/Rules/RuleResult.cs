namespace MailInsights.Core.Rules;

/// <summary>
/// Outcome of the deterministic rules. <see cref="Category"/> is null when the rules are unsure
/// (the email then goes to the classifier agent). <see cref="MatchedRules"/> lists every rule that fired.
/// </summary>
public sealed record RuleResult(
    EmailCategory? Category,
    double Confidence,
    IReadOnlyList<string> MatchedRules,
    bool Suspicious);
