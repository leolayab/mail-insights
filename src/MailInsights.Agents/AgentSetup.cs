using System.Diagnostics;
using MailInsights.Agents.Providers;
using MailInsights.Agents.Telemetry;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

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

    /// <summary>
    /// The agent with Agent Framework's OpenTelemetry instrumentation (source "MailInsights.Agents"): one invoke_agent
    /// span per attempt with a nested chat span, both with token usage. Instrumented at agent level only, never also
    /// at chat client level, so spans are not duplicated. Inside the invoke_agent span a small middleware adds
    /// run.id, email.id, the invocation reason, the prompt version and the model name.
    /// </summary>
    /// <param name="telemetryName">gen_ai.agent.name: "classifier" or "extractor".</param>
    /// <param name="enableSensitiveData">
    /// Puts prompts and responses (EMAIL CONTENT) into spans. Must stay false with real email; the API only allows it
    /// in Development with Telemetry:EnableSensitiveData=true.
    /// </param>
    public static AIAgent Build(
        IChatClient chatClient,
        string telemetryName,
        string instructions,
        LlmOptions llm,
        string? model,
        bool enableSensitiveData,
        ILoggerFactory? loggerFactory,
        string? promptVersion,
        string? extractionKind = null)
    {
        var agent = new ChatClientAgent(chatClient, Options(telemetryName, instructions, llm), loggerFactory);
        return agent
            .AsBuilder()
            .UseOpenTelemetry(PipelineTelemetry.AgentsSourceName, cfg => cfg.EnableSensitiveData = enableSensitiveData)
            .Use(async (messages, session, options, next, ct) =>
            {
                if (Activity.Current is { Source.Name: PipelineTelemetry.AgentsSourceName } span)
                {
                    TelemetryContext.AddModelCallTags(span);
                    span.SetTag(PipelineTelemetry.Tags.AgentName, telemetryName);
                    if (promptVersion is not null)
                    {
                        span.SetTag(PipelineTelemetry.Tags.PromptVersion, promptVersion);
                    }
                    if (model is not null)
                    {
                        span.SetTag(PipelineTelemetry.Tags.RequestModel, model);
                    }

                    if (extractionKind is not null)
                    {
                        span.SetTag(PipelineTelemetry.Tags.ExtractionKind, extractionKind);
                    }
                }

                await next(messages, session, options, ct).ConfigureAwait(false);
            })
            .Build();
    }
}
