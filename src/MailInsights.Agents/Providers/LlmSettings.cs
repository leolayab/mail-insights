using System.Net;

namespace MailInsights.Agents.Providers;

/// <summary>Small helpers shared by the provider strategies.</summary>
internal static class LlmSettings
{
    public static IReadOnlyList<string> Missing(params (string Name, string? Value)[] settings) =>
        settings.Where(s => string.IsNullOrWhiteSpace(s.Value)).Select(s => $"{LlmOptions.SectionName}:{s.Name}").ToList();

    public static void RequireNoneMissing(ILlmProviderStrategy strategy, LlmOptions options)
    {
        var missing = strategy.MissingSettings(options);
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"Missing LLM settings for {strategy.Provider}: " + string.Join(", ", missing));
        }
    }

    public static void RequireHttps(string? endpoint, bool required)
    {
        if (!required && string.IsNullOrWhiteSpace(endpoint))
        {
            return;
        }

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException($"{LlmOptions.SectionName}:{nameof(LlmOptions.Endpoint)} must be an absolute https URL.");
        }
    }

    /// <summary>
    /// Rejects values still holding a .env.example placeholder ("your-resource", "your-small-model-deployment"...),
    /// which otherwise fail later as unreachable hosts or unknown models with no hint of the cause.
    /// </summary>
    public static void RejectPlaceholders(LlmOptions options)
    {
        foreach (var (name, value) in new[]
        {
            (nameof(LlmOptions.Endpoint), options.Endpoint),
            (nameof(LlmOptions.ClassifierDeployment), options.ClassifierDeployment),
            (nameof(LlmOptions.ExtractorDeployment), options.ExtractorDeployment),
        })
        {
            if (value?.Contains("your-", StringComparison.OrdinalIgnoreCase) == true)
            {
                throw new InvalidOperationException(
                    $"{LlmOptions.SectionName}:{name} is still the .env.example placeholder ('{value}'). Set a real value, or leave it empty if your provider does not use it.");
            }
        }
    }

    /// <summary>True for Azure OpenAI / Azure AI Services hosts.</summary>
    public static bool IsAzureOpenAIHost(string? endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
        && (uri.Host.EndsWith(".openai.azure.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".cognitiveservices.azure.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".services.ai.azure.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>408, 429 and 5xx.</summary>
    public static bool IsTransientStatus(int status) =>
        status is (int)HttpStatusCode.RequestTimeout or (int)HttpStatusCode.TooManyRequests or >= 500;
}
