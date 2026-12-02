using System.Diagnostics;
using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Agents;
using MailInsights.Agents.Telemetry;
using MailInsights.Api.Pipeline;
using MailInsights.Api.Runs;
using MailInsights.Api.Telemetry;
using MailInsights.Core;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MailInsights.Tests.Integration.Api;

/// <summary>
/// Traces, metrics and logs of real runs through the API, captured in memory. Three emails: one the rules decide
/// (Advertising from a trusted store), one the classifier decides (Other), and one the classifier calls Purchases so
/// the extractor runs.
/// </summary>
[Trait("Category", "Integration")]
public sealed class TelemetryTests : IDisposable
{
    private const string Marker = "PRIVACY-MARKER-7f3a";
    private static readonly DateTimeOffset Day = new(2026, 9, 1, 10, 0, 0, TimeSpan.FromHours(-5));

    private readonly ApiFactory _factory = new();
    private readonly FakeChatClient _classifier = new();
    private readonly FakeChatClient _extractor = new();

    public void Dispose()
    {
        _factory.Dispose();
        _classifier.Dispose();
        _extractor.Dispose();
    }

    private void UseModel()
    {
        var llm = new LlmOptions
        {
            Endpoint = "https://example.openai.azure.com/",
            ClassifierDeployment = "small",
            ExtractorDeployment = "medium",
            RetryDelayMilliseconds = 0,
        };
        _factory.Agents = new AgentClients(_classifier, _extractor, llm, modelConfigured: true);
        _factory.Pricing = ("small", 1.0m, 5.0m);
    }

