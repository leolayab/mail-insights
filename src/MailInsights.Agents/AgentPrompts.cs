using System.Text;
using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Rules;

namespace MailInsights.Agents;

/// <summary>
/// Builds the user message for each agent. All email content (sender name and address, subject, body) goes inside
/// the &lt;email&gt; envelope with email tags neutralized; only facts computed by our code stay outside it.
/// The <see cref="CleanEmail"/> is already masked by the cleaner; the sender name is masked here.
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
        sb.AppendLine(rules.MatchedRules.Count == 0
            ? "- Matched rules: none."
            : "- Matched rules: " + UntrustedContent.Neutralize(string.Join("; ", rules.MatchedRules)) + ".");
        sb.AppendLine();
        sb.AppendLine("Classify this email:");
        sb.Append(Envelope(email));
        return sb.ToString();
    }

    public static string Extractor(CleanEmail email, EmailCategory category)
    {
        ArgumentNullException.ThrowIfNull(email);
        var what = category == EmailCategory.Purchases ? "purchase" : "statement or account alert";
        return $"Extract the {what} data from this email:\n" + Envelope(email);
    }

    private static string Envelope(CleanEmail email)
    {
        var content = new StringBuilder();
        content.Append("From: ").AppendLine(UntrustedContent.Sanitize(email.From.ToString()));
        content.Append("Subject: ").AppendLine(email.Subject);
        content.AppendLine();
        content.Append(email.Text);
        if (email.WasTruncated)
        {
            content.AppendLine().Append("[truncated]");
        }

        return UntrustedContent.Wrap(email.Id, content.ToString());
    }
}
