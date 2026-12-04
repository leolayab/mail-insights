using MailInsights.Agents.Providers;
using Microsoft.Extensions.AI;

namespace MailInsights.Agents;

/// <summary>
/// Configuration section "Llm". <see cref="Provider"/> picks the strategy (Azure OpenAI by default, or Anthropic);
/// the strategy decides which settings are required. <see cref="ApiKey"/> comes only from the environment
/// (Llm__ApiKey) or user secrets, never from committed files.
/// </summary>
public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    public LlmProvider Provider { get; set; } = LlmProvider.AzureOpenAI;

    /// <summary>Azure OpenAI: the resource endpoint (required). Anthropic: optional custom base URL.</summary>
    public string? Endpoint { get; set; }

    /// <summary>Small model for classification: an Azure deployment name or a Claude model id (e.g. claude-haiku-5-5).</summary>
    public string? ClassifierDeployment { get; set; }

    /// <summary>Medium model for extraction: an Azure deployment name or a Claude model id (e.g. claude-sonnet-5-5).</summary>
    public string? ExtractorDeployment { get; set; }

    /// <summary>Output token limit per call; null uses the provider default (<see cref="EffectiveMaxOutputTokens"/>).</summary>
    public int? MaxOutputTokens { get; set; }

    /// <summary>Timeout of one model call (each attempt), in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Pause before the single retry, in milliseconds.</summary>
    public int RetryDelayMilliseconds { get; set; } = 1_000;

    /// <summary>
    /// Thinking effort for providers with hybrid reasoning models (Anthropic). Low keeps classification and
    /// extraction fast and cheap; None turns thinking off, which only some models accept (not Sonnet 5.5 or Opus 5.5).
    /// Ignored by Azure OpenAI.
    /// </summary>
    public ReasoningEffort ReasoningEffort { get; set; } = ReasoningEffort.Low;

    public string? ApiKey { get; set; }

    public int EffectiveMaxOutputTokens => MaxOutputTokens ?? LlmProviders.For(this).DefaultMaxOutputTokens;

    /// <summary>
    /// True when any model setting was filled in (endpoint, a model or deployment name, or the key). With settings
    /// missing too, the setup is incomplete rather than intentionally rules-only.
    /// </summary>
    public bool AnySettingSupplied =>
        !string.IsNullOrWhiteSpace(Endpoint)
        || !string.IsNullOrWhiteSpace(ClassifierDeployment)
        || !string.IsNullOrWhiteSpace(ExtractorDeployment)
        || !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>Names of the required settings that are empty for the selected provider, as "Llm:Name".</summary>
    public IReadOnlyList<string> MissingSettings() => LlmProviders.For(this).MissingSettings(this);

    /// <summary>Throws when a required setting is missing or a value is out of range.</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(Provider))
        {
            throw new InvalidOperationException($"{SectionName}:{nameof(Provider)} must be one of: {string.Join(", ", Enum.GetNames<LlmProvider>())}.");
        }

        LlmProviders.For(this).Validate(this);

        if (MaxOutputTokens is <= 0 || TimeoutSeconds <= 0 || RetryDelayMilliseconds < 0)
        {
            throw new InvalidOperationException(
                $"{SectionName}: MaxOutputTokens and TimeoutSeconds must be positive, RetryDelayMilliseconds not negative.");
        }
    }
}
