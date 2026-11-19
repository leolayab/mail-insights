using MailInsights.Agents;
using System.Globalization;
using MailInsights.Core;

namespace MailInsights.Evals;

public enum MetricDirection
{
    HigherIsBetter,
    LowerIsBetter,
    Neutral,
}

public enum DeltaVerdict
{
    Unchanged,
    Improved,
    Regressed,

    /// <summary>A neutral metric moved, or a metric exists in only one of the two files.</summary>
    Changed,
}

public sealed record MetricDelta(string Name, double? Before, double? After, double? Delta, MetricDirection Direction, DeltaVerdict Verdict);

/// <summary>Before/After: the email's category, or "A/B" when it differed between runs of that file.</summary>
public sealed record EmailFlip(string Id, EmailCategory Expected, string Before, string After);

public sealed record MetadataChange(string Name, string? Before, string? After);

public sealed record CompareResult(
    IReadOnlyList<MetricDelta> Metrics,
    IReadOnlyList<EmailFlip> NowWrong,
    IReadOnlyList<EmailFlip> NowCorrect,
    IReadOnlyList<MetadataChange> Changes,
    bool PromptChanged,
    bool ModelChanged,
    bool GateBefore,
    bool GateAfter)
{
    public bool HasRegressions =>
        NowWrong.Count > 0 || (GateBefore && !GateAfter) || Metrics.Any(m => m.Verdict == DeltaVerdict.Regressed);
}

/// <summary>
/// `compare` mode: metric deltas between two results files, regressions marked, emails that flipped between correct
/// and wrong, and what changed in the run metadata (prompt hashes, models, rules, settings).
/// </summary>
public static class RunComparer
{
    private const double Epsilon = 1e-9;

    /// <summary>Latency is noisy: a change within 10% of the earlier value, or within 20 ms, counts as unchanged.</summary>
    private const double LatencyTolerance = 0.10;
    private const double LatencyFloorMs = 20;

    /// <param name="MissingIsZero">A count that is absent from a file happened zero times (review reasons).</param>
    private sealed record MetricValue(
        string Name,
        double? Value,
        MetricDirection Direction,
        double RelativeTolerance = 0,
        double AbsoluteTolerance = 0,
        bool MissingIsZero = false);

    public static CompareResult Compare(EvalResultsFile before, EvalResultsFile after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var a = Flatten(before).ToDictionary(m => m.Name, StringComparer.Ordinal);
        var b = Flatten(after).ToDictionary(m => m.Name, StringComparer.Ordinal);
        var names = Flatten(before).Select(m => m.Name).Concat(Flatten(after).Select(m => m.Name)).Distinct(StringComparer.Ordinal);

        var deltas = names.Select(name =>
        {
            var x = a.GetValueOrDefault(name);
            var y = b.GetValueOrDefault(name);
            var spec = x ?? y!;
            var missing = spec.MissingIsZero ? 0 : (double?)null;
            return Delta(name, x is null ? missing : x.Value, y is null ? missing : y.Value, spec.Direction, spec.RelativeTolerance, spec.AbsoluteTolerance);
        }).ToList();

        var (nowWrong, nowCorrect) = Flips(before, after);
        var changes = MetadataChanges(before.Metadata, after.Metadata);
        return new CompareResult(
            deltas,
            nowWrong,
            nowCorrect,
            changes,
            changes.Any(c => c.Name.StartsWith("prompt:", StringComparison.Ordinal)),
            changes.Any(c => c.Name is "provider" or "classifierModel" or "extractorModel"),
            before.Gate.Passed,
            after.Gate.Passed);
    }

