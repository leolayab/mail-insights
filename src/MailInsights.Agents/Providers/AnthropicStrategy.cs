using Anthropic;
using Anthropic.Exceptions;
using Microsoft.Extensions.AI;

namespace MailInsights.Agents.Providers;

/// <summary>
/// Claude through the Claude API. ClassifierDeployment / ExtractorDeployment hold model ids
/// (e.g. claude-haiku-5-5 / claude-sonnet-5-5). The key is Llm:ApiKey or ANTHROPIC_API_KEY; Endpoint is optional
/// (a custom base URL). Current Claude models reject sampling settings, so no temperature is sent; thinking is
/// adaptive at <see cref="LlmOptions.ReasoningEffort"/> (default Low), which every current model accepts.
/// Repeatability comes from the JSON schema and the deterministic validator, not from temperature.
/// </summary>
public sealed class AnthropicStrategy : ILlmProviderStrategy
{
    public const string ApiKeyEnvironmentVariable = "ANTHROPIC_API_KEY";

    public LlmProvider Provider => LlmProvider.Anthropic;

    /// <summary>Higher than Azure: adaptive thinking shares the output budget with the JSON answer.</summary>
    public int DefaultMaxOutputTokens => 2_000;

    public IReadOnlyList<string> MissingSettings(LlmOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var apiKey = string.IsNullOrWhiteSpace(options.ApiKey)
            ? Environment.GetEnvironmentVariable(ApiKeyEnvironmentVariable)
            : options.ApiKey;
        return LlmSettings.Missing(
            (nameof(LlmOptions.ClassifierDeployment), options.ClassifierDeployment),
            (nameof(LlmOptions.ExtractorDeployment), options.ExtractorDeployment),
            (nameof(LlmOptions.ApiKey), apiKey));
    }

    public void Validate(LlmOptions options)
    {
        LlmSettings.RequireNoneMissing(this, options);
        LlmSettings.RequireHttps(options.Endpoint, required: false);
        if (LlmSettings.IsAzureOpenAIHost(options.Endpoint))
        {
            // A leftover Azure endpoint would become Claude's base URL and every call would fail to connect.
            throw new InvalidOperationException(
                $"{LlmOptions.SectionName}:{nameof(LlmOptions.Endpoint)} is an Azure OpenAI URL ('{options.Endpoint}'); leave it empty for Anthropic (it is only for a custom Claude base URL).");
        }

        LlmSettings.RejectPlaceholders(options);
    }

    public LlmClients CreateClients(LlmOptions options, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        Validate(options);

        var client = BuildClient(options, httpClient);

        var maxTokens = options.EffectiveMaxOutputTokens;
        return new LlmClients(
            client.AsIChatClient(options.ClassifierDeployment, maxTokens),
            client.AsIChatClient(options.ExtractorDeployment, maxTokens),
            client);
    }

    /// <summary>Models API lookup of the classifier model: free, and it checks the key and the model id together.</summary>
    public async Task ProbeAsync(LlmOptions options, HttpClient? httpClient, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        Validate(options);
        var client = BuildClient(options, httpClient);
        using var owned = client as IDisposable;
        _ = await client.Models.Retrieve(options.ClassifierDeployment!, cancellationToken: ct).ConfigureAwait(false);
    }

    private static IAnthropicClient BuildClient(LlmOptions options, HttpClient? httpClient)
    {
        return new AnthropicClient().WithOptions(o =>
        {
            var configured = o with
            {
                MaxRetries = 0,
                Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds),
            };
            if (!string.IsNullOrWhiteSpace(options.ApiKey))
            {
                configured = configured with { ApiKey = options.ApiKey };
            }

            if (!string.IsNullOrWhiteSpace(options.Endpoint))
            {
                configured = configured with { BaseUrl = options.Endpoint };
            }

            if (httpClient is not null)
            {
                configured = configured with { HttpClient = httpClient };
            }

            return configured;
        });
    }

    public void ConfigureChatOptions(ChatOptions chatOptions, LlmOptions options)
    {
        ArgumentNullException.ThrowIfNull(chatOptions);
        ArgumentNullException.ThrowIfNull(options);
        chatOptions.Temperature = null;
        chatOptions.Reasoning = new ReasoningOptions { Effort = options.ReasoningEffort };
    }

    public bool IsTransient(Exception exception) => exception switch
    {
        AnthropicRateLimitException or Anthropic5xxException or AnthropicIOException => true,
        AnthropicApiException api => LlmSettings.IsTransientStatus((int)api.StatusCode),
        _ => false,
    };
}
