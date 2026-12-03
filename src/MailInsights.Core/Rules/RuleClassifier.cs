using System.Globalization;
using System.Text.RegularExpressions;
using MailInsights.Core.Categories;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Text;

namespace MailInsights.Core.Rules;

/// <summary>
/// Precise, not complete: classifies only when the evidence is strong and one-sided.
/// A trusted domain says WHO sent the email (a small weight by sender kind); keywords say WHAT it is.
/// Confidence of a category = its score / max(total score, MinEvidence).
/// A category is returned only when confidence &gt;= <see cref="MinConfidence"/> and the runner-up is at
/// least <see cref="MinMargin"/> below. Suspicious senders, and categories with Statement extraction without a trusted
/// bank sender, are never classified. Weights and keywords apply to the ACTIVE category with the same name; matched
/// rules name categories by id, never by name.
/// </summary>
public sealed class RuleClassifier
{
    public const double MinConfidence = 0.85;
    public const double MinMargin = 0.2;
    public const string StatementGateRule = "gate:Statement categories need a trusted bank sender";

    private readonly RulesConfig _config;
    private readonly CategorySet _categories;
    private readonly IReadOnlyDictionary<SenderKind, IReadOnlyList<(int CategoryId, double Weight)>> _kindWeights;
    private readonly IReadOnlyList<CompiledKeyword> _subjectKeywords;
    private readonly IReadOnlyList<CompiledKeyword> _bodyKeywords;
    private readonly IReadOnlyList<(string Organization, Regex Pattern)> _organizations;

    public RuleClassifier(RulesConfig config, CategorySet categories)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(categories);
        _config = config;
        _categories = categories;
        _kindWeights = config.KindWeights.ToDictionary(
            k => k.Key,
            k => (IReadOnlyList<(int, double)>)k.Value
                .Select(w => (Category: categories.FindByName(w.Key), Weight: w.Value))
                .Where(w => w.Category is not null)
                .Select(w => (w.Category!.Id, w.Weight))
                .OrderBy(w => categories.IndexOf(w.Item1))
                .ToList());
        _subjectKeywords = Compile(config, categories, k => k.Subject);
        _bodyKeywords = Compile(config, categories, k => k.Body);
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
        var scores = new Dictionary<int, double>();

        var domain = DomainOf(email.From.Address);
        var trusted = FindTrustedSender(domain);
        if (trusted is { } t)
        {
            matched.Add($"sender:{t.Domain}={t.Sender.Kind.ToString().ToLowerInvariant()}({t.Sender.Organization})");
            if (_kindWeights.TryGetValue(t.Sender.Kind, out var weights))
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
            .ThenBy(s => _categories.IndexOf(s.Category))
            .ToList();

        // Statement evidence from a sender that is not a trusted bank still counts in the total
        // (it makes the email less clear), but a Statement category can never be the rules' answer.
        var statementAllowed = trusted?.Sender.Kind == SenderKind.Bank;
        if (!statementAllowed && scores.Keys.Any(IsStatement))
        {
            matched.Add(StatementGateRule);
        }

        var best = ranked[0];
        var runnerUp = ranked.Count > 1 ? ranked[1].Confidence : 0;
        var confidence = best.Confidence;

        var decided = !suspicious
            && (!IsStatement(best.Category) || statementAllowed)
            && best.Confidence >= MinConfidence
            && best.Confidence - runnerUp >= MinMargin;

        return new RuleResult(decided ? best.Category : null, confidence, matched, suspicious);
    }

    private bool IsStatement(int categoryId) => _categories.ExtractionOf(categoryId) == ExtractionType.Statement;

    private static void Score(
        string text,
        IReadOnlyList<CompiledKeyword> keywords,
        string field,
        Dictionary<int, double> scores,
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

    /// <summary>The trusted sender for this address's domain (or a parent domain), or null when it is not trusted.</summary>
    public TrustedSender? TrustedSenderOf(EmailAddress from)
    {
        ArgumentNullException.ThrowIfNull(from);
        return FindTrustedSender(DomainOf(from.Address))?.Sender;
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

    private static IReadOnlyList<CompiledKeyword> Compile(
        RulesConfig config,
        CategorySet categories,
        Func<CategoryKeywords, IReadOnlyList<Keyword>> pick) =>
        config.Keywords
            .Select(k => (Category: categories.FindByName(k.Key), Lists: k.Value))
            .Where(k => k.Category is not null)
            .OrderBy(k => categories.IndexOf(k.Category!.Id))
            .SelectMany(k => pick(k.Lists).Select(kw => new CompiledKeyword(k.Category!.Id, kw.Term, kw.Weight, WholeWords(Normalize(kw.Term)))))
            .ToList();

    private static Regex WholeWords(string normalizedTerm) =>
        new(@"(?<![\p{L}\p{N}])" + Regex.Escape(normalizedTerm).Replace(@"\ ", @"\s+") + @"(?![\p{L}\p{N}])",
            RegexOptions.CultureInvariant);

    internal static string Normalize(string? text) => TextNormalizer.Normalize(text);

    private static void Add(Dictionary<int, double> scores, int category, double weight) =>
        scores[category] = scores.GetValueOrDefault(category) + weight;

    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private sealed record CompiledKeyword(int Category, string Term, double Weight, Regex Pattern);
}
