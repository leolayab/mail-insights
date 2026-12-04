using System.Text;
using MailInsights.Core;
using MailInsights.Core.Categories;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Rules;

namespace MailInsights.Agents;

/// <summary>
/// Builds the user message for each agent. All email content (sender name and address, subject, body) goes inside
/// the &lt;email&gt; envelope with email tags neutralized; only facts computed by our code stay outside it.
/// Every part goes through <see cref="ModelFacingEmail"/> (masked twice, shared with the evidence validator).
/// </summary>
public static class AgentPrompts
{
    public static string Classifier(CleanEmail email, RuleResult rules, TrustedSender? sender)
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(rules);

        var sb = new StringBuilder();
        sb.AppendLine("System context (computed by MailInsights, trusted):");
        sb.AppendLine(sender is null
            ? "- Sender domain: not in the trusted senders list."
            : $"- Sender domain: trusted, organization \"{UntrustedContent.Neutralize(sender.Organization)}\", kind {sender.Kind.ToString().ToLowerInvariant()}.");
        sb.AppendLine(rules.Suspicious
            ? "- Suspicious: YES. The display name claims a trusted organization but the domain is not theirs (possible spoofing)."
            : "- Suspicious: no.");
        var trustedRules = TrustedRuleDescriptions(rules.MatchedRules);
        sb.AppendLine(trustedRules.Count == 0
            ? "- Matched rules: none."
            : "- Matched rules: " + UntrustedContent.Neutralize(string.Join("; ", trustedRules)) + ".");
        sb.AppendLine();
        sb.AppendLine("Classify this email:");
        sb.Append(Envelope(email));
        return sb.ToString();
    }

    public static string Extractor(CleanEmail email, ExtractionType extraction)
    {
        ArgumentNullException.ThrowIfNull(email);
        if (extraction == ExtractionType.None)
        {
            throw new ArgumentOutOfRangeException(nameof(extraction), "No extractor for a category without extraction.");
        }

        var what = extraction == ExtractionType.Purchase ? "purchase" : "statement or account alert";
        return $"Extract the {what} data from this email:\n" + Envelope(email);
    }

    /// <summary>The fixed text that replaces the suspicious-sender rule, whose raw form embeds the sender domain.</summary>
    public const string SuspiciousRuleDescription = "suspicious: display name claims a trusted organization from an untrusted domain";

    // Entries made only of ids, rule types, sender kinds and weights (never a rule value or sender-controlled text).
    private static readonly string[] TrustedRulePrefixes = ["trusted:", "rule:", "gate:"];

    /// <summary>
    /// Matched rules that may appear in the trusted context. The suspicious rule (the display name claims a trusted
    /// organization) becomes a fixed sentence; anything with an unknown shape (for example rules saved before rules
    /// became ids, which held keyword values) is dropped.
    /// Sender-controlled text only ever appears inside the &lt;email&gt; envelope.
    /// </summary>
    public static IReadOnlyList<string> TrustedRuleDescriptions(IEnumerable<string> matchedRules)
    {
        ArgumentNullException.ThrowIfNull(matchedRules);
        var result = new List<string>();
        foreach (var rule in matchedRules)
        {
            if (rule.StartsWith("suspicious:", StringComparison.Ordinal))
            {
                if (!result.Contains(SuspiciousRuleDescription))
                {
                    result.Add(SuspiciousRuleDescription);
                }
            }
            else if (TrustedRulePrefixes.Any(p => rule.StartsWith(p, StringComparison.Ordinal)) && !rule.Any(char.IsControl))
            {
                result.Add(rule);
            }
        }

        return result;
    }

    private static string Envelope(CleanEmail email)
    {
        var content = new StringBuilder();
        content.AppendLine(ModelFacingEmail.From(email));
        content.AppendLine(ModelFacingEmail.Subject(email));
        content.AppendLine();
        content.Append(ModelFacingEmail.Body(email));
        if (email.WasTruncated)
        {
            content.AppendLine().Append("[truncated]");
        }

        return UntrustedContent.Wrap(email.Id, content.ToString());
    }
}
