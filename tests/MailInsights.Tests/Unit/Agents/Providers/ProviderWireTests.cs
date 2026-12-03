using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Agents;
using MailInsights.Agents.Providers;
using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Rules;

namespace MailInsights.Tests.Unit.Agents.Providers;

/// <summary>
/// Runs the real provider SDKs against a fake HTTP endpoint: checks the exact request each strategy produces
/// (schema, sampling, thinking, limits) and how real SDK errors map to retries. No network, no key.
/// </summary>
public sealed class ProviderWireTests : IDisposable
{
    private const string Answer = """{"categoryId":"4","confidence":0.91,"reason":"Order confirmation.","injectionDetected":false}""";

    private static readonly CleanEmail Email = new(
        "msg-wire",
        new EmailAddress("Tienda", "pedidos@tienda.example"),
        "Tu pedido",
        "Gracias por tu compra. Total pagado: $89.900",
        false,
        0,
        []);

    private static readonly RuleResult Unsure = new(null, 0.3, [], false);

    private readonly CapturingHttpHandler _handler = new();
    private readonly HttpClient _http;

    public ProviderWireTests() => _http = new HttpClient(_handler);

    public void Dispose()
    {
        _http.Dispose();
        _handler.Dispose();
    }

    private static LlmOptions Options(LlmProvider provider) => new()
    {
        Provider = provider,
        Endpoint = provider == LlmProvider.AzureOpenAI ? "https://example.openai.azure.com/" : null,
        ClassifierDeployment = provider == LlmProvider.AzureOpenAI ? "small" : "claude-haiku-5-5",
        ExtractorDeployment = provider == LlmProvider.AzureOpenAI ? "medium" : "claude-sonnet-5-5",
        ApiKey = "test-key",
        RetryDelayMilliseconds = 0,
    };

    private async Task<AgentOutcome<ClassificationResult>> Classify(LlmProvider provider)
    {
        var options = Options(provider);
        using var clients = LlmProviders.For(options).CreateClients(options, _http);
        return await new ClassifierAgent(clients.Classifier, options, DemoCategories.Set).ClassifyAsync(Email, Unsure, null, CancellationToken.None);
    }

    private static string AzureResponse(string content) => JsonSerializer.Serialize(new
    {
        id = "chatcmpl-1",
        @object = "chat.completion",
        created = 1_700_000_000,
        model = "small",
        choices = new[] { new { index = 0, message = new { role = "assistant", content }, finish_reason = "stop" } },
        usage = new { prompt_tokens = 120, completion_tokens = 30, total_tokens = 150 },
    });

    private static string ClaudeResponse(string text) => JsonSerializer.Serialize(new
    {
        id = "msg_01",
        type = "message",
        role = "assistant",
        model = "claude-haiku-5-5",
        content = new[] { new { type = "text", text } },
        stop_reason = "end_turn",
        stop_sequence = (string?)null,
        usage = new { input_tokens = 120, output_tokens = 30 },
    });

    private static string ClaudeError(string type) =>
        JsonSerializer.Serialize(new { type = "error", error = new { type, message = "test" } });

    [Fact]
    public async Task Azure_request_has_json_schema_temperature_zero_and_the_deployment()
    {
        _handler.Respond(HttpStatusCode.OK, AzureResponse(Answer));

        var outcome = await Classify(LlmProvider.AzureOpenAI);

        outcome.Value.Should().Be(new ClassificationResult(Demo.Text(DemoCategories.PurchasesId), 0.91, "Order confirmation.", false));
        outcome.Tokens.Should().Be(new TokenUsage(120, 30, 150));

        var request = _handler.Requests.Single();
        request.Uri.AbsolutePath.Should().Contain("/deployments/small/");
        request.Headers.Should().ContainKey("api-key").WhoseValue.Should().Be("test-key");
        var body = JsonNode.Parse(request.Body)!;
        body["temperature"]!.GetValue<double>().Should().Be(0);
        body["response_format"]!["type"]!.GetValue<string>().Should().Be("json_schema");
        body["response_format"]!.ToJsonString().Should().Contain("injectionDetected");
        body["messages"]![0]!["role"]!.GetValue<string>().Should().Be("system");
        body["messages"]![0]!["content"]!.GetValue<string>().Should().Contain("CATEGORIES");
        body["messages"]![1]!["content"]!.GetValue<string>().Should().Contain("<email id=\"msg-wire\">");
    }

