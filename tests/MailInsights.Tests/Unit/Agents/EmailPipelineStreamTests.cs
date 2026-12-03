using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Agents;
using MailInsights.Core;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Rules;
using MailInsights.Core.Validation;
using MailInsights.Mcp;

namespace MailInsights.Tests.Unit.Agents;

/// <summary>ProcessStreamAsync yields one result at a time (so callers can save each one) with the same decisions as ProcessAsync.</summary>
public sealed class EmailPipelineStreamTests : IDisposable
{
    private static readonly JsonFolderMailSource Dataset = new(RepoPaths.EmailsFolder);
    private static readonly RulesConfig Rules = RulesConfigLoader.Load(RepoPaths.RulesFile);

    private static readonly LlmOptions Options = new()
    {
        Endpoint = "https://example.openai.azure.com/",
        ClassifierDeployment = "small",
        ExtractorDeployment = "medium",
        RetryDelayMilliseconds = 0,
    };

    private static readonly PurchaseData TiendaMax = new(
        new("TiendaMax", "TiendaMax"),
        new(1_250_000m, "Total pagado: $1.250.000 COP"),
        new("COP", "$1.250.000 COP"),
        new(new DateOnly(2026, 8, 14), "Fecha: 14/08/2026"),
        new("TM-2026-08812", "Pedido: TM-2026-08812"));

    private readonly FakeChatClient _classifier = new();
    private readonly FakeChatClient _extractor = new();

    public void Dispose()
    {
        _classifier.Dispose();
        _extractor.Dispose();
    }

    private EmailPipeline Pipeline() => new(
        Dataset,
        DemoCategories.Set,
        new RuleClassifier(Rules, DemoCategories.Set),
        new ClassifierAgent(_classifier, Options, DemoCategories.Set),
        new ExtractorAgent(_extractor, Options),
        new EvidenceValidator(FixedTimeProvider.Default),
        new PipelineOptions());

    private static async Task<EmailMessage> Load(string id) =>
        await Dataset.GetMessageAsync(id, CancellationToken.None) ?? throw new InvalidOperationException(id);

    [Fact]
    public async Task Stream_yields_oldest_first_and_flags_the_second_copy_of_an_order()
    {
        var original = await Load("msg-008");
        var copy = original with { Id = "msg-008-copy", ReceivedAt = original.ReceivedAt.AddHours(1) };
        _extractor.ReturnsJson(TiendaMax).ReturnsJson(TiendaMax);

        var results = new List<PipelineResult>();
        await foreach (var result in Pipeline().ProcessStreamAsync([copy, original], CancellationToken.None))
        {
            results.Add(result);
        }

        results.Select(r => r.EmailId).Should().Equal("msg-008", "msg-008-copy");
        results[0].NeedsReview.Should().BeFalse();
        results[1].ReviewReasons.Should().Contain(ReviewReasons.DuplicateOrder);
    }

    [Fact]
    public async Task Stream_stops_on_cancellation()
    {
        using var cts = new CancellationTokenSource();
        var messages = new[] { await Load("msg-041"), await Load("msg-042") };
        var seen = 0;

        var act = async () =>
        {
            await foreach (var _ in Pipeline().ProcessStreamAsync(messages, cts.Token))
            {
                seen++;
                await cts.CancelAsync();
            }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
        seen.Should().Be(1);
    }
}
