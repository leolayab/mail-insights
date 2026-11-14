namespace MailInsights.Agents.Providers;

/// <summary>Which model provider the agents use. Selected with the "Llm:Provider" setting.</summary>
public enum LlmProvider
{
    /// <summary>Azure OpenAI deployments (default).</summary>
    AzureOpenAI,

    /// <summary>Claude models through the Claude API (Anthropic).</summary>
    Anthropic,
}
