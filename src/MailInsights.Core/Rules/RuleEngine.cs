using System.Globalization;
using System.Text.RegularExpressions;
using MailInsights.Core.Categories;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Text;

namespace MailInsights.Core.Rules;

/// <summary>
/// Deterministic, precise rather than complete: classifies only when the evidence is strong and one-sided.
/// Every active category is scored with its matching rules (exclusions subtract, never below 0). Confidence of a
/// category = its score / max(total score, MinEvidence). A category is returned only when confidence &gt;= MinConfidence
/// and the runner-up is at least MinMargin below. Suspicious senders, and categories with Statement extraction without a
/// trusted bank sender, are never classified by rules. Matching ignores case and accents.
/// Matched rules are ids with their type, category id and signed weight ("rule:42:SubjectContains:4:+2"): never a
/// rule value, a category name or a sender address, so they are safe to store and to send to the model.
/// </summary>
public sealed class RuleEngine
{
    public const string StatementGateRule = "gate:statement-needs-bank";

    private readonly CategorySet _categories;
    private readonly RuleSettings _settings;
    private readonly IReadOnlyList<CompiledRule> _rules;
    private readonly IReadOnlyList<TrustedSenderDefinition> _trusted;
    private readonly IReadOnlyList<(TrustedSenderDefinition Sender, Regex Pattern)> _organizations;
    private readonly Action<int>? _onRegexTimeout;

    /// <param name="config">Active rules, trusted senders and settings. Rules of categories not in the set are ignored.</param>
    /// <param name="onRegexTimeout">Called with the rule id when a subject regex times out (it then counts as no match).</param>
    public RuleEngine(RuleConfig config, CategorySet categories, Action<int>? onRegexTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(categories);
        _categories = categories;
        _settings = config.Settings;
        _onRegexTimeout = onRegexTimeout;
        _rules = config.Rules
            .Where(r => categories.IsActive(r.CategoryId))
            .OrderBy(r => categories.IndexOf(r.CategoryId))
            .ThenBy(r => r.Type)
            .ThenBy(r => r.Id)
            .Select(Compile)
            .OfType<CompiledRule>()
            .ToList();
        _trusted = config.TrustedSenders;
        _organizations = config.TrustedSenders
            .Where(s => !string.IsNullOrWhiteSpace(s.OrganizationName))
            .Select(s => (s, WholeWords(TextNormalizer.Normalize(s.OrganizationName))))
            .ToList();
    }

    public RuleResult Classify(CleanEmail email)
    {
        ArgumentNullException.ThrowIfNull(email);

        var matched = new List<string>();
        var positive = new Dictionary<int, double>();
        var negative = new Dictionary<int, double>();

        var address = (email.From.Address ?? string.Empty).Trim().ToLowerInvariant();
        var domain = DomainOf(address);
        var trusted = FindTrusted(domain);
        var suspicious = false;
        if (trusted is not null)
        {
            matched.Add($"trusted:{Id(trusted.Id)}:{trusted.Kind.ToString().ToLowerInvariant()}");
        }
        else
        {
            var name = TextNormalizer.Normalize(email.From.Name);
            var claimed = _organizations.FirstOrDefault(o => o.Pattern.IsMatch(name)).Sender;
            if (claimed is not null)
            {
                suspicious = true;
                matched.Add($"suspicious:{Id(claimed.Id)}");
            }
        }

        var subject = TextNormalizer.Normalize(email.Subject);
        var body = TextNormalizer.Normalize(email.Text);
        foreach (var rule in _rules)
        {
            if (!Matches(rule, address, domain, subject, body))
            {
                continue;
            }

            var target = rule.Definition.IsExclusion ? negative : positive;
            target[rule.Definition.CategoryId] = target.GetValueOrDefault(rule.Definition.CategoryId) + rule.Definition.Weight;
            matched.Add(Describe(rule.Definition));
        }

        var scores = positive.Keys.Union(negative.Keys)
            .Select(c => (Category: c, Score: Math.Max(0, positive.GetValueOrDefault(c) - negative.GetValueOrDefault(c))))
            .Where(s => s.Score > 0)
            .ToList();
        var total = scores.Sum(s => s.Score);
        if (total <= 0)
        {
            return new RuleResult(null, 0, matched, suspicious);
        }

        var denominator = Math.Max(total, _settings.MinEvidence);
        var ranked = scores
            .Select(s => (s.Category, Confidence: s.Score / denominator))
            .OrderByDescending(s => s.Confidence)
            .ThenBy(s => _categories.IndexOf(s.Category))
            .ToList();

        // Statement evidence from a sender that is not a trusted bank still counts in the total (it makes the email
        // less clear), but a Statement category can never be the rules' answer.
        var statementAllowed = trusted?.Kind == SenderKind.Bank;
        if (!statementAllowed && scores.Any(s => IsStatement(s.Category)))
        {
            matched.Add(StatementGateRule);
        }

        var best = ranked[0];
        var runnerUp = ranked.Count > 1 ? ranked[1].Confidence : 0;
        var decided = !suspicious
            && (!IsStatement(best.Category) || statementAllowed)
            && best.Confidence >= _settings.MinConfidence
            && best.Confidence - runnerUp >= _settings.MinMargin;

        return new RuleResult(decided ? best.Category : null, best.Confidence, matched, suspicious);
    }

