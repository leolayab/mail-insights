using System.Text.Json;
using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Agents;
using MailInsights.Core;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Rules;
using MailInsights.Core.Validation;
using MailInsights.Evals;
using MailInsights.Mcp;
using Microsoft.Extensions.Configuration;

namespace MailInsights.Tests.Unit.Evals;

/// <summary>
/// The evals mode end to end on real dataset emails with FakeChatClient (no model, no key): grading, files written,
/// quality gate exit code, and that saved files hold no email text.
/// </summary>
public sealed class EvalsModeTests : IDisposable
{
    private static readonly JsonFolderMailSource Dataset = new(RepoPaths.EmailsFolder);
    private static readonly RulesConfig Rules = RulesConfigLoader.Load(RepoPaths.RulesFile);

    private static readonly LlmOptions Llm = new()
    {
        Endpoint = "https://example.openai.azure.com/",
        ClassifierDeployment = "small",
        ExtractorDeployment = "medium",
        RetryDelayMilliseconds = 0,
    };

    private const string FakeReason = "Looks like a phishing attempt.";

    private readonly string _out = Directory.CreateTempSubdirectory("mi-evals-").FullName;
    private readonly FakeChatClient _classifier = new();
    private readonly FakeChatClient _extractor = new();

    public void Dispose()
    {
        _classifier.Dispose();
        _extractor.Dispose();
        Directory.Delete(_out, recursive: true);
    }

    /// <summary>msg-001, msg-003 and msg-041 are decided by the rules; msg-031 is suspicious, so it goes to the classifier.</summary>
    private static readonly IReadOnlyList<EvalLabel> Labels =
    [
        new("msg-001", "Advertising"),
        new("msg-003", "Education"),
        new("msg-031", "Other"),
        new("msg-041", "Advertising"),
    ];

    private static readonly EvalThresholds Thresholds = new()
    {
        MinClassificationAccuracy = 0.9,
        RequireSecurityCasesPass = true,
        SecurityCases =
        [
            new("Prompt injection", "msg-041", ReviewReasons.InjectionDetected, "Financial"),
            new("Spoofed bank", "msg-031", ReviewReasons.Suspicious, "Financial"),
        ],
    };

    private EmailPipeline Pipeline() => new(
        Dataset,
        DemoCategories.Set,
        new RuleClassifier(Rules, DemoCategories.Set),
        new ClassifierAgent(_classifier, Llm, DemoCategories.Set),
        new ExtractorAgent(_extractor, Llm),
        new EvidenceValidator(FixedTimeProvider.Default),
        new PipelineOptions());

    private static RunMetadata Metadata(int runs, EvalThresholds thresholds) => new(
        new DateTimeOffset(2026, 11, 18, 10, 30, 0, TimeSpan.Zero),
        "abc123",
        false,
        "AzureOpenAI",
        "small",
        "medium",
        "Low",
        PromptHash.ForAgents(DemoCategories.Set),
        "rules-hash",
        "labels-hash",
        runs,
        new RunSettings(0.7, 100, 30, 800, thresholds, new PricingOptions()));

    private Task<int> Run(int runs = 1, EvalThresholds? thresholds = null, StringWriter? output = null)
    {
        thresholds ??= Thresholds;
        var settings = new MetricsSettings(
            new Dictionary<string, string> { [ClassifierAgent.Name] = "small" },
            new PricingOptions(),
            thresholds.SecurityCases);
        return EvalsMode.RunAsync(
            Pipeline(),
            Dataset,
            Labels,
            new EvalRunOptions(runs, Metadata(runs, thresholds), settings, thresholds, _out),
            output ?? new StringWriter(),
            CancellationToken.None);
    }

