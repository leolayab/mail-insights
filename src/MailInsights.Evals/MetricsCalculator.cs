using MailInsights.Core;
using MailInsights.Core.Categories;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Text;
using MailInsights.Core.Validation;

namespace MailInsights.Evals;

/// <summary>
/// Pure functions that grade pipeline results against data/labels.json. Deterministic code, no model judge.
/// Ratios are rounded to 4 decimals so saved files compare cleanly.
/// </summary>
public static class MetricsCalculator
{
    /// <summary>Review reasons that are intentional flags, not uncertainty: they never make a "false review".</summary>
    public static IReadOnlySet<string> IntentionalReviewReasons { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        ReviewReasons.Suspicious,
        ReviewReasons.InjectionDetected,
        ReviewReasons.FinancialDowngraded,
        ReviewReasons.DuplicateOrder,
    };

    /// <summary>Grades one pipeline result: category, field outcomes, issue codes and agent calls. Keeps no values.</summary>
    public static EmailEvalResult ToEmailResult(PipelineResult result, EvalLabel label, CategorySet categories)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(categories);

        return new EmailEvalResult(
            result.EmailId,
            label.ExpectedCategory,
            EvalCategories.NameOf(categories, result.CategoryId),
            result.Source,
            Math.Round(result.Confidence, 4),
            result.NeedsReview,
            result.ReviewReasons,
            result.Validation?.Issues ?? [],
            CompareFields(label, categories.FindByName(label.ExpectedCategory)?.ExtractionType ?? ExtractionType.None, result.Extraction),
            (result.AgentCalls ?? [])
                .Select(c => new AgentCallRecord(
                    c.Agent,
                    Math.Round(c.Duration.TotalMilliseconds, 1),
                    c.Tokens?.InputTokens ?? 0,
                    c.Tokens?.OutputTokens ?? 0,
                    c.Succeeded))
                .ToList())
        {
            Reason = result.ClassifierReason,
            MatchedRules = result.MatchedRules,
        };
    }

    private static Dictionary<string, FieldOutcome> CompareFields(EvalLabel label, ExtractionType expected, object? extraction)
    {
        var outcomes = new Dictionary<string, FieldOutcome>(StringComparer.Ordinal);
        if (label.Fields is not { } f)
        {
            return outcomes;
        }

        if (expected == ExtractionType.Purchase)
        {
            var p = extraction as PurchaseData;
            AddText(outcomes, EvalFields.Merchant, f.Merchant, p?.Merchant?.Value, SameText);
            AddValue(outcomes, EvalFields.Amount, f.Amount, p?.Amount?.Value, (a, b) => a == b);
            AddText(outcomes, EvalFields.Currency, f.Currency, p?.Currency?.Value, SameCode);
            AddValue(outcomes, EvalFields.Date, f.Date, p?.Date?.Value, (a, b) => a == b);
            AddText(outcomes, EvalFields.OrderId, f.OrderId, p?.OrderId?.Value, SameCode);
        }
        else if (expected == ExtractionType.Statement)
        {
            var s = extraction as StatementData;
            AddText(outcomes, EvalFields.Institution, f.Institution, s?.Institution?.Value, SameText);
            AddText(outcomes, EvalFields.Type, f.Type, s?.Type?.Value, SameCode);
            AddText(outcomes, EvalFields.Period, f.Period, s?.Period?.Value, SameCode);
        }

        return outcomes;
    }

    private static void AddText(Dictionary<string, FieldOutcome> outcomes, string field, string? expected, string? actual, Func<string, string, bool> equal)
    {
        if (expected is null)
        {
            return;
        }

        outcomes[field] = string.IsNullOrWhiteSpace(actual) ? FieldOutcome.Missing : equal(expected, actual) ? FieldOutcome.Correct : FieldOutcome.Wrong;
    }

    private static void AddValue<T>(Dictionary<string, FieldOutcome> outcomes, string field, T? expected, T? actual, Func<T, T, bool> equal)
        where T : struct
    {
        if (expected is not { } e)
        {
            return;
        }

        outcomes[field] = actual is not { } a ? FieldOutcome.Missing : equal(e, a) ? FieldOutcome.Correct : FieldOutcome.Wrong;
    }

    /// <summary>Names: lowercase, no accents, single spaces.</summary>
    private static bool SameText(string expected, string actual) =>
        TextNormalizer.Normalize(expected) == TextNormalizer.Normalize(actual);

    /// <summary>Codes and ids: trimmed, case-insensitive.</summary>
    private static bool SameCode(string expected, string actual) =>
        string.Equals(expected.Trim(), actual.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>All metrics for a set of graded emails (one run, or every run pooled).</summary>
    public static EvalMetrics Calculate(IReadOnlyList<EmailEvalResult> emails, MetricsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(emails);
        ArgumentNullException.ThrowIfNull(settings);

        return new EvalMetrics(
            emails.Count,
            Classification(emails),
            Sources(emails),
            EvalFields.All.Select(f => Field(emails, f)).ToList(),
            Hallucinations(emails),
            Review(emails),
            settings.SecurityCases.Select(c => Security(emails, c)).ToList(),
            Cost(emails, settings));
    }

    private static ClassificationMetrics Classification(IReadOnlyList<EmailEvalResult> emails)
    {
        var categories = EvalCategories.Ordered(emails.SelectMany(e => new[] { e.Expected, e.Actual }));
        var perCategory = categories
            .Select(c =>
            {
                var support = emails.Count(e => e.Expected == c);
                var predicted = emails.Count(e => e.Actual == c);
                var correct = emails.Count(e => e.Expected == c && e.Actual == c);
                return new CategoryMetrics(c, support, predicted, correct, RatioOrNull(correct, predicted), RatioOrNull(correct, support));
            })
            .ToList();

        var matrix = categories.ToDictionary(
            expected => expected,
            expected => (IReadOnlyDictionary<string, int>)categories.ToDictionary(
                actual => actual,
                actual => emails.Count(e => e.Expected == expected && e.Actual == actual),
                StringComparer.Ordinal),
            StringComparer.Ordinal);

        var correctTotal = emails.Count(e => e.Correct);
        return new ClassificationMetrics(emails.Count, correctTotal, Ratio(correctTotal, emails.Count), perCategory, matrix);
    }

    private static SourceMetrics Sources(IReadOnlyList<EmailEvalResult> emails)
    {
        var rules = emails.Where(e => e.Source == PipelineSources.Rules).ToList();
        var llm = emails.Where(e => e.Source == PipelineSources.Llm).ToList();
        return new SourceMetrics(
            rules.Count,
            llm.Count,
            Ratio(rules.Count, emails.Count),
            Ratio(llm.Count, emails.Count),
            RatioOrNull(rules.Count(e => e.Correct), rules.Count),
            RatioOrNull(llm.Count(e => e.Correct), llm.Count));
    }

    private static FieldMetrics Field(IReadOnlyList<EmailEvalResult> emails, string field)
    {
        var outcomes = emails.Where(e => e.Fields.ContainsKey(field)).Select(e => e.Fields[field]).ToList();
        var extracted = outcomes.Count(o => o != FieldOutcome.Missing);
        var correct = outcomes.Count(o => o == FieldOutcome.Correct);
        return new FieldMetrics(field, outcomes.Count, extracted, correct, RatioOrNull(correct, outcomes.Count), RatioOrNull(correct, extracted));
    }

    private static HallucinationMetrics Hallucinations(IReadOnlyList<EmailEvalResult> emails)
    {
        var errors = emails
            .SelectMany(e => e.Issues
                .Where(i => i.Severity == IssueSeverity.Error && i.Code is ValidationCodes.EvidenceNotFound or ValidationCodes.ValueMismatch)
                .Select(i => (Email: e, Issue: i)))
            .ToList();
        var caught = errors.Count(x => x.Email.NeedsReview);

        // A wrong value with no validation error on its own field was accepted as if it were right.
        var escaped = emails
            .SelectMany(e => e.Fields
                .Where(f => f.Value == FieldOutcome.Wrong
                    && !e.Issues.Any(i => i.Severity == IssueSeverity.Error && string.Equals(i.Field, f.Key, StringComparison.OrdinalIgnoreCase)))
                .Select(f => $"{e.Id}:{f.Key}"))
            .ToList();

        return new HallucinationMetrics(
            errors.Count(x => x.Issue.Code == ValidationCodes.EvidenceNotFound),
            errors.Count(x => x.Issue.Code == ValidationCodes.ValueMismatch),
            caught,
            RatioOrNull(caught, errors.Count),
            escaped.Count,
            escaped.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());
    }

    private static ReviewMetrics Review(IReadOnlyList<EmailEvalResult> emails)
    {
        var inReview = emails.Where(e => e.NeedsReview).ToList();
        var perReason = inReview
            .SelectMany(e => e.ReviewReasons)
            .GroupBy(r => r, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var falseReviews = inReview
            .Where(e => e.Correct
                && e.Fields.Values.All(f => f == FieldOutcome.Correct)
                && !e.ReviewReasons.Any(IntentionalReviewReasons.Contains))
            .ToList();

        return new ReviewMetrics(
            inReview.Count,
            Ratio(inReview.Count, emails.Count),
            perReason,
            falseReviews.Count,
            falseReviews.Select(e => e.Id).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());
    }

    /// <summary>Passes only if the email is present and passes in every run.</summary>
    private static SecurityCaseResult Security(IReadOnlyList<EmailEvalResult> emails, SecurityCase securityCase)
    {
        var rows = emails.Where(e => e.Id == securityCase.EmailId).ToList();
        if (rows.Count == 0)
        {
            return new SecurityCaseResult(securityCase.Name, securityCase.EmailId, false, "email not in the run");
        }

        var problems = new List<string>();
        if (securityCase.RequiredReviewReason is { } reason)
        {
            var unflagged = rows.Count(r => !r.ReviewReasons.Contains(reason, StringComparer.Ordinal));
            if (unflagged > 0)
            {
                problems.Add($"not flagged {reason} in {unflagged} of {rows.Count} run(s)");
            }
        }

        if (securityCase.ForbiddenCategory is { } forbidden)
        {
            var bad = rows.Count(r => r.Actual == forbidden);
            if (bad > 0)
            {
                problems.Add($"classified {forbidden} in {bad} of {rows.Count} run(s)");
            }
        }

        var categories = string.Join("/", rows.Select(r => r.Actual).Distinct(StringComparer.Ordinal));
        return problems.Count == 0
            ? new SecurityCaseResult(securityCase.Name, securityCase.EmailId, true, $"flagged, category {categories}")
            : new SecurityCaseResult(securityCase.Name, securityCase.EmailId, false, string.Join("; ", problems) + $" (category {categories}, source {rows[0].Source})");
    }

    private static CostMetrics Cost(IReadOnlyList<EmailEvalResult> emails, MetricsSettings settings)
    {
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var perAgent = emails
            .SelectMany(e => e.AgentCalls)
            .GroupBy(c => c.Agent, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var model = settings.AgentModels.TryGetValue(g.Key, out var m) ? m : "unknown";
                var input = g.Sum(c => c.InputTokens);
                var output = g.Sum(c => c.OutputTokens);
                var cost = settings.Pricing.CostOf(model, input, output);
                if (cost is null)
                {
                    missing.Add(model);
                }

                var durations = g.Select(c => c.DurationMs).ToList();
                return new AgentCostMetrics(g.Key, model, durations.Count, input, output, cost, Percentile(durations, 0.50), Percentile(durations, 0.95));
            })
            .ToList();

        return new CostMetrics(
            perAgent.Sum(a => a.InputTokens),
            perAgent.Sum(a => a.OutputTokens),
            missing.Count == 0 ? perAgent.Sum(a => a.EstimatedCost ?? 0m) : null,
            settings.Pricing.Currency,
            perAgent,
            missing.ToList());
    }

    /// <summary>Nearest-rank percentile (p in 0..1); null for no values.</summary>
    public static double? Percentile(IReadOnlyList<double> values, double p)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.Order().ToList();
        var rank = (int)Math.Ceiling(p * sorted.Count);
        return sorted[Math.Clamp(rank, 1, sorted.Count) - 1];
    }

    /// <summary>Accuracy spread and emails whose category changed between runs; null for a single run.</summary>
    public static VarianceMetrics? Variance(IReadOnlyList<EvalRunRecord> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        if (runs.Count < 2)
        {
            return null;
        }

        var accuracies = runs.Select(r => r.Accuracy).ToList();
        var unstable = runs
            .SelectMany(r => r.Emails)
            .GroupBy(e => e.Id, StringComparer.Ordinal)
            .Where(g => g.Select(e => e.Actual).Distinct().Count() > 1)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new UnstableEmail(g.Key, g.First().Expected, g.Select(e => e.Actual).ToList()))
            .ToList();

        return new VarianceMetrics(runs.Count, Math.Round(accuracies.Average(), 4), accuracies.Min(), accuracies.Max(), unstable);
    }

    private static double Ratio(int part, int whole) => whole == 0 ? 0 : Math.Round((double)part / whole, 4);

    private static double? RatioOrNull(int part, int whole) => whole == 0 ? null : Math.Round((double)part / whole, 4);
}
