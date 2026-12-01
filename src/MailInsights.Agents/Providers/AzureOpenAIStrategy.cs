using System.ClientModel;
using System.ClientModel.Primitives;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;

namespace MailInsights.Agents.Providers;

/// <summary>
/// Azure OpenAI: Endpoint and two deployment names are required. Authenticates with Llm:ApiKey when set,
/// otherwise with <see cref="DefaultAzureCredential"/>. Sends temperature 0 (use non-reasoning deployments).
/// </summary>
public sealed class AzureOpenAIStrategy : ILlmProviderStrategy
{
    private readonly Lazy<Azure.Core.TokenCredential> _probeCredential;

    public AzureOpenAIStrategy()
        : this(null)
    {
    }

    /// <param name="probeCredential">Credential for keyless probes; one DefaultAzureCredential (reused) when null.</param>
    public AzureOpenAIStrategy(Azure.Core.TokenCredential? probeCredential)
    {
        _probeCredential = new Lazy<Azure.Core.TokenCredential>(() => probeCredential ?? new DefaultAzureCredential());
    }

    public LlmProvider Provider => LlmProvider.AzureOpenAI;

    public int DefaultMaxOutputTokens => 800;

    public IReadOnlyList<string> MissingSettings(LlmOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return LlmSettings.Missing(
            (nameof(LlmOptions.Endpoint), options.Endpoint),
            (nameof(LlmOptions.ClassifierDeployment), options.ClassifierDeployment),
            (nameof(LlmOptions.ExtractorDeployment), options.ExtractorDeployment));
    }

    public void Validate(LlmOptions options)
    {
        LlmSettings.RequireNoneMissing(this, options);
        LlmSettings.RequireHttps(options.Endpoint, required: true);
        LlmSettings.RejectPlaceholders(options);
    }

    public LlmClients CreateClients(LlmOptions options, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        Validate(options);

        var clientOptions = new AzureOpenAIClientOptions
        {
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
            NetworkTimeout = TimeSpan.FromSeconds(options.TimeoutSeconds),
        };
        if (httpClient is not null)
        {
            clientOptions.Transport = new HttpClientPipelineTransport(httpClient);
        }

        var endpoint = new Uri(options.Endpoint!);
        var client = string.IsNullOrWhiteSpace(options.ApiKey)
            ? new AzureOpenAIClient(endpoint, new DefaultAzureCredential(), clientOptions)
            : new AzureOpenAIClient(endpoint, new ApiKeyCredential(options.ApiKey), clientOptions);

        return new LlmClients(
            client.GetChatClient(options.ClassifierDeployment).AsIChatClient(),
            client.GetChatClient(options.ExtractorDeployment).AsIChatClient());
    }

    /// <summary>Data-plane "list models" (GET /openai/models): free; checks the endpoint and the credentials.</summary>
    public async Task ProbeAsync(LlmOptions options, HttpClient? httpClient, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        Validate(options);
        var endpoint = new Uri(options.Endpoint!.TrimEnd('/') + "/openai/models?api-version=" + ProbeApiVersion);
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);

        // One timeout for the whole probe: getting a keyless token can stall too.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            var token = await _probeCredential.Value
                .GetTokenAsync(new Azure.Core.TokenRequestContext([CognitiveServicesScope]), timeout.Token)
                .ConfigureAwait(false);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token.Token);
        }
        else
        {
            request.Headers.Add("api-key", options.ApiKey);
        }

        var client = httpClient ?? SharedProbeClient;
        using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Azure OpenAI answered HTTP {(int)response.StatusCode}", null, response.StatusCode);
        }
    }

    private const string ProbeApiVersion = "2024-10-21";

    private const string CognitiveServicesScope = "https://cognitiveservices.azure.com/.default";

    private static readonly HttpClient SharedProbeClient = new();

    public void ConfigureChatOptions(ChatOptions chatOptions, LlmOptions options)
    {
        ArgumentNullException.ThrowIfNull(chatOptions);
        chatOptions.Temperature = 0f;
    }

    public bool IsTransient(Exception exception) => exception is ClientResultException { Status: var status }
        && (status == 0 || LlmSettings.IsTransientStatus(status));
}
