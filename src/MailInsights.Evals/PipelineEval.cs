using System.Globalization;
using MailInsights.Agents;
using MailInsights.Agents.Providers;
using MailInsights.Core;
using MailInsights.Core.Categories;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Rules;
using MailInsights.Core.Validation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace MailInsights.Evals;

/// <summary>
/// `pipeline` mode: a smoke run of the full EmailPipeline against a real model. Prints category counts, rules vs
/// LLM share, review reasons and tokens. Exits 0 with a message when the Llm settings are missing, so CI never
/// needs a key. Graded accuracy against labels.json is the `evals` mode (EvalsMode).
/// </summary>
public static class PipelineEval
{
    public static Task<int> RunAsync(
        IConfiguration configuration,
        IMailSource source,
        string fixturePath,
        TextWriter output,
        CancellationToken ct) =>
        RunAsync(configuration, source, fixturePath, output, PipelineReport.Summary, ct);

    public static async Task<int> RunAsync(
        IConfiguration configuration,
        IMailSource source,
        string fixturePath,
        TextWriter output,
        PipelineReport report,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(report);

        var (llm, exitCode) = await LlmSettingsCheck.LoadAsync(configuration, "Pipeline smoke run", output).ConfigureAwait(false);
        if (llm is null)
        {
            return exitCode;
        }

        var pipelineOptions = new PipelineOptions();
        configuration.GetSection(PipelineOptions.SectionName).Bind(pipelineOptions);

        using var loggerFactory = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning));
        using var clients = LlmProviders.For(llm).CreateClients(llm);
        var (categories, rules) = await EvalCategories.LoadDemoAsync(fixturePath, ct).ConfigureAwait(false);
        var version = PromptHash.PipelineVersion(categories);
        var pipeline = new EmailPipeline(
            source,
            categories,
            new RuleEngine(rules, categories),
            new ClassifierAgent(clients.Classifier, llm, categories, loggerFactory),
            new ExtractorAgent(clients.Extractor, llm, loggerFactory, promptVersion: version),
            new EvidenceValidator(TimeProvider.System),
            pipelineOptions,
            loggerFactory.CreateLogger<EmailPipeline>());

        await output.WriteLineAsync(
            $"Provider: {llm.Provider} (classifier {llm.ClassifierDeployment}, extractor {llm.ExtractorDeployment})")
            .ConfigureAwait(false);
        return await RunAsync(pipeline, categories, output, report, ct).ConfigureAwait(false);
    }

    public static Task<int> RunAsync(EmailPipeline pipeline, CategorySet categories, TextWriter output, CancellationToken ct) =>
        RunAsync(pipeline, categories, output, PipelineReport.Summary, ct);

    public static async Task<int> RunAsync(EmailPipeline pipeline, CategorySet categories, TextWriter output, PipelineReport report, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(report);
        var results = await pipeline.RunAsync(since: null, ct).ConfigureAwait(false);
        await output.WriteAsync(Format(Summarize(results, categories))).ConfigureAwait(false);
        if (report.Details)
        {
            await output.WriteAsync(Environment.NewLine + FormatDetails(results, categories, report.Labels)).ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// One line per email: id, expected vs actual category, source, confidence, review reasons and failing fields
    /// as "Field:Code". Never prints evidence, values or email content, so the output is safe to share.
    /// </summary>
    public static string FormatDetails(IReadOnlyList<PipelineResult> results, CategorySet categories, IReadOnlyDictionary<string, string>? labels)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(categories);
        labels ??= new Dictionary<string, string>();
        var c = CultureInfo.InvariantCulture;
        var w = new StringWriter(c);

        w.WriteLine("Per email (expected vs actual, source, confidence, review reasons, field issues):");
        var labeled = 0;
        var mismatches = 0;
        foreach (var r in results.OrderBy(r => r.EmailId, StringComparer.Ordinal))
        {
            var actual = EvalCategories.NameOf(categories, r.CategoryId);
            string verdict;
            if (labels.TryGetValue(r.EmailId, out var expected))
            {
                labeled++;
                if (string.Equals(expected, actual, StringComparison.Ordinal))
                {
                    verdict = "ok      ";
                }
                else
                {
                    mismatches++;
                    verdict = $"MISMATCH (expected {expected})";
                }
            }
            else
            {
                verdict = "unlabeled";
            }

            var line = $"  {r.EmailId,-10} {actual,-11} {verdict} {r.Source,-5} {r.Confidence.ToString("0.00", c)}";
            if (r.ReviewReasons.Count > 0)
            {
                line += "  review=[" + string.Join(", ", r.ReviewReasons) + "]";
            }

            var issues = FieldIssues(r).ToList();
            if (issues.Count > 0)
            {
                line += "  issues=[" + string.Join(", ", issues) + "]";
            }

            w.WriteLine(line);
        }

        w.WriteLine();
        w.WriteLine($"Category mismatches: {mismatches} of {labeled} labeled");

        var fieldCounts = results.SelectMany(FieldIssues)
            .GroupBy(i => i, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        if (fieldCounts.Count > 0)
        {
            w.WriteLine();
            w.WriteLine("Field issues (all emails):");
            foreach (var g in fieldCounts)
            {
                w.WriteLine($"  {g.Key,-40} {g.Count(),4}");
            }
        }

        return w.ToString();
    }

    private static IEnumerable<string> FieldIssues(PipelineResult r) =>
        r.Validation?.Issues.Select(i => i.Severity == IssueSeverity.Warning ? $"{i.Field}:{i.Code}(warning)" : $"{i.Field}:{i.Code}")
        ?? [];

    public static PipelineSummary Summarize(IReadOnlyList<PipelineResult> results, CategorySet categories)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(categories);

        var tokens = results.Aggregate(TokenUsage.Zero, (sum, r) => r.Tokens is null ? sum : sum + r.Tokens);
        return new PipelineSummary(
            results.Count,
            categories.Active.ToDictionary(c => c.Name, c => results.Count(r => r.CategoryId == c.Id), StringComparer.Ordinal),
            results.Count(r => r.Source == PipelineSources.Rules),
            results.Count(r => r.Source == PipelineSources.Llm),
            results.Count(r => r.NeedsReview),
            results.SelectMany(r => r.ReviewReasons)
                .GroupBy(r => r, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal),
            tokens);
    }

    public static string Format(PipelineSummary s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var c = CultureInfo.InvariantCulture;
        var w = new StringWriter(c);
        w.WriteLine($"Pipeline smoke run: {s.Total} emails");
        w.WriteLine();
        w.WriteLine("Categories:");
        foreach (var (category, count) in s.Categories)
        {
            w.WriteLine($"  {category,-12} {count,4}");
        }

        w.WriteLine();
        w.WriteLine($"Decided by rules: {s.ByRules,4} ({Percent(s.ByRules, s.Total)})");
        w.WriteLine($"Decided by LLM:   {s.ByLlm,4} ({Percent(s.ByLlm, s.Total)})");
        w.WriteLine();
        w.WriteLine($"Needs review: {s.NeedsReview}");
        foreach (var (reason, count) in s.ReviewReasons)
        {
            w.WriteLine($"  {reason,-36} {count,4}");
        }

        w.WriteLine();
        w.WriteLine($"Tokens: input {s.Tokens.InputTokens}, output {s.Tokens.OutputTokens}, total {s.Tokens.TotalTokens}");
        return w.ToString();
    }

    private static string Percent(int part, int total) =>
        total == 0 ? "0.0%" : (100.0 * part / total).ToString("0.0", CultureInfo.InvariantCulture) + "%";
}

public sealed record PipelineSummary(
    int Total,
    IReadOnlyDictionary<string, int> Categories,
    int ByRules,
    int ByLlm,
    int NeedsReview,
    IReadOnlyDictionary<string, int> ReviewReasons,
    TokenUsage Tokens);

/// <summary>What the pipeline mode prints: the summary always; per-email details when asked, with labels to compare.</summary>
public sealed record PipelineReport(bool Details, IReadOnlyDictionary<string, string>? Labels)
{
    public static PipelineReport Summary { get; } = new(false, null);
}