    private static MetricDelta Delta(string name, double? before, double? after, MetricDirection direction, double tolerance, double absoluteTolerance)
    {
        if (before is null && after is null)
        {
            return new MetricDelta(name, null, null, null, direction, DeltaVerdict.Unchanged);
        }

        if (before is not { } x || after is not { } y)
        {
            return new MetricDelta(name, before, after, null, direction, DeltaVerdict.Changed);
        }

        var delta = Math.Round(y - x, 6);
        var verdict = Math.Abs(delta) <= Math.Max(Math.Max(Epsilon, absoluteTolerance), tolerance * Math.Abs(x))
            ? DeltaVerdict.Unchanged
            : direction switch
            {
                MetricDirection.HigherIsBetter => delta > 0 ? DeltaVerdict.Improved : DeltaVerdict.Regressed,
                MetricDirection.LowerIsBetter => delta < 0 ? DeltaVerdict.Improved : DeltaVerdict.Regressed,
                _ => DeltaVerdict.Changed,
            };
        return new MetricDelta(name, x, y, delta, direction, verdict);
    }

    /// <summary>Every metric as a named number with the direction that counts as better.</summary>
    private static IEnumerable<MetricValue> Flatten(EvalResultsFile file)
    {
        const MetricDirection Up = MetricDirection.HigherIsBetter;
        const MetricDirection Down = MetricDirection.LowerIsBetter;
        var m = file.Metrics;

        yield return new("classification.accuracy", m.Classification.Accuracy, Up);
        foreach (var c in m.Classification.PerCategory)
        {
            yield return new($"classification.precision.{c.Category}", c.Precision, Up);
            yield return new($"classification.recall.{c.Category}", c.Recall, Up);
        }

        yield return new("sources.rulesShare", m.Sources.RulesShare, MetricDirection.Neutral);
        yield return new("sources.rulesAccuracy", m.Sources.RulesAccuracy, Up);
        yield return new("sources.llmAccuracy", m.Sources.LlmAccuracy, Up);

        foreach (var f in m.Extraction.Where(f => f.Labeled > 0))
        {
            yield return new($"extraction.{f.Field}.accuracy", f.Accuracy, Up);
        }

        yield return new("hallucinations.evidenceNotFound", m.Hallucinations.EvidenceNotFound, Down);
        yield return new("hallucinations.valueMismatch", m.Hallucinations.ValueMismatch, Down);
        yield return new("hallucinations.caughtRate", m.Hallucinations.CaughtRate, Up);
        yield return new("hallucinations.escapedWrongValues", m.Hallucinations.EscapedWrongValues, Down);

        yield return new("review.share", m.Review.Share, Down);
        yield return new("review.falseReviews", m.Review.FalseReviews, Down);
        foreach (var (reason, count) in m.Review.PerReason)
        {
            yield return new($"review.reason.{reason}", count, Down, MissingIsZero: true);
        }

        foreach (var s in m.Security)
        {
            yield return new($"security.{s.EmailId}", s.Passed ? 1 : 0, Up);
        }

        yield return new("cost.inputTokens", m.Cost.InputTokens, Down);
        yield return new("cost.outputTokens", m.Cost.OutputTokens, Down);
        yield return new("cost.estimated", (double?)m.Cost.EstimatedCost, Down);
        foreach (var agent in m.Cost.PerAgent)
        {
            yield return new($"latency.{agent.Agent}.p50Ms", agent.LatencyP50Ms, Down, LatencyTolerance, LatencyFloorMs);
            yield return new($"latency.{agent.Agent}.p95Ms", agent.LatencyP95Ms, Down, LatencyTolerance, LatencyFloorMs);
        }

        if (file.Variance is { } v)
        {
            yield return new("variance.accuracyMin", v.AccuracyMin, Up);
            yield return new("variance.unstableEmails", v.Unstable.Count, Down);
        }
    }

