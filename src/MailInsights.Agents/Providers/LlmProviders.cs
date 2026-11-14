namespace MailInsights.Agents.Providers;

/// <summary>Registry of provider strategies: the single place that maps <see cref="LlmProvider"/> to its strategy.</summary>
public static class LlmProviders
{
    private static readonly IReadOnlyDictionary<LlmProvider, ILlmProviderStrategy> Strategies =
        new ILlmProviderStrategy[] { new AzureOpenAIStrategy(), new AnthropicStrategy() }
            .ToDictionary(s => s.Provider);

    public static IReadOnlyCollection<LlmProvider> All => Strategies.Keys.ToList();

    public static ILlmProviderStrategy For(LlmProvider provider) =>
        Strategies.TryGetValue(provider, out var strategy)
            ? strategy
            : throw new InvalidOperationException($"Unknown LLM provider '{provider}'.");

    public static ILlmProviderStrategy For(LlmOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return For(options.Provider);
    }
}
