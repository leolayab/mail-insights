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

    /// <summary>408, 429 and 5xx.</summary>
    public static bool IsTransientStatus(int status) =>
        status is (int)HttpStatusCode.RequestTimeout or (int)HttpStatusCode.TooManyRequests or >= 500;
}
