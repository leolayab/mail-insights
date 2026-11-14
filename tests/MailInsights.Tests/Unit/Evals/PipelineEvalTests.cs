using FluentAssertions;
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

public class PipelineEvalTests
{
    private static readonly RulesConfig Rules = RulesConfigLoader.Load(RepoPaths.RulesFile);

    [Fact]
    public async Task Missing_llm_settings_print_a_clear_message_and_exit_0()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Llm:Endpoint"] = "https://x.openai.azure.com/" })
            .Build();
        var output = new StringWriter();

        var exit = await PipelineEval.RunAsync(configuration, new JsonFolderMailSource(RepoPaths.EmailsFolder), Rules, output, CancellationToken.None);

        exit.Should().Be(0);
        output.ToString().Should().Contain("skipped")
            .And.Contain("Llm:ClassifierDeployment")
            .And.Contain("Llm:ExtractorDeployment")
            .And.NotContain("Llm:Endpoint,");
    }

    [Fact]
    public async Task Missing_claude_settings_name_the_provider_and_exit_0()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Llm:Provider"] = "Anthropic",
                ["Llm:ApiKey"] = "test-key",
            })
            .Build();
        var output = new StringWriter();

        var exit = await PipelineEval.RunAsync(configuration, new JsonFolderMailSource(RepoPaths.EmailsFolder), Rules, output, CancellationToken.None);

        exit.Should().Be(0);
        output.ToString().Should().Contain("for provider Anthropic")
            .And.Contain("Llm:ClassifierDeployment")
            .And.NotContain("Llm:Endpoint");
    }

    [Fact]
    public async Task Unknown_provider_exits_2()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Llm:Provider"] = "SomethingElse" })
            .Build();
        var output = new StringWriter();

        var exit = await PipelineEval.RunAsync(configuration, new JsonFolderMailSource(RepoPaths.EmailsFolder), Rules, output, CancellationToken.None);

        exit.Should().Be(2);
        output.ToString().Should().Contain("invalid Llm settings");
    }

    [Fact]
    public async Task Invalid_llm_settings_exit_2()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Llm:Endpoint"] = "http://insecure.example/",
                ["Llm:ClassifierDeployment"] = "a",
                ["Llm:ExtractorDeployment"] = "b",
            })
            .Build();
        var output = new StringWriter();

        var exit = await PipelineEval.RunAsync(configuration, new JsonFolderMailSource(RepoPaths.EmailsFolder), Rules, output, CancellationToken.None);

        exit.Should().Be(2);
        output.ToString().Should().Contain("https");
    }

    [Fact]
    public void Summary_counts_categories_sources_review_reasons_and_tokens()
    {
        PipelineResult Result(string id, EmailCategory category, string source, TokenUsage? tokens, params string[] reasons) =>
            new(id, category, source, 0.9, [], null, null, reasons.Length > 0, reasons, tokens);

        var summary = PipelineEval.Summarize(
        [
            Result("1", EmailCategory.Advertising, PipelineSources.Rules, null),
            Result("2", EmailCategory.Purchases, PipelineSources.Rules, new TokenUsage(500, 100, 600), ReviewReasons.DuplicateOrder),
            Result("3", EmailCategory.Other, PipelineSources.Llm, new TokenUsage(300, 20, 320), ReviewReasons.Suspicious, ReviewReasons.FinancialDowngraded),
            Result("4", EmailCategory.Other, PipelineSources.Llm, new TokenUsage(200, 10, 210), ReviewReasons.Suspicious),
        ]);

        summary.Total.Should().Be(4);
        summary.Categories[EmailCategory.Other].Should().Be(2);
        summary.Categories[EmailCategory.Financial].Should().Be(0);
        summary.ByRules.Should().Be(2);
        summary.ByLlm.Should().Be(2);
        summary.NeedsReview.Should().Be(3);
        summary.ReviewReasons.Should().Equal(new Dictionary<string, int>
        {
            [ReviewReasons.Suspicious] = 2,
            [ReviewReasons.DuplicateOrder] = 1,
            [ReviewReasons.FinancialDowngraded] = 1,
        });
        summary.Tokens.Should().Be(new TokenUsage(1000, 130, 1130));

        var text = PipelineEval.Format(summary);
        text.Should().Contain("Pipeline smoke run: 4 emails")
            .And.Contain("Decided by rules:    2 (50.0%)")
            .And.Contain("Needs review: 3")
            .And.Contain("Tokens: input 1000, output 130, total 1130");
    }

    [Fact]
    public async Task Runs_the_pipeline_and_prints_the_summary()
    {
        var folder = Directory.CreateTempSubdirectory("mi-pipeline-eval-").FullName;
        try
        {
            TestEmails.Write(folder, "a", new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero));
            using var classifier = new FakeChatClient().ReturnsJson(new ClassificationResult(EmailCategory.Other, 0.9, "Hello.", false), 70, 7);
            using var extractor = new FakeChatClient();
            var llm = new LlmOptions { Endpoint = "https://x/", ClassifierDeployment = "a", ExtractorDeployment = "b" };
            var pipeline = new EmailPipeline(
                new JsonFolderMailSource(folder),
                new RuleClassifier(Rules),
                new ClassifierAgent(classifier, llm),
                new ExtractorAgent(extractor, llm),
                new EvidenceValidator(FixedTimeProvider.Default),
                new PipelineOptions());
            var output = new StringWriter();

            var exit = await PipelineEval.RunAsync(pipeline, output, CancellationToken.None);

            exit.Should().Be(0);
            output.ToString().Should().Contain("Pipeline smoke run: 1 emails")
                .And.Contain("Decided by LLM:      1 (100.0%)")
                .And.Contain("total 77");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
