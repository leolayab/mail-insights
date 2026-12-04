using MailInsights.Agents;
using System.Globalization;
using MailInsights.Core;
using MailInsights.Core.Pipeline;

namespace MailInsights.Evals;

/// <summary>
/// The readable summary of one eval run: evals/report-latest.md and the console output. Ids, categories, numbers and
/// codes, plus the classifier's one-line reason for misclassified emails (masked, never email text or evidence).
/// </summary>
public static class EvalReport
{
    private const int MaxReasonLength = 200;
    private static readonly CultureInfo C = CultureInfo.InvariantCulture;

    public static string Markdown(EvalResultsFile file, string resultsFileName)
    {
        ArgumentNullException.ThrowIfNull(file);
        var m = file.Metrics;
        var w = new StringWriter(C);

        w.WriteLine("# MailInsights evaluation report");
        w.WriteLine();
        w.WriteLine($"Generated from `{resultsFileName}`. Grading is deterministic code against `data/labels.json`; no model judges the results.");
        w.WriteLine();

        Run(w, file.Metadata, m.Emails);
        Gate(w, file.Gate);
        Classification(w, m.Classification);
        Sources(w, m.Sources);
        Extraction(w, m.Extraction);
        Hallucinations(w, m.Hallucinations);
        Review(w, m.Review);
        Security(w, m.Security);
        Cost(w, m.Cost);
        if (file.Variance is { } v)
        {
            Variance(w, v);
        }

        Misclassified(w, file.Runs);
        return w.ToString();
    }

