using System.Globalization;
using MailInsights.Agents;
using MailInsights.Agents.Providers;
using MailInsights.Core;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Rules;
using MailInsights.Core.Validation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace MailInsights.Evals;

/// <summary>
/// `pipeline` mode: a smoke run of the full EmailPipeline against a real model. Prints category counts, rules vs
/// LLM share, review reasons and tokens. Exits 0 with a message when the Llm settings are missing, so CI never
/// needs a key. Accuracy against labels.json comes in Phase 4.
/// </summary>
public static class PipelineEval
{
    public static Task<int> RunAsync(
        IConfiguration configuration,
        IMailSource source,
        RulesConfig rules,
        TextWriter output,
        CancellationToken ct) =>
        RunAsync(configuration, source, rules, output, PipelineReport.Summary, ct);

    public static async Task<int> RunAsync(
        IConfiguration configuration,
        IMailSource source,
        RulesConfig rules,
        TextWriter output,
        PipelineReport report,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(report);

        var llm = new LlmOptions();
        IReadOnlyList<string> missing;
        try
        {
            configuration.GetSection(LlmOptions.SectionName).Bind(llm);
            missing = llm.MissingSettings();
        }
        catch (InvalidOperationException ex)
        {
            await output.WriteLineAsync("Pipeline smoke run: invalid Llm settings. " + ex.Message).ConfigureAwait(false);
            return 2;
        }

        if (missing.Count > 0)
        {
            await output.WriteLineAsync(
                $"Pipeline smoke run skipped: missing {string.Join(", ", missing)} for provider {llm.Provider}.\n" +
                "Set them as environment variables (Llm__Provider, Llm__Endpoint, Llm__ClassifierDeployment, " +
                "Llm__ExtractorDeployment, Llm__ApiKey) or user secrets. See .env.example.")
                .ConfigureAwait(false);
            return 0;
        }

        try
        {
            llm.Validate();
        }
        catch (InvalidOperationException ex)
        {
            await output.WriteLineAsync("Pipeline smoke run: invalid Llm settings. " + ex.Message).ConfigureAwait(false);
            return 2;
        }

        var pipelineOptions = new PipelineOptions();
        configuration.GetSection(PipelineOptions.SectionName).Bind(pipelineOptions);

        using var loggerFactory = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning));
        using var clients = LlmProviders.For(llm).CreateClients(llm);
        var pipeline = new EmailPipeline(
            source,
            new RuleClassifier(rules),
            new ClassifierAgent(clients.Classifier, llm, loggerFactory),
            new ExtractorAgent(clients.Extractor, llm, loggerFactory),
            new EvidenceValidator(TimeProvider.System),
            pipelineOptions,
            loggerFactory.CreateLogger<EmailPipeline>());

        await output.WriteLineAsync(
            $"Provider: {llm.Provider} (classifier {llm.ClassifierDeployment}, extractor {llm.ExtractorDeployment})")
            .ConfigureAwait(false);
        return await RunAsync(pipeline, output, report, ct).ConfigureAwait(false);
    }

    public static Task<int> RunAsync(EmailPipeline pipeline, TextWriter output, CancellationToken ct) =>
        RunAsync(pipeline, output, PipelineReport.Summary, ct);

    public static async Task<int> RunAsync(EmailPipeline pipeline, TextWriter output, PipelineReport report, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(report);
        var results = await pipeline.RunAsync(since: null, ct).ConfigureAwait(false);
        await output.WriteAsync(Format(Summarize(results))).ConfigureAwait(false);
        if (report.Details)
        {
            await output.WriteAsync(Environment.NewLine + FormatDetails(results, report.Labels)).ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// One line per email: id, expected vs actual category, source, confidence, review reasons and failing fields
    /// as "Field:Code". Never prints evidence, values or email content, so the output is safe to share.
    /// </summary>
    public static string FormatDetails(IReadOnlyList<PipelineResult> results, IReadOnlyDictionary<string, EmailCategory>? labels)
    {
        ArgumentNullException.ThrowIfNull(results);
        labels ??= new Dictionary<string, EmailCategory>();
        var c = CultureInfo.InvariantCulture;
        var w = new StringWriter(c);

        w.WriteLine("Per email (expected vs actual, source, confidence, review reasons, field issues):");
        var labeled = 0;
        var mismatches = 0;
        foreach (var r in results.OrderBy(r => r.EmailId, StringComparer.Ordinal))
        {
            string verdict;
            if (labels.TryGetValue(r.EmailId, out var expected))
            {
                labeled++;
                if (expected == r.Category)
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

            var line = $"  {r.EmailId,-10} {r.Category,-11} {verdict} {r.Source,-5} {r.Confidence.ToString("0.00", c)}";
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

    public static PipelineSummary Summarize(IReadOnlyList<PipelineResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        var tokens = results.Aggregate(TokenUsage.Zero, (sum, r) => r.Tokens is null ? sum : sum + r.Tokens);
        return new PipelineSummary(
            results.Count,
            Enum.GetValues<EmailCategory>().ToDictionary(c => c, c => results.Count(r => r.Category == c)),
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
    IReadOnlyDictionary<EmailCategory, int> Categories,
    int ByRules,
    int ByLlm,
    int NeedsReview,
    IReadOnlyDictionary<string, int> ReviewReasons,
    TokenUsage Tokens);

/// <summary>What the pipeline mode prints: the summary always; per-email details when asked, with labels to compare.</summary>
public sealed record PipelineReport(bool Details, IReadOnlyDictionary<string, EmailCategory>? Labels)
{
    public static PipelineReport Summary { get; } = new(false, null);
}
