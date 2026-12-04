using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MailInsights.Core;
using MailInsights.Core.Categories;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Rules;

namespace MailInsights.Evals;

/// <summary>
/// `rules` mode: clean and classify every labeled email with the deterministic rules, compare with labels.json,
/// print coverage, precision and misclassifications, and save evals/rules-{yyyyMMdd-HHmm}.json.
/// Exit code 1 when precision on classified emails is below 100%.
/// </summary>
public static class RulesEval
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <param name="fixturePath">The demo configuration (data/demo/demo-config.json), seeded into a temporary database.</param>
    public static async Task<int> RunAsync(IMailSource source, string fixturePath, string labelsPath, string outputFolder, CancellationToken ct)
    {
        var labels = await LoadLabelsAsync(labelsPath, ct).ConfigureAwait(false);
        var demo = await EvalCategories.LoadDemoAsync(fixturePath, ct).ConfigureAwait(false);
        EvalCategories.RequireKnown(demo.Categories, labels.Values);
        var report = await EvaluateAsync(source, demo.Rules, demo.Categories, labels, ct).ConfigureAwait(false);
        Print(report);

        Directory.CreateDirectory(outputFolder);
        var file = Path.Combine(outputFolder, $"rules-{DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}.json");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(report, JsonOptions) + "\n", ct).ConfigureAwait(false);
        Console.WriteLine($"\nSaved {file}");

        return report.Precision < 1.0 ? 1 : 0;
    }

    /// <summary>
    /// Classifies every labeled email, fetched one by one by id (the list endpoint is paged and capped).
    /// A labeled id that the mailbox does not have fails the run instead of silently shrinking the report.
    /// </summary>
    public static async Task<RulesReport> EvaluateAsync(
        IMailSource source,
        RuleConfig config,
        CategorySet categories,
        IReadOnlyDictionary<string, string> labels,
        CancellationToken ct)
    {
        var classifier = new RuleEngine(config, categories);
        var rows = new List<EmailResult>();
        var missing = new List<string>();
        foreach (var (id, expected) in labels.OrderBy(l => l.Key, StringComparer.Ordinal))
        {
            var message = await source.GetMessageAsync(id, ct).ConfigureAwait(false);
            if (message is null)
            {
                missing.Add(id);
                continue;
            }

            var result = classifier.Classify(EmailCleaner.Clean(message));
            var predicted = result.CategoryId is { } categoryId ? EvalCategories.NameOf(categories, categoryId) : null;
            rows.Add(new EmailResult(message.Id, expected, predicted, Math.Round(result.Confidence, 4), result.Suspicious, result.MatchedRules));
        }

        if (missing.Count > 0)
        {
            throw new InvalidDataException($"Labeled emails not found in the mailbox: {string.Join(", ", missing)}");
        }

        return BuildReport(rows);
    }

    public static RulesReport BuildReport(IReadOnlyList<EmailResult> rows)
    {
        var classified = rows.Where(r => r.Predicted is not null).ToList();
        var correct = classified.Count(r => r.Predicted == r.Expected);

        var perCategory = EvalCategories.Ordered(rows.Select(r => r.Expected).Concat(rows.Select(r => r.Predicted)).OfType<string>())
            .Select(c =>
            {
                var predictedAs = classified.Where(r => r.Predicted == c).ToList();
                var labeled = rows.Count(r => r.Expected == c);
                var hits = predictedAs.Count(r => r.Expected == c);
                return new CategoryStats(
                    c,
                    labeled,
                    predictedAs.Count,
                    hits,
                    predictedAs.Count == 0 ? null : Ratio(hits, predictedAs.Count),
                    labeled == 0 ? 0 : Ratio(hits, labeled));
            })
            .ToList();

        return new RulesReport(
            DateTimeOffset.Now,
            rows.Count,
            classified.Count,
            Ratio(classified.Count, rows.Count),
            classified.Count == 0 ? 1.0 : Ratio(correct, classified.Count),
            rows.Count(r => r.Suspicious),
            perCategory,
            classified.Where(r => r.Predicted != r.Expected).ToList(),
            rows);
    }

    private static void Print(RulesReport report)
    {
        Console.WriteLine("Rules report");
        Console.WriteLine($"  Emails:     {report.Total}");
        Console.WriteLine($"  Classified: {report.Classified} (coverage {Percent(report.Coverage)})");
        Console.WriteLine($"  Precision:  {Percent(report.Precision)}");
        Console.WriteLine($"  Suspicious: {report.SuspiciousCount}");
        Console.WriteLine();
        Console.WriteLine($"  {"Category",-12} {"Labeled",8} {"Classified",11} {"Correct",8} {"Precision",10} {"Recall",8}");
        foreach (var c in report.PerCategory)
        {
            var precision = c.Precision is { } p ? Percent(p) : "-";
            Console.WriteLine($"  {c.Category,-12} {c.Labeled,8} {c.Classified,11} {c.Correct,8} {precision,10} {Percent(c.Recall),8}");
        }

        Console.WriteLine();
        if (report.Misclassified.Count == 0)
        {
            Console.WriteLine("  Misclassified: none");
        }
        else
        {
            Console.WriteLine("  Misclassified:");
            foreach (var r in report.Misclassified)
            {
                Console.WriteLine($"    {r.Id}: expected {r.Expected?.ToString() ?? "?"}, got {r.Predicted} ({r.Confidence:0.###})");
                foreach (var rule in r.MatchedRules)
                {
                    Console.WriteLine($"      - {rule}");
                }
            }
        }

        var suspicious = report.Results.Where(r => r.Suspicious).Select(r => r.Id).ToList();
        if (suspicious.Count > 0)
        {
            Console.WriteLine($"  Suspicious: {string.Join(", ", suspicious)}");
        }
    }

    public static async Task<Dictionary<string, string>> LoadLabelsAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var labels = await JsonSerializer.DeserializeAsync<List<Label>>(stream, JsonOptions, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException($"No labels in {path}");
        return labels.ToDictionary(l => l.Id, l => l.ExpectedCategory, StringComparer.Ordinal);
    }

    private static double Ratio(int part, int whole) => whole == 0 ? 0 : Math.Round((double)part / whole, 4);

    private static string Percent(double value) => value.ToString("0.0%", CultureInfo.InvariantCulture);

    private sealed record Label(string Id, string ExpectedCategory);
}

public sealed record EmailResult(
    string Id,
    string? Expected,
    string? Predicted,
    double Confidence,
    bool Suspicious,
    IReadOnlyList<string> MatchedRules);

public sealed record CategoryStats(
    string Category,
    int Labeled,
    int Classified,
    int Correct,
    double? Precision,
    double Recall);

public sealed record RulesReport(
    DateTimeOffset GeneratedAt,
    int Total,
    int Classified,
    double Coverage,
    double Precision,
    int SuspiciousCount,
    IReadOnlyList<CategoryStats> PerCategory,
    IReadOnlyList<EmailResult> Misclassified,
    IReadOnlyList<EmailResult> Results);
