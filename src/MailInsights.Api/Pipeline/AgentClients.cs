using MailInsights.Agents;
using MailInsights.Agents.Providers;
using Microsoft.Extensions.AI;

namespace MailInsights.Api.Pipeline;

/// <summary>
/// The model clients the pipeline uses, created once at startup. Without Llm settings it is rules-only: emails the
/// rules cannot decide go to review with ModelError.
/// </summary>
public sealed class AgentClients : IDisposable
{
    private readonly IDisposable? _owned;

    public AgentClients(IChatClient classifier, IChatClient extractor, LlmOptions options, bool modelConfigured, IDisposable? owned = null)
    {
        Classifier = classifier;
        Extractor = extractor;
        Options = options;
        ModelConfigured = modelConfigured;
        _owned = owned;
        AgentModels = modelConfigured
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ClassifierAgent.Name] = options.ClassifierDeployment ?? "unknown",
                [ExtractorAgent.PurchaseName] = options.ExtractorDeployment ?? "unknown",
                [ExtractorAgent.StatementName] = options.ExtractorDeployment ?? "unknown",
            }
            : new Dictionary<string, string>(StringComparer.Ordinal);
    }

    public IChatClient Classifier { get; }

    public IChatClient Extractor { get; }

    public LlmOptions Options { get; }

    public bool ModelConfigured { get; }

    /// <summary>
    /// Why the Llm settings are invalid (e.g. an Azure endpoint left in place for Anthropic); null when valid or
    /// absent. Runs refuse to start with this message instead of sending every email to review.
    /// </summary>
    public string? ConfigurationError { get; private init; }

    /// <summary>
    /// Required settings still missing when SOME model settings were filled in (e.g. model ids without a key). Runs
    /// stay rules-only as before; the model-provider health check reports it. Empty when intentionally rules-only.
    /// </summary>
    public IReadOnlyList<string> IncompleteSettings { get; private init; } = [];

    /// <summary>Agent name -> model or deployment name; empty in rules-only mode.</summary>
    public IReadOnlyDictionary<string, string> AgentModels { get; }

    /// <summary>Rules-only clients (no model).</summary>
    public static AgentClients RulesOnly() => new(
        new UnavailableChatClient(),
        new UnavailableChatClient(),
        new LlmOptions { RetryDelayMilliseconds = 0, TimeoutSeconds = 1 },
        modelConfigured: false);

    /// <summary>Rules-only because some model settings were filled in and others are missing.</summary>
    public static AgentClients Incomplete(IReadOnlyList<string> missing) => new(
        new UnavailableChatClient(),
        new UnavailableChatClient(),
        new LlmOptions { RetryDelayMilliseconds = 0, TimeoutSeconds = 1 },
        modelConfigured: false)
    {
        IncompleteSettings = missing,
    };

    /// <summary>No model, with the reason the Llm settings were rejected.</summary>
    public static AgentClients Invalid(string reason) => new(
        new UnavailableChatClient(),
        new UnavailableChatClient(),
        new LlmOptions { RetryDelayMilliseconds = 0, TimeoutSeconds = 1 },
        modelConfigured: false)
    {
        ConfigurationError = reason,
    };

    /// <summary>
    /// Real clients when the Llm settings are complete and valid; rules-only when they are absent; and, when they
    /// are present but invalid, no model plus <see cref="ConfigurationError"/> (logged as an error).
    /// </summary>
    public static AgentClients FromConfiguration(IConfiguration configuration, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var llm = new LlmOptions();
        configuration.GetSection(LlmOptions.SectionName).Bind(llm);
        if (llm.MissingSettings() is { Count: > 0 } missing)
        {
            logger.LogWarning(
                "No model configured (missing {Missing}): runs are rules-only and undecided emails go to review",
                string.Join(", ", missing));
            return llm.AnySettingSupplied ? Incomplete(missing) : RulesOnly();
        }

        try
        {
            llm.Validate();
        }
        catch (InvalidOperationException ex)
        {
            logger.LogError("Invalid model settings: {Reason} Runs will fail until this is fixed in .env (then recreate the container).", ex.Message);
            return Invalid(ex.Message);
        }

        var clients = LlmProviders.For(llm).CreateClients(llm);
        logger.LogInformation(
            "Model provider {Provider}: classifier {Classifier}, extractor {Extractor}",
            llm.Provider,
            llm.ClassifierDeployment,
            llm.ExtractorDeployment);
        return new AgentClients(clients.Classifier, clients.Extractor, llm, modelConfigured: true, clients);
    }

    public void Dispose() => _owned?.Dispose();
}
