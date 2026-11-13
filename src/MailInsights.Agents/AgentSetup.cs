using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace MailInsights.Agents;

internal static class AgentSetup
{
    /// <summary>Deterministic, single-turn, no tools: temperature 0 and bounded output.</summary>
    public static ChatClientAgentOptions Options(string name, string instructions, LlmOptions llm) => new()
    {
        Name = name,
        ChatOptions = new ChatOptions
        {
            Instructions = instructions,
            Temperature = 0f,
            MaxOutputTokens = llm.MaxOutputTokens,
        },
    };
}
