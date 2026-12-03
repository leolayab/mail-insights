using FluentAssertions;
using MailInsights.Agents;
using MailInsights.Api.Pipeline;
using MailInsights.Api.Telemetry;
using MailInsights.Core.Categories;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Rules;
using MailInsights.Mcp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MailInsights.Tests.Unit.Api;

/// <summary>
/// The demo rules (config/rules.json, keyed by category name) apply only to the demo mailbox. Real mailboxes keep the
/// trusted-sender and spoofing checks but never get keyword or sender weights, so a real category that happens to be
/// called like a demo one never inherits fictional rules.
/// </summary>
public class PipelineFactoryTests
{
    private static readonly JsonFolderMailSource Dataset = new(RepoPaths.EmailsFolder);

    private static PipelineFactory Factory() => new(
        AgentClients.RulesOnly(),
        RulesConfigLoader.Load(RepoPaths.RulesFile),
        Options.Create(new PipelineOptions()),
        NullLoggerFactory.Instance,
        FixedTimeProvider.Default,
        new AgentTelemetrySettings(false),
        Options.Create(new PricingOptions()));

    private static async Task<PipelineResult> Run(bool demoMailbox, string id)
    {
        var message = await Dataset.GetMessageAsync(id, CancellationToken.None) ?? throw new InvalidOperationException(id);
        var pipeline = Factory().Create(Dataset, DemoCategories.Set, demoMailbox);
        return (await pipeline.ProcessAsync([message], CancellationToken.None)).Single();
    }

    [Fact]
    public async Task The_demo_mailbox_is_decided_by_the_demo_rules()
    {
        var result = await Run(demoMailbox: true, "msg-008");

        result.Source.Should().Be(PipelineSources.Rules);
        result.CategoryId.Should().Be(DemoCategories.PurchasesId);
    }

    [Fact]
    public async Task A_real_mailbox_is_never_decided_by_the_demo_rules()
    {
        var result = await Run(demoMailbox: false, "msg-008");

        result.Source.Should().Be(PipelineSources.Llm, "with no rules for the category, the model decides");
        result.MatchedRules.Should().NotContain(r => r.StartsWith("subject:", StringComparison.Ordinal) || r.StartsWith("body:", StringComparison.Ordinal) || r.StartsWith("kind:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_real_mailbox_keeps_the_spoofing_check()
    {
        var result = await Run(demoMailbox: false, "msg-031");

        result.ReviewReasons.Should().Contain(ReviewReasons.Suspicious);
    }
}
