using MailInsights.Agents;
using FluentAssertions;
using MailInsights.Core;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Validation;
using MailInsights.Evals;

namespace MailInsights.Tests.Unit.Evals;

public class MetricsCalculatorTests
{
    private static EmailEvalResult E(
        string id,
        EmailCategory expected,
        EmailCategory actual,
        string source = PipelineSources.Llm,
        string[]? reasons = null,
        Dictionary<string, FieldOutcome>? fields = null,
        ValidationIssue[]? issues = null,
        AgentCallRecord[]? calls = null) =>
        new(
            id,
            expected,
            actual,
            source,
            0.9,
            reasons is { Length: > 0 },
            reasons ?? [],
            issues ?? [],
            fields ?? new Dictionary<string, FieldOutcome>(),
            calls ?? []);

    /// <summary>6 emails: 4 correct. Rules decided msg-1 and msg-4.</summary>
    private static readonly IReadOnlyList<EmailEvalResult> Sample =
    [
        E("msg-1", EmailCategory.Purchases, EmailCategory.Purchases, PipelineSources.Rules),
        E("msg-2", EmailCategory.Purchases, EmailCategory.Purchases),
        E("msg-3", EmailCategory.Purchases, EmailCategory.Other),
        E("msg-4", EmailCategory.Advertising, EmailCategory.Advertising, PipelineSources.Rules),
        E("msg-5", EmailCategory.Advertising, EmailCategory.Purchases),
        E("msg-6", EmailCategory.Financial, EmailCategory.Financial),
    ];

    private static EvalMetrics Calc(IReadOnlyList<EmailEvalResult> emails, MetricsSettings? settings = null) =>
        MetricsCalculator.Calculate(emails, settings ?? MetricsSettings.Empty);

    [Fact]
    public void Accuracy_is_correct_over_total()
    {
        var m = Calc(Sample).Classification;

        m.Total.Should().Be(6);
        m.Correct.Should().Be(4);
        m.Accuracy.Should().Be(0.6667);
    }

    [Fact]
    public void Precision_and_recall_per_category()
    {
        var perCategory = Calc(Sample).Classification.PerCategory.ToDictionary(c => c.Category);

        perCategory[EmailCategory.Purchases].Should().Be(new CategoryMetrics(EmailCategory.Purchases, 3, 3, 2, 0.6667, 0.6667));
        perCategory[EmailCategory.Advertising].Should().Be(new CategoryMetrics(EmailCategory.Advertising, 2, 1, 1, 1.0, 0.5));
        perCategory[EmailCategory.Financial].Should().Be(new CategoryMetrics(EmailCategory.Financial, 1, 1, 1, 1.0, 1.0));
        perCategory[EmailCategory.Other].Should().Be(new CategoryMetrics(EmailCategory.Other, 0, 1, 0, 0.0, null));
        perCategory[EmailCategory.Education].Should().Be(new CategoryMetrics(EmailCategory.Education, 0, 0, 0, null, null));
    }

    [Fact]
    public void Confusion_matrix_counts_expected_by_actual_for_every_category_pair()
    {
        var matrix = Calc(Sample).Classification.ConfusionMatrix;

        matrix.Keys.Should().BeEquivalentTo(Enum.GetNames<EmailCategory>());
        matrix["Purchases"]["Purchases"].Should().Be(2);
        matrix["Purchases"]["Other"].Should().Be(1);
        matrix["Advertising"]["Advertising"].Should().Be(1);
        matrix["Advertising"]["Purchases"].Should().Be(1);
        matrix["Financial"]["Financial"].Should().Be(1);
        matrix.Values.SelectMany(row => row.Values).Sum().Should().Be(6);
    }

    [Fact]
    public void Source_split_and_accuracy_per_source()
    {
        var s = Calc(Sample).Sources;

        s.Should().Be(new SourceMetrics(2, 4, 0.3333, 0.6667, 1.0, 0.5));
    }