    /// <summary>"promo" (rules: Advertising), "note" (classifier: Other), "order" (classifier: Purchases + extractor).</summary>
    private void ThreeEmails(string body = "Hello", string? subject = null)
    {
        TestEmails.Write(
            _factory.EmailsFolder,
            "promo",
            Day,
            "Shop now, use code SAVE. Unsubscribe anytime.",
            "Ofertas y descuento: free shipping this week only",
            "news@tiendamax.example");
        TestEmails.Write(_factory.EmailsFolder, "note", Day.AddMinutes(1), body, subject);
        TestEmails.Write(_factory.EmailsFolder, "order", Day.AddMinutes(2), "Order ORD-1 total 10.00 USD. " + body, subject);
        _classifier
            .ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.OtherId), 0.9, "Generic note.", false), 700, 30)
            .ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.PurchasesId), 0.9, "An order.", false), 700, 30);
        _extractor.ReturnsJson(
            new PurchaseData(null, new(10.00m, "10.00 USD"), new("USD", "USD"), null, new("ORD-1", "ORD-1")),
            900,
            120);
    }

    private static string? Tag(Activity a, string key) => a.GetTagItem(key)?.ToString();

    private static bool IsModelSpan(Activity a) =>
        a.Source.Name == PipelineTelemetry.AgentsSourceName && Tag(a, "gen_ai.operation.name") == "invoke_agent";

    private async Task<(RunDto Run, IReadOnlyList<Activity> Spans)> RunAsync(HttpClient client)
    {
        var run = await _factory.RunAndWaitAsync(client);
        run.TraceId.Should().NotBeNullOrEmpty();
        await WaitForRunSpanAsync(run);
        return (run, _factory.Telemetry.SpansOfTrace(run.TraceId!));
    }

    /// <summary>The run is Completed in the database just before its pipeline.run span ends: wait for the span.</summary>
    private Task<Activity> WaitForRunSpanAsync(RunDto run) =>
        _factory.Telemetry.WaitForSpanAsync(s => s.OperationName == PipelineTelemetry.Spans.Run && s.TraceId.ToHexString() == run.TraceId);

    [Fact]
    public async Task A_run_is_one_pipeline_run_span_with_an_email_process_child_per_email_and_step_spans()
    {
        UseModel();
        ThreeEmails();
        using var client = _factory.CreateClient();

        var (run, spans) = await RunAsync(client);

        run.Status.Should().Be(RunStatus.Completed);
        var root = spans.Should().ContainSingle(s => s.OperationName == PipelineTelemetry.Spans.Run).Subject;
        root.ParentSpanId.Should().Be(default(ActivitySpanId), "a run is its own trace");
        Tag(root, "run.id").Should().Be(run.Id.ToString());
        Tag(root, "emails.read").Should().Be("3");
        Tag(root, "emails.processed").Should().Be("3");
        Tag(root, "status").Should().Be("Completed");
        Tag(root, "run.trigger_source").Should().Be("Dashboard");
        Tag(root, "run.triggered_by").Should().Be("local-user");
        root.Links.Should().ContainSingle("the run links to the POST /api/runs request that queued it");

        var emails = spans.Where(s => s.OperationName == PipelineTelemetry.Spans.Email).ToList();
        emails.Should().HaveCount(3).And.OnlyContain(e => e.ParentSpanId == root.SpanId);
        foreach (var email in emails)
        {
            var steps = spans.Where(s => s.ParentSpanId == email.SpanId).Select(s => s.OperationName).ToList();
            steps.Should().Contain([PipelineTelemetry.Spans.Clean, PipelineTelemetry.Spans.Rules, PipelineTelemetry.Spans.Save]);
            Tag(email, "run.id").Should().Be(run.Id.ToString(), "run.id is on every span of the run");
            Tag(email, "needs_review").Should().NotBeNull();
            Tag(email, "confidence").Should().NotBeNull();
        }

        var promo = emails.Single(e => Tag(e, "email.id") == "promo");
        Tag(promo, "source").Should().Be("rules");
        Tag(promo, "category.id").Should().Be(Demo.Text(DemoCategories.AdvertisingId));
        Tag(promo, "sender.domain").Should().Be("tiendamax.example");

        var order = emails.Single(e => Tag(e, "email.id") == "order");
        Tag(order, "source").Should().Be("llm");
        Tag(order, "category.id").Should().Be(Demo.Text(DemoCategories.PurchasesId));
        spans.Where(s => s.ParentSpanId == order.SpanId).Select(s => s.OperationName).Should()
            .Contain([PipelineTelemetry.Spans.Classify, PipelineTelemetry.Spans.Extract, PipelineTelemetry.Spans.Validate]);

        spans.Should().OnlyContain(s => Tag(s, "run.id") == run.Id.ToString(), "every span of the run carries run.id");
        spans.Should().OnlyContain(s => Tag(s, "run.triggered_by") == "local-user");
    }

    [Fact]
    public async Task Emails_resolved_by_rules_have_no_classify_span_and_no_model_span()
    {
        UseModel();
        ThreeEmails();
        using var client = _factory.CreateClient();

        var (_, spans) = await RunAsync(client);

        var promo = spans.Single(s => s.OperationName == PipelineTelemetry.Spans.Email && Tag(s, "email.id") == "promo");
        var below = spans.Where(s => s.ParentSpanId == promo.SpanId).ToList();
        below.Should().NotContain(s => s.OperationName == PipelineTelemetry.Spans.Classify);
        spans.Where(s => s.Source.Name == PipelineTelemetry.AgentsSourceName).Should().NotContain(s => Tag(s, "email.id") == "promo");
    }

    [Fact]
    public async Task Every_model_call_span_has_agent_name_reason_ids_prompt_version_model_and_tokens()
    {
        UseModel();
        ThreeEmails();
        using var client = _factory.CreateClient();

        var (run, spans) = await RunAsync(client);

        var model = spans.Where(IsModelSpan).ToList();
        model.Should().HaveCount(3, "classifier for note and order, extractor for order");
        foreach (var span in model)
        {
            Tag(span, "gen_ai.agent.name").Should().BeOneOf("classifier", "extractor");
            Tag(span, PipelineTelemetry.Tags.InvocationReason).Should().BeOneOf(InvocationReasons.All);
            Tag(span, "run.id").Should().Be(run.Id.ToString());
            Tag(span, "email.id").Should().BeOneOf("note", "order");
            Tag(span, PipelineTelemetry.Tags.PromptVersion).Should().Be(PromptHash.PipelineVersion(DemoCategories.Set));
            Tag(span, "gen_ai.request.model").Should().BeOneOf("small", "medium");
            span.GetTagItem("gen_ai.usage.input_tokens").Should().NotBeNull();
            span.GetTagItem("gen_ai.usage.output_tokens").Should().NotBeNull();
        }

        model.Where(s => Tag(s, "gen_ai.agent.name") == "classifier").Should().OnlyContain(s => Tag(s, PipelineTelemetry.Tags.InvocationReason) == InvocationReasons.RulesUnsure);
        model.Should().ContainSingle(s => Tag(s, "gen_ai.agent.name") == "extractor")
            .Which.GetTagItem(PipelineTelemetry.Tags.InvocationReason).Should().Be(InvocationReasons.ExtractionRequired);

        // The chat span below each model span gets the run, email and reason too (no duplicate model spans).
        var chats = spans.Where(s => s.Source.Name == PipelineTelemetry.AgentsSourceName && !IsModelSpan(s)).ToList();
        chats.Should().HaveCount(3).And.OnlyContain(c => model.Any(m => m.SpanId == c.ParentSpanId));
        chats.Should().OnlyContain(c => Tag(c, PipelineTelemetry.Tags.InvocationReason) != null && Tag(c, "email.id") != null);
    }

    [Fact]
    public async Task Token_and_cost_metrics_are_broken_down_by_agent_direction_and_invocation_reason()
    {
        UseModel();
        ThreeEmails();
        using var client = _factory.CreateClient();
        await RunAsync(client);

        _factory.FlushMetrics();
        var points = _factory.Telemetry.MetricPoints();

        points.Should().Contain(p => p.Metric == "mailinsights.llm.tokens"
            && p.Tags.Contains("agent=extractor") && p.Tags.Contains("direction=output") && p.Tags.Contains("invocation.reason=extraction_required"));
        points.Should().Contain(p => p.Metric == "mailinsights.llm.tokens"
            && p.Tags.Contains("agent=classifier") && p.Tags.Contains("direction=input") && p.Tags.Contains("invocation.reason=rules_unsure"));
        points.Should().Contain(p => p.Metric == "mailinsights.llm.cost" && p.Tags.Contains("agent=classifier"));
        points.Should().Contain(p => p.Metric == "mailinsights.emails.processed" && p.Tags.Contains("source=rules") && p.Tags.Contains($"category.id={DemoCategories.AdvertisingId}"));
        points.Should().Contain(p => p.Metric == "mailinsights.email.duration");
        points.Should().Contain(p => p.Metric == "mailinsights.run.duration");
    }

    [Fact]
    public async Task A_duplicate_order_found_while_saving_is_reported_on_the_email_span()
    {
        UseModel();
        var order = new PurchaseData(new("Shop", "Shop"), new(10.00m, "10.00 USD"), new("USD", "USD"), null, new("ORD-1", "ORD-1"));
        var asPurchase = new ClassificationResult(Demo.Text(DemoCategories.PurchasesId), 0.9, "An order.", false);
        _classifier.ReturnsJson(asPurchase).ReturnsJson(asPurchase);
        _extractor.ReturnsJson(order).ReturnsJson(order);
        TestEmails.Write(_factory.EmailsFolder, "first", Day, "Shop order ORD-1 total 10.00 USD.");
        using var client = _factory.CreateClient();
        await RunAsync(client);

        // Same order in a later run: only the writer can see the first copy (saved by the earlier run).
        TestEmails.Write(_factory.EmailsFolder, "second", Day.AddDays(1), "Shop order ORD-1 total 10.00 USD.");
        var (run, spans) = await RunAsync(client);

        run.InReview.Should().Be(1);
        var email = spans.Single(s => s.OperationName == PipelineTelemetry.Spans.Email && Tag(s, "email.id") == "second");
        email.GetTagItem("needs_review").Should().Be(true);
        Tag(email, "review.reasons").Should().Contain(ReviewReasons.DuplicateOrder);
    }

    [Fact]
    public async Task Email_content_never_reaches_spans_metrics_or_logs()
    {
        UseModel();

        // The marker is in the subject and body of every email the model sees, in the model's answers, in the
        // evidence it returns and in the message of an exception the model throws.
        TestEmails.Write(_factory.EmailsFolder, "note", Day, $"Hello {Marker} body", $"Subject {Marker}", $"{Marker.ToLowerInvariant()}@sender.example");
        TestEmails.Write(_factory.EmailsFolder, "order", Day.AddMinutes(1), $"Order ORD-1 total 10.00 USD {Marker}", $"Your order {Marker}");
        TestEmails.Write(_factory.EmailsFolder, "boom", Day.AddMinutes(2), $"Body {Marker}", $"Subject {Marker}");
        _classifier
            .ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.OtherId), 0.9, $"Reason {Marker}", false))
            .ReturnsJson(new ClassificationResult(Demo.Text(DemoCategories.PurchasesId), 0.9, $"Order {Marker}", false))
            .Throws(new InvalidOperationException($"Bad request echoing the prompt: {Marker}"));
        _extractor.ReturnsJson(new PurchaseData(
            new($"Shop {Marker}", $"Shop {Marker}"),
            new(10.00m, $"10.00 USD {Marker}"),
            new("USD", "USD"),
            null,
            new("ORD-1", "ORD-1")));
        using var client = _factory.CreateClient();

        var (run, spans) = await RunAsync(client);
        _factory.FlushMetrics();

        run.Status.Should().Be(RunStatus.Completed);
        _classifier.CallCount.Should().Be(3, "the throwing call ran (no retry for a non-transient error)");
        spans.Should().Contain(s => IsModelSpan(s));

        // Every piece of text the API would export, with where it came from.
        var exported = new List<(string Where, string? Text)>();
        foreach (var span in _factory.Telemetry.Spans())
        {
            var where = "span " + span.DisplayName;
            exported.Add((where, span.DisplayName));
            exported.Add((where, span.OperationName));
            exported.Add((where + " status", span.StatusDescription));
            exported.AddRange(span.TagObjects.Select(t => (where + " tag " + t.Key, (string?)(t.Key + "=" + t.Value))));
            exported.AddRange(span.Events.SelectMany(e => e.Tags.Select(t => (where + " event " + e.Name, (string?)(e.Name + " " + t.Key + "=" + t.Value)))));
            exported.AddRange(span.Links.SelectMany(l => (l.Tags ?? []).Select(t => (where + " link", (string?)(t.Key + "=" + t.Value)))));
            exported.AddRange(span.Baggage.Select(t => (where + " baggage", (string?)(t.Key + "=" + t.Value))));
        }

        foreach (var point in _factory.Telemetry.MetricPoints())
        {
            exported.Add(("metric", point.Metric));
            exported.AddRange(point.Tags.Select(t => ("metric " + point.Metric, (string?)t)));
        }

        var logs = _factory.Telemetry.Logs();
        exported.AddRange(logs.SelectMany(l => l.AllText().Select(t => ("log " + l.Category, (string?)t))));

        exported.Should().Contain(e => e.Where.StartsWith("span invoke_agent", StringComparison.Ordinal), "model spans were captured");
        exported.Should().Contain(e => e.Where.StartsWith("metric", StringComparison.Ordinal));
        logs.Should().Contain(l => l.TraceId == run.TraceId, "logs of a run carry its trace id");
        var leaks = exported
            .Where(e => e.Text is not null && e.Text.Contains(Marker, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Where + ": " + e.Text)
            .ToList();
        leaks.Should().BeEmpty();
    }

    [Fact]
    public async Task Logs_written_during_a_run_carry_the_run_trace_id()
    {
        TestEmails.Write(_factory.EmailsFolder, "a", Day);
        using var client = _factory.CreateClient();

        var (run, _) = await RunAsync(client);

        var runLogs = _factory.Telemetry.Logs().Where(l => l.Category.EndsWith(nameof(RunExecutor), StringComparison.Ordinal)).ToList();
        runLogs.Should().NotBeEmpty().And.OnlyContain(l => l.TraceId == run.TraceId);
    }

    [Fact]
    public async Task Without_an_export_endpoint_a_run_completes_saves_its_trace_id_and_startup_says_export_is_off()
    {
        TestEmails.Write(_factory.EmailsFolder, "a", Day);
        using var client = _factory.CreateClient();

        var (run, spans) = await RunAsync(client);

        run.Status.Should().Be(RunStatus.Completed);
        var root = spans.Single(s => s.OperationName == PipelineTelemetry.Spans.Run);
        var stored = await _factory.WithDbAsync(db => db.Runs.Where(r => r.Id == run.Id).Select(r => r.TraceId).SingleAsync());
        stored.Should().Be(root.TraceId.ToHexString()).And.HaveLength(32);
        _factory.Telemetry.Logs().Should().Contain(l => l.Message != null && l.Message.Contains("Telemetry export is off", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unreachable_export_endpoint_does_not_break_a_run()
    {
        _factory.Settings[TelemetrySetup.EndpointVariable] = "http://127.0.0.1:9";
        TestEmails.Write(_factory.EmailsFolder, "a", Day);
        using var client = _factory.CreateClient();

        var run = await _factory.RunAndWaitAsync(client);

        run.Status.Should().Be(RunStatus.Completed);
        run.TraceId.Should().HaveLength(32);
    }

    [Fact]
    public async Task Health_probes_are_not_traced()
    {
        using var client = _factory.CreateClient();

        await client.GetAsync(new Uri("/health", UriKind.Relative));
        await client.GetAsync(new Uri("/api/runs", UriKind.Relative));

        // A server span is exported when the request ends, which can be just after the client has the response.
        await _factory.Telemetry.WaitForSpanAsync(s => s.Kind == ActivityKind.Server && Tag(s, "url.path") == "/api/runs");
        var server = _factory.Telemetry.Spans().Where(s => s.Kind == ActivityKind.Server).ToList();
        server.Should().NotContain(s => (Tag(s, "url.path") ?? string.Empty).StartsWith("/health", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_run_started_from_the_dashboard_is_recorded_as_Dashboard_by_local_user()
    {
        TestEmails.Write(_factory.EmailsFolder, "a", Day);
        using var client = _factory.CreateClient();

        var run = await _factory.RunAndWaitAsync(client);

        run.TriggerSource.Should().Be(TriggerSource.Dashboard);
        run.TriggeredBy.Should().Be("local-user");
        var stored = await _factory.WithDbAsync(db => db.Runs.SingleAsync(r => r.Id == run.Id));
        stored.TriggerSource.Should().Be(TriggerSource.Dashboard);
        stored.TriggeredBy.Should().Be("local-user");
    }

    [Fact]
    public async Task Any_other_caller_is_recorded_as_Api()
    {
        TestEmails.Write(_factory.EmailsFolder, "a", Day);
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Remove(ApiFactory.ClientHeader);
        client.DefaultRequestHeaders.Add(ApiFactory.ClientHeader, "script");

        var response = await client.PostAsync(new Uri("/api/runs", UriKind.Relative), null);
        response.EnsureSuccessStatusCode();
        var accepted = await response.Content.ReadFromJsonAsync<RunAccepted>(ApiFactory.Json);
        var run = await ApiFactory.WaitAsync(client, accepted!.Id);

        run.TriggerSource.Should().Be(TriggerSource.Api);
        Tag(await WaitForRunSpanAsync(run), "run.trigger_source").Should().Be("Api");
    }

    [Fact]
    public async Task An_email_address_as_local_user_name_is_replaced_and_never_reaches_telemetry()
    {
        _factory.Settings["App:LocalUserName"] = "someone@example.com";
        TestEmails.Write(_factory.EmailsFolder, "a", Day);
        using var client = _factory.CreateClient();

        var (run, spans) = await RunAsync(client);

        run.TriggeredBy.Should().Be("local-user");
        spans.Select(s => Tag(s, "run.triggered_by")).Should().OnlyContain(v => v == "local-user");
        _factory.Telemetry.Spans().Select(s => Tag(s, "run.triggered_by")).OfType<string>().Should().NotContain(v => v.Contains('@'));
        _factory.Telemetry.Logs().Should().Contain(l => l.Message != null && l.Message.Contains("App:LocalUserName looks like an email address", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Testing", true, false)]
    [InlineData("Production", true, false)]
    [InlineData("Development", false, false)]
    [InlineData("Development", true, true)]
    public void Sensitive_agent_telemetry_needs_Development_and_the_explicit_setting(string environment, bool setting, bool expected)
    {
        _factory.Environment = environment;
        _factory.Settings["Telemetry:EnableSensitiveData"] = setting ? "true" : "false";

        _factory.Services.GetRequiredService<AgentTelemetrySettings>().EnableSensitiveData.Should().Be(expected);
    }
}
