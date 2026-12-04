using Microsoft.Extensions.AI;

namespace MailInsights.Agents.Providers;

/// <summary>
/// Strategy for one model provider. Everything provider-specific lives here: required settings, how the
/// <see cref="IChatClient"/>s are built, which sampling/thinking options the models accept and which errors are
/// worth one retry. The agents and the pipeline only see <see cref="IChatClient"/> and never branch on the provider.
/// </summary>
public interface ILlmProviderStrategy
{
    LlmProvider Provider { get; }

    /// <summary>Output token limit when "Llm:MaxOutputTokens" is not set.</summary>
    int DefaultMaxOutputTokens { get; }

    /// <summary>Required settings that are empty, as "Llm:Name".</summary>
    IReadOnlyList<string> MissingSettings(LlmOptions options);

    /// <summary>Throws <see cref="InvalidOperationException"/> when a provider setting is invalid.</summary>
    void Validate(LlmOptions options);

    /// <summary>
    /// Builds one client per agent. <paramref name="httpClient"/> replaces the SDK transport (tests, custom proxies).
    /// SDK-level retries are turned off: <see cref="ResilientAgentCall"/> owns the single retry policy.
    /// </summary>
    LlmClients CreateClients(LlmOptions options, HttpClient? httpClient = null);

    /// <summary>Adds the provider's sampling and thinking settings to an agent's chat options.</summary>
    void ConfigureChatOptions(ChatOptions chatOptions, LlmOptions options);

    /// <summary>
    /// A lightweight request that spends no tokens (a model lookup), for the readiness health check. Completes when the
    /// provider answered successfully; throws otherwise (network error, timeout, rejected credentials, unknown model).
    /// </summary>
    Task ProbeAsync(LlmOptions options, HttpClient? httpClient, CancellationToken ct);

    /// <summary>Provider SDK errors that are worth one retry (rate limit, server error, network).</summary>
    bool IsTransient(Exception exception);
}

/// <summary>The two chat clients the pipeline needs, plus whatever must be disposed with them.</summary>
public sealed class LlmClients(IChatClient classifier, IChatClient extractor, params IDisposable[] owned) : IDisposable
{
    public IChatClient Classifier { get; } = classifier;

    public IChatClient Extractor { get; } = extractor;

    public void Dispose()
    {
        Classifier.Dispose();
        Extractor.Dispose();
        foreach (var item in owned)
        {
            item.Dispose();
        }
    }
}