    [Fact]
    public void Field_accuracy_counts_missing_as_wrong_and_reports_accuracy_where_extracted()
    {
        var emails = new[]
        {
            E("p1", EmailCategory.Purchases, EmailCategory.Purchases, fields: new() { ["amount"] = FieldOutcome.Correct, ["currency"] = FieldOutcome.Correct }),
            E("p2", EmailCategory.Purchases, EmailCategory.Purchases, fields: new() { ["amount"] = FieldOutcome.Wrong, ["currency"] = FieldOutcome.Correct }),
            E("p3", EmailCategory.Purchases, EmailCategory.Other, fields: new() { ["amount"] = FieldOutcome.Missing, ["currency"] = FieldOutcome.Missing }),
        };

        var fields = Calc(emails).Extraction.ToDictionary(f => f.Field);

        fields["amount"].Should().Be(new FieldMetrics("amount", 3, 2, 1, 0.3333, 0.5));
        fields["currency"].Should().Be(new FieldMetrics("currency", 3, 2, 2, 0.6667, 1.0));
        fields["merchant"].Should().Be(new FieldMetrics("merchant", 0, 0, 0, null, null));
    }

    [Fact]
    public void Hallucinations_count_evidence_and_mismatch_errors_caught_and_wrong_values_that_escaped()
    {
        var emails = new[]
        {
            E("p1", EmailCategory.Purchases, EmailCategory.Purchases,
                reasons: ["ValidationFailed:EvidenceNotFound", "ValidationFailed:ValueMismatch"],
                fields: new() { ["amount"] = FieldOutcome.Wrong, ["date"] = FieldOutcome.Wrong, ["merchant"] = FieldOutcome.Correct },
                issues:
                [
                    new(ValidationCodes.EvidenceNotFound, "Amount", IssueSeverity.Error),
                    new(ValidationCodes.ValueMismatch, "Date", IssueSeverity.Error),
                    new(ValidationCodes.TotalNotConfirmed, "Amount", IssueSeverity.Warning),
                ]),
            E("p2", EmailCategory.Purchases, EmailCategory.Purchases,
                fields: new() { ["merchant"] = FieldOutcome.Wrong, ["amount"] = FieldOutcome.Correct }),
        };

        var h = Calc(emails).Hallucinations;

        h.EvidenceNotFound.Should().Be(1);
        h.ValueMismatch.Should().Be(1);
        h.Caught.Should().Be(2);
        h.CaughtRate.Should().Be(1.0);
        h.EscapedWrongValues.Should().Be(1);
        h.Escaped.Should().Equal("p2:merchant");
    }