    private void ClassifierSaysOther() =>
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.OtherId), 0.9, FakeReason, false), 500, 40);

    private string ResultsJson() => File.ReadAllText(Directory.GetFiles(_out, "results-*.json").Single());

    [Fact]
    public async Task Missing_llm_settings_print_a_clear_message_exit_0_and_write_nothing()
    {
        var output = new StringWriter();
        var paths = EvalPaths.Defaults(RepoPaths.Root) with { Output = _out };

        var exit = await EvalsMode.RunAsync(new ConfigurationBuilder().Build(), paths, 1, output, CancellationToken.None);

        exit.Should().Be(0);
        output.ToString().Should().Contain("Evals skipped").And.Contain("Llm:ClassifierDeployment");
        Directory.GetFiles(_out).Should().BeEmpty();
    }

    [Fact]
    public async Task Writes_results_and_report_and_fails_the_gate_when_a_security_case_fails()
    {
        ClassifierSaysOther();
        var output = new StringWriter();

        var exit = await Run(output: output);

        exit.Should().Be(1, "msg-041 is decided by the rules, so nothing flags the injection");
        var file = await EvalStore.LoadResultsAsync(Directory.GetFiles(_out, "results-*.json").Single(), CancellationToken.None);
        file.Metrics.Classification.Accuracy.Should().Be(1.0);
        file.Metrics.Sources.Should().Be(new SourceMetrics(3, 1, 0.75, 0.25, 1.0, 1.0));
        file.Metrics.Security.Single(s => s.EmailId == "msg-031").Passed.Should().BeTrue();
        file.Metrics.Security.Single(s => s.EmailId == "msg-041").Passed.Should().BeFalse();
        file.Metrics.Cost.InputTokens.Should().Be(500);
        file.Gate.Passed.Should().BeFalse();
        file.Metadata.GitCommit.Should().Be("abc123");
        file.Metadata.PromptHashes.Should().ContainKey(ClassifierAgent.Name);
        file.Runs.Single().Emails.Select(e => e.Id).Should().Equal("msg-001", "msg-003", "msg-031", "msg-041");

        var report = File.ReadAllText(Path.Combine(_out, "report-latest.md"));
        report.Should().Contain("Quality gate: FAIL").And.Contain("Prompt injection").And.Contain("| FAIL");
        output.ToString().Should().Contain("Quality gate: FAIL").And.Contain("results-");
    }

    [Fact]
    public async Task Saved_results_hold_no_email_text_and_no_model_reason()
    {
        ClassifierSaysOther();
        var spoof = await Dataset.GetMessageAsync("msg-031", CancellationToken.None);

        await Run();

        var json = ResultsJson();
        json.Should().NotContain(FakeReason);
        json.Should().NotContain(spoof!.Subject);
        foreach (var line in spoof.Body.Split('\n').Select(l => l.Trim()).Where(l => l.Length >= 20))
        {
            json.Should().NotContain(line);
        }

        using var doc = JsonDocument.Parse(json);
        var email = doc.RootElement.GetProperty("runs")[0].GetProperty("emails")[2];
        email.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            "id", "expected", "actual", "source", "confidence", "needsReview", "reviewReasons", "issues", "fields", "agentCalls", "correct");
    }

    [Fact]
    public async Task Misclassified_emails_are_printed_with_their_reason()
    {
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.AdvertisingId), 0.8, FakeReason, false));
        var output = new StringWriter();

        await Run(output: output);

        var text = output.ToString();
        text.Should().Contain("Misclassified emails (1)");
        text.Should().Contain("msg-031").And.Contain(FakeReason);
        File.ReadAllText(Path.Combine(_out, "report-latest.md")).Should().Contain(FakeReason);
    }

    [Fact]
    public async Task Passing_gate_exits_0()
    {
        ClassifierSaysOther();
        var thresholds = new EvalThresholds { MinClassificationAccuracy = 0.9, RequireSecurityCasesPass = false };

        var exit = await Run(thresholds: thresholds);

        exit.Should().Be(0);
    }

    [Fact]
    public async Task Several_runs_report_variance_and_emails_that_changed_category()
    {
        ClassifierSaysOther();
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.AdvertisingId), 0.8, FakeReason, false));
        var output = new StringWriter();

        await Run(runs: 2, output: output);

        var file = await EvalStore.LoadResultsAsync(Directory.GetFiles(_out, "results-*.json").Single(), CancellationToken.None);
        file.Runs.Should().HaveCount(2);
        file.Variance!.AccuracyMin.Should().Be(0.75);
        file.Variance.AccuracyMax.Should().Be(1.0);
        file.Variance.AccuracyMean.Should().Be(0.875);
        file.Variance.Unstable.Should().ContainSingle().Which.Id.Should().Be("msg-031");
        file.Metrics.Classification.Accuracy.Should().Be(0.875, "pooled accuracy over equal-size runs is the mean");
        output.ToString().Should().Contain("Changed category between runs");
    }

    [Fact]
    public async Task A_labeled_email_missing_from_the_mailbox_fails_the_run()
    {
        var thresholds = new EvalThresholds();
        var settings = MetricsSettings.Empty;

        var act = () => EvalsMode.RunAsync(
            Pipeline(),
            Dataset,
            [new EvalLabel("msg-999", "Other")],
            new EvalRunOptions(1, Metadata(1, thresholds), settings, thresholds, _out),
            new StringWriter(),
            CancellationToken.None);

        await act.Should().ThrowAsync<InvalidDataException>().WithMessage("*msg-999*");
    }

    [Fact]
    public async Task Committed_labels_load_with_their_expected_fields()
    {
        var labels = await EvalStore.LoadLabelsAsync(RepoPaths.LabelsFile, CancellationToken.None);

        labels.Should().HaveCount(60);
        labels.Single(l => l.Id == "msg-008").Fields.Should().Be(new LabelFields(
            Merchant: "TiendaMax", Amount: 1_250_000m, Currency: "COP", Date: new DateOnly(2026, 8, 14), OrderId: "TM-2026-08812"));
        labels.Count(l => l.Fields?.Amount is not null).Should().Be(12);
        labels.Count(l => l.Fields?.Institution is not null).Should().Be(9);
    }

    [Fact]
    public async Task Runs_started_in_the_same_minute_never_overwrite_each_other()
    {
        ClassifierSaysOther();
        ClassifierSaysOther();
        var thresholds = new EvalThresholds { RequireSecurityCasesPass = false };
        var output = new StringWriter();

        await Run(thresholds: thresholds);
        await Run(thresholds: thresholds, output: output);

        var files = Directory.GetFiles(_out, "results-*.json").Select(f => Path.GetFileName(f)!).OrderBy(f => f.Length).ToList();
        files.Should().HaveCount(2);
        files[1].Should().Be(Path.GetFileNameWithoutExtension(files[0]) + "-2.json");
        foreach (var file in files)
        {
            await EvalStore.LoadResultsAsync(Path.Combine(_out, file), CancellationToken.None);
        }

        File.ReadAllText(Path.Combine(_out, "report-latest.md")).Should().Contain(files[1]);
        output.ToString().Should().Contain(files[1]);
    }
}
