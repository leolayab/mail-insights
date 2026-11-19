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

    public void ConfigureChatOptions(ChatOptions chatOptions, LlmOptions options)
    {
        ArgumentNullException.ThrowIfNull(chatOptions);
        chatOptions.Temperature = 0f;
    }

    public bool IsTransient(Exception exception) => exception is ClientResultException { Status: var status }
        && (status == 0 || LlmSettings.IsTransientStatus(status));
}
