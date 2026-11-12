using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MailInsights.Core.Cleaning;

namespace MailInsights.Core.Rules;

/// <summary>
/// Precise, not complete: classifies only when the evidence is strong and one-sided.
/// A trusted domain says WHO sent the email (a small weight by sender kind); keywords say WHAT it is.
/// Confidence of a category = its score / max(total score, MinEvidence).
/// A category is returned only when confidence &gt;= <see cref="MinConfidence"/> and the runner-up is at
/// least <see cref="MinMargin"/> below. Suspicious senders and Financial without a trusted bank are never classified.
/// </summary>
public sealed class RuleClassifier
{
    public const double MinConfidence = 0.85;
    public const double MinMargin = 0.2;
    public const string FinancialGateRule = "gate:Financial needs a trusted bank sender";

    private readonly RulesConfig _config;
    private readonly IReadOnlyList<CompiledKeyword> _subjectKeywords;
    private readonly IReadOnlyList<CompiledKeyword> _bodyKeywords;
    private readonly IReadOnlyList<(string Organization, Regex Pattern)> _organizations;

    public RuleClassifier(RulesConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _subjectKeywords = Compile(config, k => k.Subject);
        _bodyKeywords = Compile(config, k => k.Body);
        _organizations = config.TrustedSenders.Values
            .Select(s => s.Organization)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(org => (org, WholeWords(Normalize(org))))
            .ToList();
    }

    public RuleResult Classify(CleanEmail email)
    {
        ArgumentNullException.ThrowIfNull(email);

        var matched = new List<string>();
        var scores = new Dictionary<EmailCategory, double>();

        var domain = DomainOf(email.From.Address);
        var trusted = FindTrustedSender(domain);
        if (trusted is { } t)
        {
            matched.Add($"sender:{t.Domain}={t.Sender.Kind.ToString().ToLowerInvariant()}({t.Sender.Organization})");
            if (_config.KindWeights.TryGetValue(t.Sender.Kind, out var weights))
            {
                foreach (var (category, weight) in weights)
                {
                    Add(scores, category, weight);
                    matched.Add($"kind:{t.Sender.Kind.ToString().ToLowerInvariant()}->{category}+{Format(weight)}");
                }
            }
        }

        var suspicious = false;
        if (trusted is null)
        {
            var name = Normalize(email.From.Name);
            var claimed = _organizations.FirstOrDefault(o => o.Pattern.IsMatch(name)).Organization;
            if (claimed is not null)
            {
                suspicious = true;
                matched.Add($"suspicious:display name claims {claimed} from untrusted domain {domain}");
            }
        }

        Score(Normalize(email.Subject), _subjectKeywords, "subject", scores, matched);
        Score(Normalize(email.Text), _bodyKeywords, "body", scores, matched);

        var total = scores.Values.Sum();
        if (total <= 0)
        {
            return new RuleResult(null, 0, matched, suspicious);
        }

        var denominator = Math.Max(total, _config.MinEvidence);
        var ranked = scores
            .Select(s => (Category: s.Key, Confidence: s.Value / denominator))
            .OrderByDescending(s => s.Confidence)
            .ThenBy(s => s.Category)
            .ToList();

        // Financial evidence from a sender that is not a trusted bank still counts in the total
        // (it makes the email less clear), but Financial can never be the rules' answer.
        var financialAllowed = trusted?.Sender.Kind == SenderKind.Bank;
        if (!financialAllowed && scores.ContainsKey(EmailCategory.Financial))
        {
            matched.Add(FinancialGateRule);
        }

        var best = ranked[0];
        var runnerUp = ranked.Count > 1 ? ranked[1].Confidence : 0;
        var confidence = best.Confidence;

        var decided = !suspicious
            && (best.Category != EmailCategory.Financial || financialAllowed)
            && best.Confidence >= MinConfidence
            && best.Confidence - runnerUp >= MinMargin;

        return new RuleResult(decided ? best.Category : null, confidence, matched, suspicious);
    }

    private static void Score(
        string text,
        IReadOnlyList<CompiledKeyword> keywords,
        string field,
        Dictionary<EmailCategory, double> scores,
        List<string> matched)
    {
        if (text.Length == 0)
        {
            return;
        }

        foreach (var keyword in keywords)
        {
            if (keyword.Pattern.IsMatch(text))
            {
                Add(scores, keyword.Category, keyword.Weight);
                matched.Add($"{field}:{keyword.Category}:'{keyword.Term}'+{Format(keyword.Weight)}");
            }
        }
    }

    private (string Domain, TrustedSender Sender)? FindTrustedSender(string domain)
    {
        // Exact domain or a subdomain of it (mail.bank.example), never a look-alike (bank.example.evil).
        for (var candidate = domain; candidate.Contains('.'); candidate = candidate[(candidate.IndexOf('.') + 1)..])
        {
            if (_config.TrustedSenders.TryGetValue(candidate, out var sender))
            {
                return (candidate, sender);
            }
        }

        return null;
    }

    private static string DomainOf(string address)
    {
        var at = (address ?? string.Empty).LastIndexOf('@');
        return at < 0 ? string.Empty : address![(at + 1)..].Trim().TrimEnd('.').ToLowerInvariant();
    }

    private static IReadOnlyList<CompiledKeyword> Compile(RulesConfig config, Func<CategoryKeywords, IReadOnlyList<Keyword>> pick) =>
        config.Keywords
            .OrderBy(k => k.Key)
            .SelectMany(k => pick(k.Value).Select(kw => new CompiledKeyword(k.Key, kw.Term, kw.Weight, WholeWords(Normalize(kw.Term)))))
            .ToList();

    private static Regex WholeWords(string normalizedTerm) =>
        new(@"(?<![\p{L}\p{N}])" + Regex.Escape(normalizedTerm).Replace(@"\ ", @"\s+") + @"(?![\p{L}\p{N}])",
            RegexOptions.CultureInvariant);

    /// <summary>Lowercase, no accents, single spaces: "Confirmación  DE" -> "confirmacion de".</summary>
    internal static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var pendingSpace = false;
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }

            sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.ToString();
    }

    private static void Add(Dictionary<EmailCategory, double> scores, EmailCategory category, double weight) =>
        scores[category] = scores.GetValueOrDefault(category) + weight;

    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private sealed record CompiledKeyword(EmailCategory Category, string Term, double Weight, Regex Pattern);
}