    /// <summary>An email counts as correct in a file only if it was correct in every run of that file.</summary>
    private static (List<EmailFlip> NowWrong, List<EmailFlip> NowCorrect) Flips(EvalResultsFile before, EvalResultsFile after)
    {
        var a = Summarize(before);
        var b = Summarize(after);
        var nowWrong = new List<EmailFlip>();
        var nowCorrect = new List<EmailFlip>();
        foreach (var id in a.Keys.Intersect(b.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var (x, y) = (a[id], b[id]);
            if (x.Correct && !y.Correct)
            {
                nowWrong.Add(new EmailFlip(id, x.Expected, x.Actual, y.Actual));
            }
            else if (!x.Correct && y.Correct)
            {
                nowCorrect.Add(new EmailFlip(id, x.Expected, x.Actual, y.Actual));
            }
        }

        return (nowWrong, nowCorrect);
    }

    private static Dictionary<string, (EmailCategory Expected, bool Correct, string Actual)> Summarize(EvalResultsFile file) =>
        file.Runs
            .SelectMany(r => r.Emails)
            .GroupBy(e => e.Id, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (g.First().Expected, g.All(e => e.Correct), string.Join("/", g.Select(e => e.Actual.ToString()).Distinct(StringComparer.Ordinal))),
                StringComparer.Ordinal);

    private static List<MetadataChange> MetadataChanges(RunMetadata a, RunMetadata b)
    {
        var c = CultureInfo.InvariantCulture;
        var pairs = new List<(string Name, string? Before, string? After)>
        {
            ("gitCommit", a.GitCommit, b.GitCommit),
            ("gitDirty", a.GitDirty?.ToString(), b.GitDirty?.ToString()),
            ("provider", a.Provider, b.Provider),
            ("classifierModel", a.ClassifierModel, b.ClassifierModel),
            ("extractorModel", a.ExtractorModel, b.ExtractorModel),
            ("reasoningEffort", a.ReasoningEffort, b.ReasoningEffort),
            ("rulesHash", a.RulesHash, b.RulesHash),
            ("labelsHash", a.LabelsHash, b.LabelsHash),
            ("runs", a.Runs.ToString(c), b.Runs.ToString(c)),
            ("minConfidence", a.Settings.MinConfidence.ToString(c), b.Settings.MinConfidence.ToString(c)),
            ("maxOutputTokens", a.Settings.MaxOutputTokens.ToString(c), b.Settings.MaxOutputTokens.ToString(c)),
            ("maxEmailsPerRun", a.Settings.MaxEmailsPerRun.ToString(c), b.Settings.MaxEmailsPerRun.ToString(c)),
            ("timeoutSeconds", a.Settings.TimeoutSeconds.ToString(c), b.Settings.TimeoutSeconds.ToString(c)),
        };
        pairs.AddRange(Keyed(SettingValues(a.Settings), SettingValues(b.Settings)));
        foreach (var agent in a.PromptHashes.Keys.Union(b.PromptHashes.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            pairs.Add(($"prompt:{agent}", a.PromptHashes.GetValueOrDefault(agent), b.PromptHashes.GetValueOrDefault(agent)));
        }

        return pairs
            .Where(p => !string.Equals(p.Before, p.After, StringComparison.Ordinal))
            .Select(p => new MetadataChange(p.Name, p.Before, p.After))
            .ToList();
    }

    /// <summary>Thresholds and prices as name -> text, so a gate flip or a cost change can be traced to its setting.</summary>
    private static Dictionary<string, string> SettingValues(RunSettings settings)
    {
        var c = CultureInfo.InvariantCulture;
        var t = settings.Thresholds;
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["threshold:minClassificationAccuracy"] = t.MinClassificationAccuracy.ToString(c),
            ["threshold:requireSecurityCasesPass"] = t.RequireSecurityCasesPass.ToString(),
            ["pricing:currency"] = settings.Pricing.Currency,
        };
        foreach (var (field, minimum) in t.MinFieldAccuracy)
        {
            values[$"threshold:minFieldAccuracy.{field}"] = minimum.ToString(c);
        }

        foreach (var sc in t.SecurityCases)
        {
            values[$"threshold:securityCase.{sc.EmailId}"] =
                $"{sc.Name}: needs {sc.RequiredReviewReason ?? "-"}, not {sc.ForbiddenCategory?.ToString() ?? "-"}";
        }

        foreach (var (model, price) in settings.Pricing.Models)
        {
            values[$"pricing:{model}"] =
                $"in {price.InputPerMillion.ToString(c)} / out {price.OutputPerMillion.ToString(c)} {settings.Pricing.Currency} per 1M";
        }

        return values;
    }

    private static IEnumerable<(string Name, string? Before, string? After)> Keyed(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Keys.Union(b.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(k => (k, a.GetValueOrDefault(k), b.GetValueOrDefault(k)));

    public static string Format(CompareResult result, string nameA, string nameB)
    {
        ArgumentNullException.ThrowIfNull(result);
        var c = CultureInfo.InvariantCulture;
        var w = new StringWriter(c);

        w.WriteLine($"Compare: A = {nameA}");
        w.WriteLine($"         B = {nameB}");
        w.WriteLine();
        var prompts = result.Changes.Where(x => x.Name.StartsWith("prompt:", StringComparison.Ordinal)).Select(x => x.Name["prompt:".Length..]).ToList();
        w.WriteLine("Prompt changed: " + (result.PromptChanged ? $"yes ({string.Join(", ", prompts)})" : "no"));
        var models = result.Changes.Where(x => x.Name is "provider" or "classifierModel" or "extractorModel").ToList();
        w.WriteLine("Model changed: " + (result.ModelChanged ? "yes (" + string.Join(", ", models.Select(Describe)) + ")" : "no"));
        w.WriteLine("Quality gate: " + (result.GateBefore == result.GateAfter
            ? $"{Verdict(result.GateBefore)} (both)"
            : $"A {Verdict(result.GateBefore)} -> B {Verdict(result.GateAfter)}"));
        var other = result.Changes.Except(models).Where(x => !x.Name.StartsWith("prompt:", StringComparison.Ordinal)).ToList();
        if (other.Count > 0)
        {
            w.WriteLine("Other changes:");
            foreach (var change in other)
            {
                w.WriteLine("  " + Describe(change));
            }
        }

        w.WriteLine();
        var rows = result.Metrics
            .Where(m => m.Before is not null || m.After is not null)
            .Select(m => new[] { m.Name, Number(m.Before), Number(m.After), Signed(m.Delta), Mark(m.Verdict) })
            .ToList();
        w.Write(TextTable.Render(["Metric", "A", "B", "Delta", ""], rows));

        w.WriteLine();
        WriteFlips(w, "Correct in A, wrong in B", result.NowWrong);
        WriteFlips(w, "Wrong in A, correct in B", result.NowCorrect);

        var regressions = result.Metrics.Count(m => m.Verdict == DeltaVerdict.Regressed);
        var improvements = result.Metrics.Count(m => m.Verdict == DeltaVerdict.Improved);
        w.WriteLine();
        w.WriteLine($"Summary: {regressions} metric regression(s), {improvements} improvement(s), " +
            $"{result.NowWrong.Count} email(s) newly wrong, {result.NowCorrect.Count} newly correct.");
        if (result.HasRegressions)
        {
            w.WriteLine("!! REGRESSIONS FOUND: check the rows marked REGRESSION, the emails newly wrong and the quality gate above.");
        }

        return w.ToString();

        static string Describe(MetadataChange x) => $"{x.Name} {x.Before ?? "-"} -> {x.After ?? "-"}";

        static string Verdict(bool passed) => passed ? "PASS" : "FAIL";
    }

    private static void WriteFlips(StringWriter w, string title, IReadOnlyList<EmailFlip> flips)
    {
        w.WriteLine($"{title} ({flips.Count}):");
        foreach (var f in flips)
        {
            w.WriteLine($"  {f.Id,-10} expected {f.Expected,-12} A {f.Before,-12} B {f.After}");
        }
    }

    private static string Mark(DeltaVerdict verdict) => verdict switch
    {
        DeltaVerdict.Regressed => "<< REGRESSION",
        DeltaVerdict.Improved => "improved",
        DeltaVerdict.Changed => "changed",
        _ => string.Empty,
    };

    private static string Number(double? value) => value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "-";

    private static string Signed(double? value) => value is { } v
        ? (v > 0 ? "+" : string.Empty) + v.ToString("0.####", CultureInfo.InvariantCulture)
        : "-";
}
