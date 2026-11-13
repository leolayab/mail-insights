namespace MailInsights.Agents;

/// <summary>
/// Configuration section "Llm". Endpoint and deployment names are not secret; <see cref="ApiKey"/> comes only from
/// the environment (Llm__ApiKey) or user secrets. Without an API key, <c>DefaultAzureCredential</c> is used.
/// </summary>
public sealed class LlmOptions
{
    public const string SectionName = "Llm";

    public string? Endpoint { get; set; }

    /// <summary>Small model deployment for classification.</summary>
    public string? ClassifierDeployment { get; set; }

    /// <summary>Medium model deployment for extraction.</summary>
    public string? ExtractorDeployment { get; set; }

    public int MaxOutputTokens { get; set; } = 800;

    /// <summary>Timeout of one model call (each attempt), in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Pause before the single retry, in milliseconds.</summary>
    public int RetryDelayMilliseconds { get; set; } = 1_000;

    public string? ApiKey { get; set; }

    /// <summary>Names of the required settings that are empty, as "Llm:Name".</summary>
    public IReadOnlyList<string> MissingSettings()
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(Endpoint))
        {
            missing.Add($"{SectionName}:{nameof(Endpoint)}");
        }

        if (string.IsNullOrWhiteSpace(ClassifierDeployment))
        {
            missing.Add($"{SectionName}:{nameof(ClassifierDeployment)}");
        }

        if (string.IsNullOrWhiteSpace(ExtractorDeployment))
        {
            missing.Add($"{SectionName}:{nameof(ExtractorDeployment)}");
        }

        return missing;
    }

    /// <summary>Throws when a required setting is missing or a number is out of range.</summary>
    public void Validate()
    {
        var missing = MissingSettings();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException("Missing LLM settings: " + string.Join(", ", missing));
        }

        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException($"{SectionName}:{nameof(Endpoint)} must be an absolute https URL.");
        }

        if (MaxOutputTokens <= 0 || TimeoutSeconds <= 0 || RetryDelayMilliseconds < 0)
        {
            throw new InvalidOperationException(
                $"{SectionName}: MaxOutputTokens and TimeoutSeconds must be positive, RetryDelayMilliseconds not negative.");
        }
    }
}
