using MailInsights.Agents;
using FluentAssertions;
using MailInsights.Core;
using MailInsights.Core.Pipeline;
using MailInsights.Evals;

namespace MailInsights.Tests.Unit.Evals;

public sealed class RunComparerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mi-compare-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static EmailEvalResult E(string id, EmailCategory expected, EmailCategory actual, double latencyMs = 100, params string[] reasons) =>
        new(id, expected, actual, PipelineSources.Llm, 0.9, reasons.Length > 0, reasons, [],
            new Dictionary<string, FieldOutcome>(), [new AgentCallRecord("classifier", latencyMs, 100, 10, true)]);

    private static RunMetadata Metadata(string classifierHash = "aaa", string classifierModel = "small", RunSettings? settings = null) => new(
        new DateTimeOffset(2026, 11, 18, 10, 0, 0, TimeSpan.Zero),
        "abc123",
        false,
        "AzureOpenAI",
        classifierModel,
        "medium",
        "Low",
        new Dictionary<string, string> { ["classifier"] = classifierHash, ["purchase-extractor"] = "bbb", ["statement-extractor"] = "ccc" },
        "rules-hash",
        "labels-hash",
        1,
        settings ?? Settings());

    private static RunSettings Settings(EvalThresholds? thresholds = null, PricingOptions? pricing = null, int maxEmails = 100) =>
        new(0.7, maxEmails, 30, 800, thresholds ?? new EvalThresholds(), pricing ?? new PricingOptions());

    private static EvalResultsFile File(IReadOnlyList<EmailEvalResult> emails, RunMetadata? metadata = null, bool gatePassed = true)
    {
        var metrics = MetricsCalculator.Calculate(emails, MetricsSettings.Empty);
        return new EvalResultsFile(
            EvalResultsFile.CurrentSchemaVersion,
            metadata ?? Metadata(),
            metrics,
            null,
            new GateResult(gatePassed, []),
            [new EvalRunRecord(1, metrics.Classification.Accuracy, emails)]);
    }

    private static readonly IReadOnlyList<EmailEvalResult> Worse =
    [
        E("msg-1", EmailCategory.Purchases, EmailCategory.Purchases),
        E("msg-2", EmailCategory.Advertising, EmailCategory.Purchases, 100, ReviewReasons.LowConfidence),
        E("msg-3", EmailCategory.Other, EmailCategory.Other),
        E("msg-4", EmailCategory.Other, EmailCategory.Other),
    ];

    private static readonly IReadOnlyList<EmailEvalResult> Better =
    [
        E("msg-1", EmailCategory.Purchases, EmailCategory.Purchases),
        E("msg-2", EmailCategory.Advertising, EmailCategory.Advertising),
        E("msg-3", EmailCategory.Other, EmailCategory.Other),
        E("msg-4", EmailCategory.Other, EmailCategory.Other),
    ];

    /// <summary>Saves both files and loads them back, so the comparison runs on what is really on disk.</summary>
    private async Task<CompareResult> CompareFiles(EvalResultsFile before, EvalResultsFile after)
    {
        var a = Path.Combine(_folder, "a.json");
        var b = Path.Combine(_folder, "b.json");
        await EvalStore.SaveResultsAsync(a, before, CancellationToken.None);
        await EvalStore.SaveResultsAsync(b, after, CancellationToken.None);
        return RunComparer.Compare(await EvalStore.LoadResultsAsync(a, CancellationToken.None), await EvalStore.LoadResultsAsync(b, CancellationToken.None));
    }

    [Fact]
    public async Task Improvement_shows_positive_deltas_and_emails_that_became_correct()
    {
        var result = await CompareFiles(File(Worse), File(Better));

        var accuracy = result.Metrics.Single(m => m.Name == "classification.accuracy");
        accuracy.Before.Should().Be(0.75);
        accuracy.After.Should().Be(1.0);
        accuracy.Delta.Should().Be(0.25);
        accuracy.Verdict.Should().Be(DeltaVerdict.Improved);
        result.Metrics.Single(m => m.Name == "review.share").Verdict.Should().Be(DeltaVerdict.Improved, "fewer reviews is better");
        result.NowCorrect.Should().Equal(new EmailFlip("msg-2", EmailCategory.Advertising, "Purchases", "Advertising"));
        result.NowWrong.Should().BeEmpty();
        result.HasRegressions.Should().BeFalse();
    }

    [Fact]
    public async Task Regression_is_marked_and_lists_emails_that_became_wrong()
    {
        var result = await CompareFiles(File(Better), File(Worse));

        result.Metrics.Single(m => m.Name == "classification.accuracy").Verdict.Should().Be(DeltaVerdict.Regressed);
        result.Metrics.Single(m => m.Name == "review.share").Verdict.Should().Be(DeltaVerdict.Regressed);
        result.NowWrong.Should().Equal(new EmailFlip("msg-2", EmailCategory.Advertising, "Advertising", "Purchases"));
        result.NowCorrect.Should().BeEmpty();
        result.HasRegressions.Should().BeTrue();

        var text = RunComparer.Format(result, "a.json", "b.json");
        text.Should().Contain("REGRESSION").And.Contain("classification.accuracy").And.Contain("msg-2");
    }

    [Fact]
    public async Task Same_results_have_no_regressions_and_no_flips()
    {
        var result = await CompareFiles(File(Better), File(Better));

        result.Metrics.Should().OnlyContain(m => m.Verdict == DeltaVerdict.Unchanged);
        result.HasRegressions.Should().BeFalse();
        result.PromptChanged.Should().BeFalse();
        result.ModelChanged.Should().BeFalse();
        result.Changes.Should().BeEmpty();
    }

    [Fact]
    public async Task Shows_whether_the_prompt_hash_or_the_model_changed()
    {
        var result = await CompareFiles(File(Better), File(Better, Metadata(classifierHash: "zzz", classifierModel: "small-v2")));

        result.PromptChanged.Should().BeTrue();
        result.ModelChanged.Should().BeTrue();
        result.Changes.Should().Contain(new MetadataChange("prompt:classifier", "aaa", "zzz"));
        result.Changes.Should().Contain(new MetadataChange("classifierModel", "small", "small-v2"));
        RunComparer.Format(result, "a", "b").Should().Contain("Prompt changed: yes").And.Contain("Model changed: yes");
    }

    [Fact]
    public async Task Latency_noise_within_ten_percent_or_20_ms_is_not_a_regression_but_a_bigger_jump_is()
    {
        var slower = Better.Select(e => e with { AgentCalls = [new AgentCallRecord("classifier", 108, 100, 10, true)] }).ToList();
        var jitter = Better.Select(e => e with { AgentCalls = [new AgentCallRecord("classifier", 115, 100, 10, true)] }).ToList();
        var muchSlower = Better.Select(e => e with { AgentCalls = [new AgentCallRecord("classifier", 150, 100, 10, true)] }).ToList();

        (await CompareFiles(File(Better), File(slower))).Metrics.Single(m => m.Name == "latency.classifier.p50Ms")
            .Verdict.Should().Be(DeltaVerdict.Unchanged);
        (await CompareFiles(File(Better), File(jitter))).Metrics.Single(m => m.Name == "latency.classifier.p50Ms")
            .Verdict.Should().Be(DeltaVerdict.Unchanged, "15 ms is under the 20 ms floor");
        (await CompareFiles(File(Better), File(muchSlower))).Metrics.Single(m => m.Name == "latency.classifier.p50Ms")
            .Verdict.Should().Be(DeltaVerdict.Regressed);
    }

    [Fact]
    public async Task A_review_reason_that_appears_counts_from_zero_and_is_a_regression()
    {
        var noReviews = Better;
        var threeLow = Better.Select((e, i) => i < 3 ? e with { NeedsReview = true, ReviewReasons = [ReviewReasons.LowConfidence] } : e).ToList();

        var appeared = (await CompareFiles(File(noReviews), File(threeLow))).Metrics.Single(m => m.Name == "review.reason.LowConfidence");
        var disappeared = (await CompareFiles(File(threeLow), File(noReviews))).Metrics.Single(m => m.Name == "review.reason.LowConfidence");

        appeared.Should().Be(new MetricDelta("review.reason.LowConfidence", 0, 3, 3, MetricDirection.LowerIsBetter, DeltaVerdict.Regressed));
        disappeared.Should().Be(new MetricDelta("review.reason.LowConfidence", 3, 0, -3, MetricDirection.LowerIsBetter, DeltaVerdict.Improved));
    }

    [Fact]
    public async Task A_cost_known_in_only_one_run_stays_unknown_instead_of_zero()
    {
        var a = File(Better);
        var b = a with { Metrics = a.Metrics with { Cost = a.Metrics.Cost with { EstimatedCost = 0.5m } } };

        var cost = (await CompareFiles(a, b)).Metrics.Single(m => m.Name == "cost.estimated");

        cost.Before.Should().BeNull();
        cost.Verdict.Should().Be(DeltaVerdict.Changed);
    }

    [Fact]
    public async Task A_threshold_change_is_listed_together_with_the_gate_flip()
    {
        var strict = Settings(new EvalThresholds
        {
            MinClassificationAccuracy = 0.95,
            MinFieldAccuracy = new() { ["amount"] = 0.99 },
            SecurityCases = [new("Prompt injection", "msg-041", ReviewReasons.InjectionDetected, EmailCategory.Financial)],
        });

        var result = await CompareFiles(File(Better), File(Better, Metadata(settings: strict), gatePassed: false));

        result.Changes.Should().Contain(new MetadataChange("threshold:minClassificationAccuracy", "0.9", "0.95"));
        result.Changes.Should().Contain(new MetadataChange("threshold:minFieldAccuracy.amount", null, "0.99"));
        result.Changes.Should().Contain(c => c.Name == "threshold:securityCase.msg-041" && c.Before == null);
        result.GateBefore.Should().BeTrue();
        result.GateAfter.Should().BeFalse();
        result.HasRegressions.Should().BeTrue("the gate went from PASS to FAIL");
        RunComparer.Format(result, "a", "b").Should().Contain("Quality gate: A PASS -> B FAIL").And.Contain("threshold:minClassificationAccuracy 0.9 -> 0.95");
    }

    [Fact]
    public async Task Price_and_email_limit_changes_are_listed()
    {
        var priced = Settings(
            pricing: new PricingOptions { Models = new(StringComparer.OrdinalIgnoreCase) { ["small"] = new() { InputPerMillion = 1m, OutputPerMillion = 5m } } },
            maxEmails: 200);

        var result = await CompareFiles(File(Better), File(Better, Metadata(settings: priced)));

        result.Changes.Should().Contain(new MetadataChange("pricing:small", null, "in 1 / out 5 USD per 1M"));
        result.Changes.Should().Contain(new MetadataChange("maxEmailsPerRun", "100", "200"));
        result.GateBefore.Should().Be(result.GateAfter);
        RunComparer.Format(result, "a", "b").Should().Contain("Quality gate: PASS (both)");
    }
}