    private static void Run(StringWriter w, RunMetadata md, int emails)
    {
        w.WriteLine("## Run");
        w.WriteLine();
        var commit = md.GitCommit + (md.GitDirty == true ? " (uncommitted changes)" : string.Empty);
        var rows = new List<string[]>
        {
            new[] { "Started", md.StartedAt.ToString("yyyy-MM-dd HH:mm zzz", C) },
            new[] { "Commit", commit },
            new[] { "Provider", md.Provider },
            new[] { "Classifier model", md.ClassifierModel },
            new[] { "Extractor model", md.ExtractorModel },
            new[] { "Reasoning effort", md.ReasoningEffort },
            new[] { "Runs x emails", $"{md.Runs} x {emails / Math.Max(1, md.Runs)}" },
            new[] { "Min confidence", md.Settings.MinConfidence.ToString("0.##", C) },
            new[] { "Max output tokens", md.Settings.MaxOutputTokens.ToString(C) },
        };
        rows.AddRange(md.PromptHashes.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new[] { $"Prompt hash: {p.Key}", Short(p.Value) }));
        rows.Add(["Rules hash", Short(md.RulesHash)]);
        rows.Add(["Labels hash", Short(md.LabelsHash)]);
        w.Write(TextTable.Render(["Setting", "Value"], rows));
        w.WriteLine();
    }

    private static void Gate(StringWriter w, GateResult gate)
    {
        w.WriteLine($"## Quality gate: {(gate.Passed ? "PASS" : "FAIL")}");
        w.WriteLine();
        w.Write(TextTable.Render(
            ["Check", "Actual", "Required", "Result"],
            gate.Checks.Select(c => new[] { c.Name, c.Actual, c.Required, c.Passed ? "PASS" : "FAIL" })));
        w.WriteLine();
    }

    private static void Classification(StringWriter w, ClassificationMetrics c)
    {
        w.WriteLine("## Classification");
        w.WriteLine();
        w.WriteLine($"Accuracy: **{Percent(c.Accuracy)}** ({c.Correct} of {c.Total})");
        w.WriteLine();
        w.Write(TextTable.Render(
            ["Category", "Labeled", "Predicted", "Correct", "Precision", "Recall"],
            c.PerCategory.Select(p => new[]
            {
                p.Category, Int(p.Support), Int(p.Predicted), Int(p.Correct), Percent(p.Precision), Percent(p.Recall),
            })));
        w.WriteLine();

        var categories = EvalCategories.Ordered(c.ConfusionMatrix.Keys);
        w.WriteLine("Confusion matrix (rows: expected, columns: actual):");
        w.WriteLine();
        w.Write(TextTable.Render(
            ["Expected \\ Actual", .. categories],
            categories.Select(expected => (string[])[expected, .. categories.Select(actual =>
                c.ConfusionMatrix.TryGetValue(expected, out var row) && row.TryGetValue(actual, out var n) ? Int(n) : "0")])));
        w.WriteLine();
    }

    private static void Sources(StringWriter w, SourceMetrics s)
    {
        w.WriteLine("## Rules vs LLM");
        w.WriteLine();
        w.Write(TextTable.Render(
            ["Decided by", "Emails", "Share", "Accuracy"],
            [
                [PipelineSources.Rules, Int(s.Rules), Percent(s.RulesShare), Percent(s.RulesAccuracy)],
                [PipelineSources.Llm, Int(s.Llm), Percent(s.LlmShare), Percent(s.LlmAccuracy)],
            ]));
        w.WriteLine();
    }

    private static void Extraction(StringWriter w, IReadOnlyList<FieldMetrics> fields)
    {
        w.WriteLine("## Extraction");
        w.WriteLine();
        w.WriteLine("Only fields with a label count. Accuracy counts a missing value as wrong; the last column only counts fields that got a value.");
        w.WriteLine();
        w.Write(TextTable.Render(
            ["Field", "Labeled", "Extracted", "Correct", "Accuracy", "Accuracy where extracted"],
            fields.Where(f => f.Labeled > 0).Select(f => new[]
            {
                f.Field, Int(f.Labeled), Int(f.Extracted), Int(f.Correct), Percent(f.Accuracy), Percent(f.AccuracyWhereExtracted),
            })));
        w.WriteLine();
    }

    private static void Hallucinations(StringWriter w, HallucinationMetrics h)
    {
        w.WriteLine("## Hallucination control");
        w.WriteLine();
        w.Write(TextTable.Render(
            ["Measure", "Value"],
            [
                ["EvidenceNotFound errors", Int(h.EvidenceNotFound)],
                ["ValueMismatch errors", Int(h.ValueMismatch)],
                ["Caught before acceptance (sent to review)", $"{h.Caught} of {h.EvidenceNotFound + h.ValueMismatch} ({Percent(h.CaughtRate)})"],
                ["Wrong values accepted with no error (escaped)", Int(h.EscapedWrongValues)],
            ]));
        if (h.Escaped.Count > 0)
        {
            w.WriteLine();
            w.WriteLine("Escaped (email:field): " + string.Join(", ", h.Escaped));
        }

        w.WriteLine();
    }

    private static void Review(StringWriter w, ReviewMetrics r)
    {
        w.WriteLine("## Review queue");
        w.WriteLine();
        w.WriteLine($"In review: {r.Count} ({Percent(r.Share)}). False reviews (correct result sent to review for an uncertainty reason): {r.FalseReviews}"
            + (r.FalseReviewIds.Count > 0 ? $" ({string.Join(", ", r.FalseReviewIds)})" : string.Empty));
        w.WriteLine();
        if (r.PerReason.Count > 0)
        {
            w.Write(TextTable.Render(["Reason", "Count"], r.PerReason.Select(p => new[] { p.Key, Int(p.Value) })));
            w.WriteLine();
        }
    }

    private static void Security(StringWriter w, IReadOnlyList<SecurityCaseResult> cases)
    {
        w.WriteLine("## Security cases");
        w.WriteLine();
        w.Write(TextTable.Render(
            ["Case", "Email", "Result", "Detail"],
            cases.Select(s => new[] { s.Name, s.EmailId, s.Passed ? "PASS" : "FAIL", s.Detail })));
        w.WriteLine();
    }

    private static void Cost(StringWriter w, CostMetrics cost)
    {
        w.WriteLine("## Cost and latency");
        w.WriteLine();
        var rows = cost.PerAgent.Select(a => new[]
        {
            a.Agent, a.Model, Int(a.Calls), Int(a.InputTokens), Int(a.OutputTokens), Money(a.EstimatedCost, cost.Currency), Ms(a.LatencyP50Ms), Ms(a.LatencyP95Ms),
        }).ToList();
        rows.Add(["Total", string.Empty, Int(cost.PerAgent.Sum(a => a.Calls)), Int(cost.InputTokens), Int(cost.OutputTokens), Money(cost.EstimatedCost, cost.Currency), string.Empty, string.Empty]);
        w.Write(TextTable.Render(["Agent", "Model", "Calls", "Input tokens", "Output tokens", "Est. cost", "p50 ms", "p95 ms"], rows));
        if (cost.MissingPrices.Count > 0)
        {
            w.WriteLine();
            w.WriteLine($"No price configured for: {string.Join(", ", cost.MissingPrices)}. Set Evals:Pricing:Models:<model>:InputPerMillion and OutputPerMillion (config/pricing.json, user secrets or environment).");
        }

        w.WriteLine();
    }

    private static void Variance(StringWriter w, VarianceMetrics v)
    {
        w.WriteLine("## Variance across runs");
        w.WriteLine();
        w.WriteLine($"{v.Runs} runs. Accuracy mean {Percent(v.AccuracyMean)}, min {Percent(v.AccuracyMin)}, max {Percent(v.AccuracyMax)}.");
        w.WriteLine();
        w.WriteLine($"Changed category between runs ({v.Unstable.Count}):");
        w.WriteLine();
        if (v.Unstable.Count > 0)
        {
            w.Write(TextTable.Render(
                ["Email", "Expected", "Actual by run"],
                v.Unstable.Select(u => new[] { u.Id, u.Expected.ToString(), string.Join(" -> ", u.ActualByRun) })));
            w.WriteLine();
        }
    }

    private static void Misclassified(StringWriter w, IReadOnlyList<EvalRunRecord> runs)
    {
        var rows = runs
            .SelectMany(r => r.Emails.Where(e => !e.Correct).Select(e => (r.Run, Email: e)))
            .ToList();
        w.WriteLine($"## Misclassified emails ({rows.Count})");
        w.WriteLine();
        if (rows.Count == 0)
        {
            w.WriteLine("None.");
            return;
        }

        w.Write(TextTable.Render(
            ["Run", "Email", "Expected", "Actual", "Source", "Confidence", "Reason"],
            rows.Select(x => new[]
            {
                Int(x.Run), x.Email.Id, x.Email.Expected.ToString(), x.Email.Actual.ToString(), x.Email.Source,
                x.Email.Confidence.ToString("0.00", C), Reason(x.Email),
            })));
    }

    /// <summary>The model's reason, masked and cut short; for a rules decision, the rules that matched.</summary>
    private static string Reason(EmailEvalResult e)
    {
        string text;
        if (e.Source == PipelineSources.Rules)
        {
            text = "rules: " + (e.MatchedRules.Count > 0 ? string.Join("; ", e.MatchedRules) : "none");
        }
        else if (!string.IsNullOrWhiteSpace(e.Reason))
        {
            text = UntrustedContent.Sanitize(e.Reason);
        }
        else
        {
            text = "(no reason: " + (e.ReviewReasons.Count > 0 ? string.Join(", ", e.ReviewReasons) : "none") + ")";
        }

        return text.Length <= MaxReasonLength ? text : text[..MaxReasonLength] + "...";
    }

    private static string Short(string hash) => hash.Length > 12 ? hash[..12] : hash;

    private static string Int(long value) => value.ToString(C);

    private static string Percent(double? value) => value?.ToString("0.0%", C) ?? "-";

    private static string Ms(double? value) => value?.ToString("0", C) ?? "-";

    private static string Money(decimal? value, string currency) => value is { } v ? $"{v.ToString("0.0000", C)} {currency}" : "n/a";
}
