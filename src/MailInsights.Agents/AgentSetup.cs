using MailInsights.Agents.Providers;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace MailInsights.Agents;

internal static class AgentSetup
{
    /// <summary>
    /// Single-turn, no tools, bounded output; the provider strategy adds its sampling and thinking settings
    /// (temperature 0 for Azure OpenAI, low-effort adaptive thinking and no temperature for Claude).
    /// </summary>
    public static ChatClientAgentOptions Options(string name, string instructions, LlmOptions llm)
    {
        var chatOptions = new ChatOptions
        {
            Instructions = instructions,
            MaxOutputTokens = llm.EffectiveMaxOutputTokens,
        };
        LlmProviders.For(llm).ConfigureChatOptions(chatOptions, llm);

        return new ChatClientAgentOptions { Name = name, ChatOptions = chatOptions };
    }
}
