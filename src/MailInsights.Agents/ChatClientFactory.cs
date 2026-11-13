using System.ClientModel;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;

namespace MailInsights.Agents;

/// <summary>
/// Builds the <see cref="IChatClient"/>s for the agents. Azure OpenAI by default; the agents only see IChatClient,
/// so another provider only needs another factory.
/// </summary>
public static class ChatClientFactory
{
    public static (IChatClient Classifier, IChatClient Extractor) CreateAzureOpenAI(LlmOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        var endpoint = new Uri(options.Endpoint!);
        var client = string.IsNullOrWhiteSpace(options.ApiKey)
            ? new AzureOpenAIClient(endpoint, new DefaultAzureCredential())
            : new AzureOpenAIClient(endpoint, new ApiKeyCredential(options.ApiKey));

        return (
            client.GetChatClient(options.ClassifierDeployment).AsIChatClient(),
            client.GetChatClient(options.ExtractorDeployment).AsIChatClient());
    }
}
