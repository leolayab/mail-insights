using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Agents;
using MailInsights.Agents.Telemetry;
using MailInsights.Core;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Rules;
using MailInsights.Core.Validation;
using MailInsights.Mcp;

namespace MailInsights.Tests.Unit.Agents;

/// <summary>
/// Spans from the pipeline and the instrumented agents, captured with an ActivityListener (no OpenTelemetry SDK).
/// Every email gets a unique id so spans from tests running in parallel are ignored.
/// </summary>
public sealed class PipelineTelemetryTests : IDisposable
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
    private readonly ConcurrentBag<Activity> _spans = [];
    private readonly ActivityListener _listener;
    private readonly string _prefix = "tel-" + Guid.NewGuid().ToString("N")[..8] + "-";

    public PipelineTelemetryTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name is PipelineTelemetry.SourceName or PipelineTelemetry.AgentsSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _spans.Add,
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public void Dispose()
    {
        _listener.Dispose();
        _classifier.Dispose();
        _extractor.Dispose();
    }

    private EmailPipeline Pipeline(bool sensitive = false, Func<AgentCall, decimal?>? costOf = null) => new(
        Dataset,
        DemoCategories.Set,
        new RuleClassifier(Rules, DemoCategories.Set),
        new ClassifierAgent(_classifier, Options, DemoCategories.Set, enableSensitiveTelemetry: sensitive),
        new ExtractorAgent(_extractor, Options, enableSensitiveTelemetry: sensitive),
        new EvidenceValidator(FixedTimeProvider.Default),
        new PipelineOptions(),
        costOf: costOf);

    private async Task<EmailMessage> Load(string id)
    {
        var message = await Dataset.GetMessageAsync(id, CancellationToken.None) ?? throw new InvalidOperationException(id);
        return message with { Id = _prefix + id };
    }

    /// <summary>Spans of one email: its email.process span and every span below it.</summary>
    private List<Activity> SpansOf(string datasetId)
    {
        var email = _spans.Single(s => s.OperationName == PipelineTelemetry.Spans.Email && (string?)s.GetTagItem("email.id") == _prefix + datasetId);
        return _spans.Where(s => s.TraceId == email.TraceId).ToList();
    }

    private static string? Tag(Activity a, string key) => a.GetTagItem(key)?.ToString();

    /// <summary>The Agent Framework's agent span (its OperationName is "chat"; the operation is in a tag).</summary>
    private static bool IsInvokeAgent(Activity a) =>
        a.Source.Name == PipelineTelemetry.AgentsSourceName && Tag(a, "gen_ai.operation.name") == "invoke_agent";

    [Fact]
    public async Task Rules_resolved_email_has_step_spans_but_no_classify_or_model_span()
    {
        var results = await Pipeline().ProcessAsync([await Load("msg-001")], CancellationToken.None);

        results.Single().Source.Should().Be(PipelineSources.Rules);
        var spans = SpansOf("msg-001");
        var email = spans.Single(s => s.OperationName == PipelineTelemetry.Spans.Email);
        spans.Select(s => s.OperationName).Should().Contain([PipelineTelemetry.Spans.Clean, PipelineTelemetry.Spans.Rules])
            .And.NotContain(PipelineTelemetry.Spans.Classify);
        spans.Should().NotContain(s => s.Source.Name == PipelineTelemetry.AgentsSourceName, "no model is called");
        spans.Where(s => s != email).Should().OnlyContain(s => s.ParentSpanId == email.SpanId);
        Tag(email, "source").Should().Be("rules");
        Tag(email, "category.id").Should().Be(Demo.Text(results.Single().CategoryId));
        Tag(email, "sender.domain").Should().NotBeNullOrEmpty().And.NotContain("@");
        _classifier.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Unsure_email_calls_the_classifier_with_reason_rules_unsure_and_tagged_model_span()
    {
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.OtherId), 0.9, "Generic.", false), 700, 30);

        var result = (await Pipeline().ProcessAsync([await Load("msg-004")], CancellationToken.None)).Single();

        result.AgentCalls!.Single().InvocationReason.Should().Be(InvocationReasons.RulesUnsure);
        var spans = SpansOf("msg-004");
        var classify = spans.Single(s => s.OperationName == PipelineTelemetry.Spans.Classify);
        Tag(classify, PipelineTelemetry.Tags.InvocationReason).Should().Be(InvocationReasons.RulesUnsure);
        var invoke = spans.Single(s => IsInvokeAgent(s));
        invoke.ParentSpanId.Should().Be(classify.SpanId);
        Tag(invoke, "gen_ai.agent.name").Should().Be("classifier");
        Tag(invoke, PipelineTelemetry.Tags.InvocationReason).Should().Be(InvocationReasons.RulesUnsure);
        Tag(invoke, "email.id").Should().Be(_prefix + "msg-004");
        Tag(invoke, PipelineTelemetry.Tags.PromptVersion).Should().Be(PromptHash.PipelineVersion(DemoCategories.Set));
        Tag(invoke, "gen_ai.request.model").Should().Be("small");
        Tag(invoke, "gen_ai.usage.input_tokens").Should().Be("700", "token usage is reported on the model span");
        Tag(invoke, "gen_ai.usage.output_tokens").Should().Be("30");
    }

    [Fact]
    public async Task Suspicious_sender_is_classified_with_reason_suspicious_sender()
    {
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.FinancialId), 0.9, "Alert.", false));

        var result = (await Pipeline().ProcessAsync([await Load("msg-031")], CancellationToken.None)).Single();

        result.AgentCalls!.Single().InvocationReason.Should().Be(InvocationReasons.SuspiciousSender);
        var invoke = SpansOf("msg-031").Single(s => IsInvokeAgent(s));
        Tag(invoke, PipelineTelemetry.Tags.InvocationReason).Should().Be(InvocationReasons.SuspiciousSender);
    }

    [Fact]
    public async Task Purchase_extraction_has_extract_and_validate_spans_and_extractor_model_span()
    {
        _extractor.ReturnsJson(TiendaMax, 900, 120);

        var result = (await Pipeline().ProcessAsync([await Load("msg-008")], CancellationToken.None)).Single();

        result.AgentCalls!.Single().InvocationReason.Should().Be(InvocationReasons.ExtractionRequired);
        var spans = SpansOf("msg-008");
        spans.Select(s => s.OperationName).Should().Contain([PipelineTelemetry.Spans.Extract, PipelineTelemetry.Spans.Validate])
            .And.NotContain(PipelineTelemetry.Spans.Classify);
        var invoke = spans.Single(s => IsInvokeAgent(s));
        Tag(invoke, "gen_ai.agent.name").Should().Be("extractor");
        Tag(invoke, PipelineTelemetry.Tags.ExtractionKind).Should().Be("purchase");
        Tag(invoke, PipelineTelemetry.Tags.InvocationReason).Should().Be(InvocationReasons.ExtractionRequired);
        Tag(invoke, "gen_ai.request.model").Should().Be("medium");
    }

    [Fact]
    public async Task Save_step_runs_inside_the_email_span_and_a_failure_marks_it_as_error_without_the_message()
    {
        var message = await Load("msg-001");

        var act = async () => await Pipeline().ProcessStreamAsync(
            [message],
            CancellationToken.None,
            (_, _) => Task.FromException<SavedReview?>(new InvalidOperationException("secret text from the email"))).ToListAsync();

        await act.Should().ThrowAsync<InvalidOperationException>();
        var spans = SpansOf("msg-001");
        var email = spans.Single(s => s.OperationName == PipelineTelemetry.Spans.Email);
        var save = spans.Single(s => s.OperationName == PipelineTelemetry.Spans.Save);
        save.ParentSpanId.Should().Be(email.SpanId);
        save.Status.Should().Be(ActivityStatusCode.Error);
        email.Status.Should().Be(ActivityStatusCode.Error);
        email.StatusDescription.Should().Be(nameof(InvalidOperationException));
        spans.SelectMany(s => s.Events).SelectMany(e => e.Tags).Should().NotContain(t => t.Value!.ToString()!.Contains("secret text"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Prompts_are_in_model_spans_only_when_sensitive_data_is_enabled(bool sensitive)
    {
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.OtherId), 0.9, "Generic.", false));

        await Pipeline(sensitive).ProcessAsync([await Load("msg-004")], CancellationToken.None);

        var modelSpans = SpansOf("msg-004").Where(s => s.Source.Name == PipelineTelemetry.AgentsSourceName).ToList();
        modelSpans.Should().NotBeEmpty();
        var hasMessages = modelSpans.Any(s => s.TagObjects.Any(t => t.Key.StartsWith("gen_ai.input.messages", StringComparison.Ordinal) || t.Key.StartsWith("gen_ai.output.messages", StringComparison.Ordinal)));
        hasMessages.Should().Be(sensitive);
    }

    [Fact]
    public async Task Review_tags_and_metrics_use_the_saved_outcome_when_the_save_changes_it()
    {
        // The writer can add DuplicateOrder (an order saved by an earlier run) or keep a human review decision.
        var message = await Load("msg-001");

        var result = (await Pipeline().ProcessStreamAsync(
            [message],
            CancellationToken.None,
            (_, _) => Task.FromResult<SavedReview?>(new SavedReview(true, [ReviewReasons.DuplicateOrder]))).ToListAsync()).Single();

        result.NeedsReview.Should().BeFalse("the pipeline itself found nothing to review");
        var email = SpansOf("msg-001").Single(s => s.OperationName == PipelineTelemetry.Spans.Email);
        email.GetTagItem("needs_review").Should().Be(true);
        Tag(email, "review.reasons").Should().Be(ReviewReasons.DuplicateOrder);
    }

    [Fact]
    public async Task Model_tokens_and_cost_are_recorded_even_when_the_save_fails()
    {
        const long input = 987_651;
        var measured = new ConcurrentBag<(string Instrument, double Value, string Tags)>();
        using var meters = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == PipelineTelemetry.SourceName)
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
            measured.Add((instrument.Name, value, string.Join(",", tags.ToArray().Select(t => $"{t.Key}={t.Value}"))));
        meters.SetMeasurementEventCallback<long>((i, v, t, _) => Record(i, v, t));
        meters.SetMeasurementEventCallback<double>((i, v, t, _) => Record(i, v, t));
        meters.Start();
        _classifier.ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.OtherId), 0.9, "Generic.", false), (int)input, 30);
        var message = await Load("msg-004");

        var act = async () => await Pipeline(costOf: _ => 1.25m).ProcessStreamAsync(
            [message],
            CancellationToken.None,
            (_, _) => Task.FromException<SavedReview?>(new InvalidOperationException("save failed"))).ToListAsync();

        await act.Should().ThrowAsync<InvalidOperationException>();
        measured.Should().Contain(m => m.Instrument == "mailinsights.llm.tokens" && m.Value == input
            && m.Tags.Contains("agent=classifier") && m.Tags.Contains("direction=input") && m.Tags.Contains("invocation.reason=rules_unsure"));
        measured.Should().Contain(m => m.Instrument == "mailinsights.llm.cost" && m.Value == 1.25 && m.Tags.Contains("agent=classifier"));
    }

    [Theory]
    [InlineData("Ana <ana@Bank.Example>", "bank.example")]
    [InlineData("ana@bank.example", "bank.example")]
    [InlineData("ana@mail.bank-andino.example", "mail.bank-andino.example")]
    [InlineData("alice@example.com (account 123456789012)", null)]
    [InlineData("alice@exa mple.com", null)]
    [InlineData("alice@[192.168.0.1]", null)]
    [InlineData("alice@localhost", null)]
    [InlineData("alice@-bad.example", null)]
    [InlineData("alice@bad..example", null)]
    [InlineData("alice@", null)]
    [InlineData("no-address", null)]
    [InlineData("", null)]
    public void DomainOf_keeps_only_the_domain(string address, string? expected) =>
        PipelineTelemetry.DomainOf(address).Should().Be(expected);
}
