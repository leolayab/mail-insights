using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Agents;
using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Extraction;
using MailInsights.Core.Rules;

namespace MailInsights.Tests.Unit.Agents;

/// <summary>Agent outcomes carry the wall time of the whole call (all attempts), measured with TimeProvider.</summary>
public class AgentLatencyTests
{
    private static readonly LlmOptions Options = new()
    {
        Endpoint = "https://example.openai.azure.com/",
        ClassifierDeployment = "small",
        ExtractorDeployment = "medium",
        RetryDelayMilliseconds = 0,
    };

    private static CleanEmail Email() =>
        new("msg-x", new EmailAddress("Tienda", "pedidos@tienda.example"), "Tu pedido", "Total: $89.900", false, 0, []);

    [Fact]
    public async Task Classifier_outcome_reports_the_call_duration()
    {
        var clock = new ManualTimeProvider();
        using var fake = new FakeChatClient()
            .ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.PurchasesId), 0.9, "Order.", false))
            .OnEachCall(_ => clock.Advance(TimeSpan.FromMilliseconds(250)));

        var outcome = await new ClassifierAgent(fake, Options, DemoCategories.Set, timeProvider: clock)
            .ClassifyAsync(Email(), new RuleResult(null, 0.3, [], false), null, CancellationToken.None);

        outcome.Duration.Should().Be(TimeSpan.FromMilliseconds(250));
    }

    [Fact]
    public async Task Duration_includes_every_attempt()
    {
        var clock = new ManualTimeProvider();
        using var fake = new FakeChatClient()
            .Returns("not json")
            .ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.OtherId), 0.9, "Personal.", false))
            .OnEachCall(_ => clock.Advance(TimeSpan.FromMilliseconds(100)));

        var outcome = await new ClassifierAgent(fake, Options, DemoCategories.Set, timeProvider: clock)
            .ClassifyAsync(Email(), new RuleResult(null, 0.3, [], false), null, CancellationToken.None);

        outcome.Value.Should().NotBeNull();
        outcome.Duration.Should().Be(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task Extractor_outcome_reports_the_call_duration_even_when_it_fails()
    {
        var clock = new ManualTimeProvider();
        using var fake = new FakeChatClient()
            .Returns("not json")
            .Returns("still not json")
            .OnEachCall(_ => clock.Advance(TimeSpan.FromMilliseconds(40)));

        var outcome = await new ExtractorAgent(fake, Options, timeProvider: clock).ExtractPurchaseAsync(Email(), CancellationToken.None);

        outcome.Value.Should().BeNull();
        outcome.Duration.Should().Be(TimeSpan.FromMilliseconds(80));
    }
}