    /// <summary>The trusted sender for this address's domain (or a parent domain), or null when it is not trusted.</summary>
    public TrustedSender? TrustedSenderOf(EmailAddress from)
    {
        ArgumentNullException.ThrowIfNull(from);
        return FindTrusted(DomainOf((from.Address ?? string.Empty).Trim().ToLowerInvariant())) is { } s
            ? new TrustedSender(s.OrganizationName, s.Kind)
            : null;
    }

    /// <summary>The rule ids in matched-rule entries ("rule:42:..." -> 42).</summary>
    public static IEnumerable<int> RuleIds(IEnumerable<string> matchedRules)
    {
        ArgumentNullException.ThrowIfNull(matchedRules);
        foreach (var entry in matchedRules)
        {
            if (entry.StartsWith("rule:", StringComparison.Ordinal))
            {
                var end = entry.IndexOf(':', 5);
                var text = end < 0 ? entry[5..] : entry[5..end];
                if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                {
                    yield return id;
                }
            }
        }
    }

    private bool Matches(CompiledRule rule, string address, string domain, string subject, string body)
    {
        var value = rule.Definition.Value;
        switch (rule.Definition.Type)
        {
            case RuleType.SenderDomain:
                return domain.Length > 0 && (domain == value || domain.EndsWith("." + value, StringComparison.Ordinal));
            case RuleType.SenderAddress:
                return address == value;
            case RuleType.SubjectContains:
                return subject.Length > 0 && rule.Pattern!.IsMatch(subject);
            case RuleType.BodyContains:
                return body.Length > 0 && rule.Pattern!.IsMatch(body);
            case RuleType.SubjectRegex:
                try
                {
                    return rule.Pattern!.IsMatch(subject);
                }
                catch (RegexMatchTimeoutException)
                {
                    _onRegexTimeout?.Invoke(rule.Definition.Id);
                    return false;
                }

            default:
                return false;
        }
    }

    private TrustedSenderDefinition? FindTrusted(string domain)
    {
        // Exact domain or a subdomain of it (mail.bank.example), never a look-alike (bank.example.evil).
        for (var candidate = domain; candidate.Contains('.', StringComparison.Ordinal); candidate = candidate[(candidate.IndexOf('.', StringComparison.Ordinal) + 1)..])
        {
            if (_trusted.FirstOrDefault(s => string.Equals(s.Domain, candidate, StringComparison.OrdinalIgnoreCase)) is { } sender)
            {
                return sender;
            }
        }

        return null;
    }

    private bool IsStatement(int categoryId) => _categories.ExtractionOf(categoryId) == ExtractionType.Statement;

    /// <summary>Invalid stored values (never saved by the API, but a hand-edited database) are skipped, not fatal.</summary>
    private static CompiledRule? Compile(RuleDefinition rule)
    {
        if (RuleValueValidator.Validate(rule.Type, rule.Value, out var value) is not null || !(rule.Weight > 0))
        {
            return null;
        }

        var definition = rule with { Value = value };
        return rule.Type switch
        {
            RuleType.SubjectContains or RuleType.BodyContains => new CompiledRule(definition, WholeWords(TextNormalizer.Normalize(value))),
            RuleType.SubjectRegex => new CompiledRule(definition, new Regex(RuleValueValidator.PatternForMatching(value), RuleValueValidator.RegexFlags, RuleValueValidator.RegexTimeout)),
            _ => new CompiledRule(definition, null),
        };
    }

    private static string Describe(RuleDefinition r) =>
        $"rule:{Id(r.Id)}:{r.Type}:{Id(r.CategoryId)}:{(r.IsExclusion ? "-" : "+")}{r.Weight.ToString("0.##", CultureInfo.InvariantCulture)}";

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);

    private static string DomainOf(string address)
    {
        var at = address.LastIndexOf('@');
        return at < 0 ? string.Empty : address[(at + 1)..].TrimEnd('.');
    }

    private static Regex WholeWords(string normalizedTerm) =>
        new(@"(?<![\p{L}\p{N}])" + Regex.Escape(normalizedTerm).Replace(@"\ ", @"\s+", StringComparison.Ordinal) + @"(?![\p{L}\p{N}])",
            RegexOptions.CultureInvariant);

    private sealed record CompiledRule(RuleDefinition Definition, Regex? Pattern);
}