    [Fact]
    public async Task Claude_request_has_json_schema_low_effort_thinking_and_no_temperature()
    {
        _handler.Respond(HttpStatusCode.OK, ClaudeResponse(Answer));

        var outcome = await Classify(LlmProvider.Anthropic);

        outcome.Value.Should().Be(new ClassificationResult(Demo.Text(DemoCategories.PurchasesId), 0.91, "Order confirmation.", false));
        outcome.Tokens!.InputTokens.Should().Be(120);
        outcome.Tokens.OutputTokens.Should().Be(30);

        var request = _handler.Requests.Single();
        request.Uri.AbsolutePath.Should().EndWith("/v1/messages");
        request.Headers.Values.Should().Contain(v => v.Contains("test-key"));
        var body = JsonNode.Parse(request.Body)!.AsObject();
        body["model"]!.GetValue<string>().Should().Be("claude-haiku-5-5");
        body["max_tokens"]!.GetValue<int>().Should().Be(2_000);
        body.ContainsKey("temperature").Should().BeFalse("current Claude models reject sampling settings");
        body["thinking"]!["type"]!.GetValue<string>().Should().Be("adaptive");
        body["output_config"]!["effort"]!.GetValue<string>().Should().Be("low");
        body["output_config"]!["format"]!["type"]!.GetValue<string>().Should().Be("json_schema");
        body["output_config"]!["format"]!.ToJsonString().Should().Contain("injectionDetected");
        body["system"]!.ToJsonString().Should().Contain("CATEGORIES");
        body["messages"]!.ToJsonString().Should().Contain("msg-wire");
    }

    [Fact]
    public async Task Claude_with_reasoning_effort_none_disables_thinking()
    {
        _handler.Respond(HttpStatusCode.OK, ClaudeResponse(Answer));
        var options = Options(LlmProvider.Anthropic);
        options.ReasoningEffort = Microsoft.Extensions.AI.ReasoningEffort.None;
        using var clients = LlmProviders.For(options).CreateClients(options, _http);

        await new ClassifierAgent(clients.Classifier, options, DemoCategories.Set).ClassifyAsync(Email, Unsure, null, CancellationToken.None);

        JsonNode.Parse(_handler.Requests.Single().Body)!["thinking"]!["type"]!.GetValue<string>().Should().Be("disabled");
    }

    [Theory]
    [InlineData(LlmProvider.AzureOpenAI, HttpStatusCode.TooManyRequests)]
    [InlineData(LlmProvider.AzureOpenAI, HttpStatusCode.ServiceUnavailable)]
    [InlineData(LlmProvider.Anthropic, HttpStatusCode.TooManyRequests)]
    [InlineData(LlmProvider.Anthropic, HttpStatusCode.InternalServerError)]
    public async Task Transient_sdk_errors_are_retried_once_by_our_policy(LlmProvider provider, HttpStatusCode status)
    {
        var error = provider == LlmProvider.Anthropic ? ClaudeError("rate_limit_error") : """{"error":{"code":"busy","message":"test"}}""";
        var success = provider == LlmProvider.Anthropic ? ClaudeResponse(Answer) : AzureResponse(Answer);
        _handler.Respond(status, error).Respond(HttpStatusCode.OK, success);

        var outcome = await Classify(provider);

        outcome.Value.Should().NotBeNull();
        _handler.Requests.Should().HaveCount(2, "SDK retries are off; ResilientAgentCall retries exactly once");
    }

    [Theory]
    [InlineData(LlmProvider.AzureOpenAI)]
    [InlineData(LlmProvider.Anthropic)]
    public async Task Bad_request_is_not_retried(LlmProvider provider)
    {
        var error = provider == LlmProvider.Anthropic ? ClaudeError("invalid_request_error") : """{"error":{"code":"bad","message":"test"}}""";
        _handler.Respond(HttpStatusCode.BadRequest, error);

        var outcome = await Classify(provider);

        outcome.Failure.Should().Be(ReviewReasons.ModelError);
        _handler.Requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(LlmProvider.AzureOpenAI)]
    [InlineData(LlmProvider.Anthropic)]
    public async Task Invalid_json_from_the_real_sdk_is_ParseError_after_one_retry(LlmProvider provider)
    {
        var bad = provider == LlmProvider.Anthropic ? ClaudeResponse("not json") : AzureResponse("not json");
        _handler.Respond(HttpStatusCode.OK, bad).Respond(HttpStatusCode.OK, bad);

        var outcome = await Classify(provider);

        outcome.Failure.Should().Be(ReviewReasons.ParseError);
        _handler.Requests.Should().HaveCount(2);
    }
}
