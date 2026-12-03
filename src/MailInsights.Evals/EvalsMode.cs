using System.Globalization;
using MailInsights.Agents;
using MailInsights.Agents.Providers;
using MailInsights.Core.Categories;
using MailInsights.Core;
using MailInsights.Core.Rules;
using MailInsights.Core.Validation;
using MailInsights.Mcp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace MailInsights.Evals;

/// <summary>Files the evals mode reads and the folder it writes to.</summary>
public sealed record EvalPaths(string Root, string Data, string Rules, string Labels, string Thresholds, string Output)
{
    public static EvalPaths Defaults(string root) => new(
        root,
        Path.Combine(root, "data", "emails"),
        Path.Combine(root, "config", "rules.json"),
        Path.Combine(root, "data", "labels.json"),
        Path.Combine(root, "evals", "thresholds.json"),
        Path.Combine(root, "evals"));

    /// <summary>
    /// An input file given on the command line: as given when it exists from <paramref name="currentFolder"/>,
    /// otherwise relative to the repo root (in Docker the app runs from /app while files live under /repo).
    /// A file found in neither place resolves to the current folder, so the error names what was typed.
    /// </summary>
    public static string ResolveInput(string path, string currentFolder, string? root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fromCurrent = Path.GetFullPath(path, currentFolder);
        if (File.Exists(fromCurrent) || Path.IsPathRooted(path) || root is null)
        {
            return fromCurrent;
        }

        var fromRoot = Path.GetFullPath(path, root);
        return File.Exists(fromRoot) ? fromRoot : fromCurrent;
    }
}

public sealed record EvalRunOptions(int Runs, RunMetadata Metadata, MetricsSettings Settings, EvalThresholds Thresholds, string OutputFolder)
{
    /// <summary>The categories the pipeline ran with (the demo set from a temporary database), to name result ids.</summary>
    public CategorySet Categories { get; init; } = DemoCategories.Set;
}

/// <summary>
/// `evals` mode: every labeled email through EmailPipeline with the real model, N times; deterministic grading against
/// labels.json; evals/results-{yyyyMMdd-HHmm}.json and evals/report-latest.md; exit code 1 when the quality gate fails.
/// Skips with exit code 0 when the Llm settings are missing.
/// </summary>
public static class EvalsMode
{
    public const string ResultsPrefix = "results-";
    public const string ReportFile = "report-latest.md";