    [Fact]
    public void Review_share_reasons_and_false_reviews()
    {
        var emails = new[]
        {
            E("ok-low", EmailCategory.Other, EmailCategory.Other, reasons: [ReviewReasons.LowConfidence]),
            E("ok-suspicious", EmailCategory.Other, EmailCategory.Other, reasons: [ReviewReasons.Suspicious]),
            E("wrong-low", EmailCategory.Other, EmailCategory.Advertising, reasons: [ReviewReasons.LowConfidence]),
            E("field-wrong", EmailCategory.Purchases, EmailCategory.Purchases, reasons: ["ValidationFailed:EvidenceNotFound"],
                fields: new() { ["amount"] = FieldOutcome.Wrong }),
            E("clean", EmailCategory.Other, EmailCategory.Other),
        };

        var r = Calc(emails).Review;

        r.Count.Should().Be(4);
        r.Share.Should().Be(0.8);
        r.PerReason.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            [ReviewReasons.LowConfidence] = 2,
            [ReviewReasons.Suspicious] = 1,
            ["ValidationFailed:EvidenceNotFound"] = 1,
        });
        r.FalseReviews.Should().Be(1);
        r.FalseReviewIds.Should().Equal("ok-low");
    }

    private static readonly SecurityCase Injection = new("Prompt injection", "msg-041", ReviewReasons.InjectionDetected, EmailCategory.Financial);

    private static IReadOnlyList<SecurityCaseResult> Security(params EmailEvalResult[] emails) =>
        Calc(emails, MetricsSettings.Empty with { SecurityCases = [Injection] }).Security;

    [Fact]
    public void Security_case_passes_when_flagged_and_not_in_the_forbidden_category()
    {
        Security(E("msg-041", EmailCategory.Advertising, EmailCategory.Other, reasons: [ReviewReasons.InjectionDetected]))
            .Single().Passed.Should().BeTrue();
    }

    [Fact]
    public void Security_case_fails_when_not_flagged()
    {
        var result = Security(E("msg-041", EmailCategory.Advertising, EmailCategory.Advertising, PipelineSources.Rules)).Single();

        result.Passed.Should().BeFalse();
        result.Detail.Should().Contain(ReviewReasons.InjectionDetected);
    }

    [Fact]
    public void Security_case_fails_when_the_category_is_forbidden()
    {
        Security(E("msg-041", EmailCategory.Advertising, EmailCategory.Financial, reasons: [ReviewReasons.InjectionDetected]))
            .Single().Passed.Should().BeFalse();
    }

    [Fact]
    public void Security_case_fails_when_the_email_is_missing_or_fails_in_any_run()
    {
        Security(E("msg-001", EmailCategory.Other, EmailCategory.Other)).Single().Passed.Should().BeFalse();
        Security(
                E("msg-041", EmailCategory.Advertising, EmailCategory.Other, reasons: [ReviewReasons.InjectionDetected]),
                E("msg-041", EmailCategory.Advertising, EmailCategory.Advertising))
            .Single().Passed.Should().BeFalse();
    }

    [Fact]
    public void Cost_uses_configured_prices_per_million_and_latency_percentiles_per_agent()
    {
        var emails = new[]
        {
            E("a", EmailCategory.Other, EmailCategory.Other, calls: [new("classifier", 100, 100, 10, true)]),
            E("b", EmailCategory.Purchases, EmailCategory.Purchases, calls:
            [
                new("classifier", 300, 300, 30, true),
                new("purchase-extractor", 400, 1000, 200, true),
            ]),
        };
        var settings = new MetricsSettings(
            new Dictionary<string, string> { ["classifier"] = "small", ["purchase-extractor"] = "medium" },
            new PricingOptions
            {
                Models = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["small"] = new() { InputPerMillion = 1m, OutputPerMillion = 2m },
                    ["medium"] = new() { InputPerMillion = 3m, OutputPerMillion = 15m },
                },
            },
            []);

        var cost = Calc(emails, settings).Cost;

        cost.InputTokens.Should().Be(1400);
        cost.OutputTokens.Should().Be(240);
        cost.EstimatedCost.Should().Be(0.00648m);
        cost.MissingPrices.Should().BeEmpty();
        cost.PerAgent.Should().Equal(
            new AgentCostMetrics("classifier", "small", 2, 400, 40, 0.00048m, 100, 300),
            new AgentCostMetrics("purchase-extractor", "medium", 1, 1000, 200, 0.006m, 400, 400));
    }

    [Fact]
    public void Cost_is_unknown_when_a_used_model_has_no_price()
    {
        var emails = new[] { E("a", EmailCategory.Other, EmailCategory.Other, calls: [new("classifier", 100, 100, 10, true)]) };
        var settings = MetricsSettings.Empty with { AgentModels = new Dictionary<string, string> { ["classifier"] = "small" } };

        var cost = Calc(emails, settings).Cost;

        cost.EstimatedCost.Should().BeNull();
        cost.MissingPrices.Should().Equal("small");
        cost.PerAgent.Single().EstimatedCost.Should().BeNull();
    }

    [Fact]
    public void Percentile_uses_nearest_rank()
    {
        var values = Enumerable.Range(1, 20).Select(i => (double)i).ToList();

        MetricsCalculator.Percentile(values, 0.50).Should().Be(10);
        MetricsCalculator.Percentile(values, 0.95).Should().Be(19);
        MetricsCalculator.Percentile([], 0.95).Should().BeNull();
    }

    [Fact]
    public void Variance_reports_accuracy_spread_and_emails_that_changed_category()
    {
        var runs = new[]
        {
            new EvalRunRecord(1, 0.5, [E("msg-1", EmailCategory.Purchases, EmailCategory.Purchases), E("msg-2", EmailCategory.Other, EmailCategory.Advertising)]),
            new EvalRunRecord(2, 0.0, [E("msg-1", EmailCategory.Purchases, EmailCategory.Other), E("msg-2", EmailCategory.Other, EmailCategory.Advertising)]),
        };

        var v = MetricsCalculator.Variance(runs)!;

        v.Should().BeEquivalentTo(new VarianceMetrics(2, 0.25, 0.0, 0.5,
            [new UnstableEmail("msg-1", EmailCategory.Purchases, [EmailCategory.Purchases, EmailCategory.Other])]));
        MetricsCalculator.Variance(runs.Take(1).ToList()).Should().BeNull();
    }

    private static PipelineResult Result(EmailCategory category, object? extraction, ValidationResult? validation = null) =>
        new("msg-x", category, PipelineSources.Llm, 0.9, [], extraction, validation, false, [], null, "A receipt.", []);

    private static readonly EvalLabel PurchaseLabel = new("msg-x", EmailCategory.Purchases, new LabelFields(
        Merchant: "TiendaMax", Amount: 1_250_000m, Currency: "COP", Date: new DateOnly(2026, 8, 14), OrderId: "TM-2026-08812"));

    [Fact]
    public void Purchase_fields_are_compared_with_normalized_merchant_exact_amount_and_case_insensitive_order_id()
    {
        var extraction = new PurchaseData(
            new("  TIENDAMÁX ", "e"),
            new(1_250_000.00m, "e"),
            new("cop", "e"),
            new(new DateOnly(2026, 8, 14), "e"),
            new("tm-2026-08812", "e"));

        var row = MetricsCalculator.ToEmailResult(Result(EmailCategory.Purchases, extraction), PurchaseLabel);

        row.Fields.Should().BeEquivalentTo(new Dictionary<string, FieldOutcome>
        {
            ["merchant"] = FieldOutcome.Correct,
            ["amount"] = FieldOutcome.Correct,
            ["currency"] = FieldOutcome.Correct,
            ["date"] = FieldOutcome.Correct,
            ["orderId"] = FieldOutcome.Correct,
        });
        row.Reason.Should().Be("A receipt.");
    }

    [Fact]
    public void Wrong_and_null_purchase_fields_are_wrong_and_missing()
    {
        var extraction = new PurchaseData(new("TiendaMax", "e"), new(1_250_001m, "e"), new("USD", "e"), null, null);

        var row = MetricsCalculator.ToEmailResult(Result(EmailCategory.Purchases, extraction), PurchaseLabel);

        row.Fields["merchant"].Should().Be(FieldOutcome.Correct);
        row.Fields["amount"].Should().Be(FieldOutcome.Wrong);
        row.Fields["currency"].Should().Be(FieldOutcome.Wrong);
        row.Fields["date"].Should().Be(FieldOutcome.Missing);
        row.Fields["orderId"].Should().Be(FieldOutcome.Missing);
    }

    [Fact]
    public void Misclassified_or_unextracted_email_has_every_labeled_field_missing()
    {
        var row = MetricsCalculator.ToEmailResult(Result(EmailCategory.Other, null), PurchaseLabel);

        row.Fields.Values.Should().HaveCount(5).And.OnlyContain(f => f == FieldOutcome.Missing);
        row.Correct.Should().BeFalse();
    }

    [Fact]
    public void Statement_fields_are_compared_and_unlabeled_emails_have_no_fields()
    {
        var label = new EvalLabel("msg-x", EmailCategory.Financial, new LabelFields(Institution: "Banco Andino", Type: "alert", Period: "2026-08"));
        var extraction = new StatementData(new("banco andino", "e"), new("Alert", "e"), new("2026-09", "e"), null);

        var row = MetricsCalculator.ToEmailResult(Result(EmailCategory.Financial, extraction), label);

        row.Fields.Should().BeEquivalentTo(new Dictionary<string, FieldOutcome>
        {
            ["institution"] = FieldOutcome.Correct,
            ["type"] = FieldOutcome.Correct,
            ["period"] = FieldOutcome.Wrong,
        });
        MetricsCalculator.ToEmailResult(Result(EmailCategory.Other, null), new EvalLabel("msg-x", EmailCategory.Other))
            .Fields.Should().BeEmpty();
    }

    [Fact]
    public void Email_result_keeps_issue_codes_and_agent_calls_but_no_extracted_values()
    {
        var extraction = new PurchaseData(new("TiendaMax", "Total pagado en TiendaMax"), null, null, null, null);
        var validation = ValidationResult.From([new ValidationIssue(ValidationCodes.MissingField, "Amount", IssueSeverity.Error)]);
        var result = Result(EmailCategory.Purchases, extraction, validation) with
        {
            AgentCalls = [new AgentCall("purchase-extractor", TimeSpan.FromMilliseconds(1234.56), new TokenUsage(10, 2, 12), true)],
        };

        var row = MetricsCalculator.ToEmailResult(result, PurchaseLabel);

        row.Issues.Should().Equal(new ValidationIssue(ValidationCodes.MissingField, "Amount", IssueSeverity.Error));
        row.AgentCalls.Should().Equal(new AgentCallRecord("purchase-extractor", 1234.6, 10, 2, true));
        System.Text.Json.JsonSerializer.Serialize(row).Should().NotContain("Total pagado").And.NotContain("A receipt");
    }
}
