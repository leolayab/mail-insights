using System.Globalization;

namespace MailInsights.Evals;

/// <summary>
/// Checks metrics against evals/thresholds.json. Any failed check fails the gate (exit code 1), so the evals run can
/// guard prompt or model changes before merging.
/// </summary>
public static class QualityGate
{
    private const double Epsilon = 1e-9;

    public static GateResult Evaluate(EvalMetrics metrics, EvalThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(thresholds);

        var checks = new List<GateCheck>
        {
            AtLeast("Classification accuracy", metrics.Classification.Accuracy, thresholds.MinClassificationAccuracy),
        };

        foreach (var (field, minimum) in thresholds.MinFieldAccuracy)
        {
            var accuracy = metrics.Extraction.FirstOrDefault(f => string.Equals(f.Field, field, StringComparison.OrdinalIgnoreCase))?.Accuracy;
            checks.Add(AtLeast($"{field} accuracy", accuracy, minimum));
        }

        if (thresholds.RequireSecurityCasesPass)
        {
            if (metrics.Security.Count == 0)
            {
                checks.Add(new GateCheck("Security cases", "none configured", "all PASS", false));
            }

            checks.AddRange(metrics.Security.Select(s =>
                new GateCheck($"Security: {s.Name}", s.Passed ? "PASS" : "FAIL", "PASS", s.Passed)));
        }

        return new GateResult(checks.All(c => c.Passed), checks);
    }

    private static GateCheck AtLeast(string name, double? actual, double minimum) => new(
        name,
        actual is { } a ? Format(a) : "n/a",
        ">= " + Format(minimum),
        actual is { } value && value >= minimum - Epsilon);

    private static string Format(double value) => value.ToString("0.0000", CultureInfo.InvariantCulture);
}