    public static async Task<int> RunAsync(IConfiguration configuration, EvalPaths paths, int runs, TextWriter output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentOutOfRangeException.ThrowIfLessThan(runs, 1);

        var (llm, exitCode) = await LlmSettingsCheck.LoadAsync(configuration, "Evals", output).ConfigureAwait(false);
        if (llm is null)
        {
            return exitCode;
        }

        var thresholds = EvalStore.LoadThresholds(paths.Thresholds);
        var labels = await EvalStore.LoadLabelsAsync(paths.Labels, ct).ConfigureAwait(false);
        var rules = await RulesConfigLoader.LoadAsync(paths.Rules, ct).ConfigureAwait(false);
        var categories = await EvalCategories.LoadDemoAsync(ct).ConfigureAwait(false);
        EvalCategories.RequireKnown(categories, labels.Select(l => l.ExpectedCategory));

        var pipelineOptions = new PipelineOptions();
        configuration.GetSection(PipelineOptions.SectionName).Bind(pipelineOptions);

        // Every labeled email must be processed in one batch; the cap exists for real mailboxes, not for the dataset.
        pipelineOptions.MaxEmailsPerRun = Math.Max(pipelineOptions.MaxEmailsPerRun, labels.Count);

        var pricing = new PricingOptions();
        configuration.GetSection(PricingOptions.SectionName).Bind(pricing);

        var metadata = await RunMetadataFactory.CreateAsync(llm, pipelineOptions, thresholds, pricing, paths, runs, categories, DateTimeOffset.Now, ct)
            .ConfigureAwait(false);
        var settings = new MetricsSettings(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ClassifierAgent.Name] = llm.ClassifierDeployment!,
                [ExtractorAgent.PurchaseName] = llm.ExtractorDeployment!,
                [ExtractorAgent.StatementName] = llm.ExtractorDeployment!,
            },
            pricing,
            thresholds.SecurityCases);

        var source = new JsonFolderMailSource(paths.Data);
        using var loggerFactory = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning));
        using var clients = LlmProviders.For(llm).CreateClients(llm);
        var pipeline = new EmailPipeline(
            source,
            categories,
            new RuleClassifier(rules, categories),
            new ClassifierAgent(clients.Classifier, llm, categories, loggerFactory),
            new ExtractorAgent(clients.Extractor, llm, loggerFactory, promptVersion: PromptHash.PipelineVersion(categories)),
            new EvidenceValidator(TimeProvider.System),
            pipelineOptions,
            loggerFactory.CreateLogger<EmailPipeline>());

        await output.WriteLineAsync(
            $"Evals: {labels.Count} emails x {runs} run(s), provider {llm.Provider} (classifier {llm.ClassifierDeployment}, extractor {llm.ExtractorDeployment})")
            .ConfigureAwait(false);
        return await RunAsync(pipeline, source, labels, new EvalRunOptions(runs, metadata, settings, thresholds, paths.Output) { Categories = categories }, output, ct)
            .ConfigureAwait(false);
    }

    public static async Task<int> RunAsync(
        EmailPipeline pipeline,
        IMailSource source,
        IReadOnlyList<EvalLabel> labels,
        EvalRunOptions options,
        TextWriter output,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);

        var messages = await LoadLabeledAsync(source, labels, ct).ConfigureAwait(false);
        var c = CultureInfo.InvariantCulture;

        var runs = new List<EvalRunRecord>(options.Runs);
        for (var run = 1; run <= options.Runs; run++)
        {
            var results = (await pipeline.ProcessAsync(messages, ct).ConfigureAwait(false))
                .ToDictionary(r => r.EmailId, StringComparer.Ordinal);
            var rows = labels
                .OrderBy(l => l.Id, StringComparer.Ordinal)
                .Select(l => results.TryGetValue(l.Id, out var r)
                    ? MetricsCalculator.ToEmailResult(r, l, options.Categories)
                    : throw new InvalidDataException($"The pipeline returned no result for {l.Id}."))
                .ToList();
            var accuracy = MetricsCalculator.Calculate(rows, MetricsSettings.Empty).Classification.Accuracy;
            runs.Add(new EvalRunRecord(run, accuracy, rows));
            await output.WriteLineAsync($"Run {run}/{options.Runs}: accuracy {accuracy.ToString("0.0%", c)}").ConfigureAwait(false);
        }

        var metrics = MetricsCalculator.Calculate(runs.SelectMany(r => r.Emails).ToList(), options.Settings);
        var gate = QualityGate.Evaluate(metrics, options.Thresholds);
        var file = new EvalResultsFile(
            EvalResultsFile.CurrentSchemaVersion,
            options.Metadata,
            metrics,
            MetricsCalculator.Variance(runs),
            gate,
            runs);

        // Results are never overwritten (a same-minute run gets a -2 suffix); report-latest.md always is.
        var stamp = options.Metadata.StartedAt.ToLocalTime().ToString("yyyyMMdd-HHmm", c);
        var resultsPath = await EvalStore.SaveNewResultsAsync(options.OutputFolder, ResultsPrefix + stamp, file, ct).ConfigureAwait(false);
        var reportPath = Path.Combine(options.OutputFolder, ReportFile);
        var report = EvalReport.Markdown(file, Path.GetFileName(resultsPath));
        await File.WriteAllTextAsync(reportPath, report, ct).ConfigureAwait(false);

        await output.WriteLineAsync().ConfigureAwait(false);
        await output.WriteAsync(report).ConfigureAwait(false);
        await output.WriteLineAsync().ConfigureAwait(false);
        await output.WriteLineAsync($"Saved {resultsPath}").ConfigureAwait(false);
        await output.WriteLineAsync($"Saved {reportPath}").ConfigureAwait(false);
        await output.WriteLineAsync($"Quality gate: {(gate.Passed ? "PASS" : "FAIL")}").ConfigureAwait(false);
        return gate.Passed ? 0 : 1;
    }

    /// <summary>Fetches every labeled email by id (the list endpoint is paged and capped). A missing one fails the run.</summary>
    private static async Task<List<EmailMessage>> LoadLabeledAsync(IMailSource source, IReadOnlyList<EvalLabel> labels, CancellationToken ct)
    {
        var messages = new List<EmailMessage>(labels.Count);
        var missing = new List<string>();
        foreach (var label in labels.OrderBy(l => l.Id, StringComparer.Ordinal))
        {
            var message = await source.GetMessageAsync(label.Id, ct).ConfigureAwait(false);
            if (message is null)
            {
                missing.Add(label.Id);
            }
            else
            {
                messages.Add(message);
            }
        }

        return missing.Count == 0
            ? messages
            : throw new InvalidDataException($"Labeled emails not found in the mailbox: {string.Join(", ", missing)}");
    }
}
