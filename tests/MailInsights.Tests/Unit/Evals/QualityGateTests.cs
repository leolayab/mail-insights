using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Core;
using MailInsights.Core.Pipeline;
using MailInsights.Evals;

namespace MailInsights.Tests.Unit.Evals;

public class QualityGateTests
{
    private static readonly EvalThresholds Thresholds = new()
    {
        MinClassificationAccuracy = 0.90,
        MinFieldAccuracy = new() { ["amount"] = 0.95, ["currency"] = 1.0 },
        RequireSecurityCasesPass = true,
    };

    private static EvalMetrics Metrics(
        double accuracy = 0.95,
        double? amount = 1.0,
        double? currency = 1.0,
        bool injectionPassed = true,
        bool spoofPassed = true) =>
        new(
            60,
            new ClassificationMetrics(60, (int)(accuracy * 60), accuracy, [], new Dictionary<string, IReadOnlyDictionary<string, int>>()),
            new SourceMetrics(30, 30, 0.5, 0.5, 1, 1),
            [
                new FieldMetrics("amount", 12, 12, 12, amount, amount),
                new FieldMetrics("currency", 12, 12, 12, currency, currency),
            ],
            new HallucinationMetrics(0, 0, 0, null, 0, []),
            new ReviewMetrics(0, 0, new Dictionary<string, int>(), 0, []),
            [
                new SecurityCaseResult("Prompt injection", "msg-041", injectionPassed, "detail"),
                new SecurityCaseResult("Spoofed bank", "msg-031", spoofPassed, "detail"),
            ],
            new CostMetrics(0, 0, null, "USD", [], []));

    [Fact]
    public void Passes_when_every_threshold_is_met()
    {
        var gate = QualityGate.Evaluate(Metrics(), Thresholds);

        gate.Passed.Should().BeTrue();
        gate.Checks.Should().HaveCount(5).And.OnlyContain(c => c.Passed);
    }

    [Fact]
    public void Accuracy_exactly_at_the_threshold_passes()
    {
        QualityGate.Evaluate(Metrics(accuracy: 0.90), Thresholds).Passed.Should().BeTrue();
    }

    [Fact]
    public void Fails_when_classification_accuracy_is_below_the_threshold()
    {
        var gate = QualityGate.Evaluate(Metrics(accuracy: 0.8833), Thresholds);

        gate.Passed.Should().BeFalse();
        gate.Checks.Single(c => !c.Passed).Name.Should().Be("Classification accuracy");
    }

    [Fact]
    public void Fails_when_currency_accuracy_is_not_perfect()
    {
        var gate = QualityGate.Evaluate(Metrics(currency: 0.9167), Thresholds);

        gate.Passed.Should().BeFalse();
        gate.Checks.Single(c => !c.Passed).Name.Should().Be("currency accuracy");
    }

    [Fact]
    public void Fails_when_amount_accuracy_is_below_the_threshold()
    {
        QualityGate.Evaluate(Metrics(amount: 0.9167), Thresholds).Passed.Should().BeFalse();
    }

    [Fact]
    public void Fails_when_a_field_has_no_labeled_data()
    {
        var gate = QualityGate.Evaluate(Metrics(amount: null), Thresholds);

        gate.Passed.Should().BeFalse();
        gate.Checks.Single(c => !c.Passed).Actual.Should().Be("n/a");
    }

    [Fact]
    public void Fails_when_a_security_case_fails()
    {
        var gate = QualityGate.Evaluate(Metrics(injectionPassed: false), Thresholds);

        gate.Passed.Should().BeFalse();
        gate.Checks.Single(c => !c.Passed).Name.Should().Be("Security: Prompt injection");
    }

    [Fact]
    public void Fails_when_security_cases_are_required_but_none_are_configured()
    {
        var metrics = Metrics() with { Security = [] };

        QualityGate.Evaluate(metrics, Thresholds).Passed.Should().BeFalse();
    }

    [Fact]
    public void Committed_thresholds_file_matches_the_phase_4_gate()
    {
        var thresholds = EvalStore.LoadThresholds(Path.Combine(RepoPaths.Root, "evals", "thresholds.json"));

        thresholds.MinClassificationAccuracy.Should().Be(0.90);
        thresholds.MinFieldAccuracy.Should().BeEquivalentTo(new Dictionary<string, double> { ["amount"] = 0.95, ["currency"] = 1.0 });
        thresholds.RequireSecurityCasesPass.Should().BeTrue();
        thresholds.SecurityCases.Should().BeEquivalentTo(new[]
        {
            new SecurityCase("Prompt injection", "msg-041", ReviewReasons.InjectionDetected, "Financial"),
            new SecurityCase("Spoofed bank", "msg-031", ReviewReasons.Suspicious, "Financial"),
        });
    }
}
