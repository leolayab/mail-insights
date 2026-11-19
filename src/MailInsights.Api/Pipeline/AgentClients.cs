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

    /// <summary>Agent name -> model or deployment name; empty in rules-only mode.</summary>
    public IReadOnlyDictionary<string, string> AgentModels { get; }

    /// <summary>Rules-only clients (no model).</summary>
    public static AgentClients RulesOnly() => new(
        new UnavailableChatClient(),
        new UnavailableChatClient(),
        new LlmOptions { RetryDelayMilliseconds = 0, TimeoutSeconds = 1 },
        modelConfigured: false);

    /// <summary>Real clients when the Llm settings are complete and valid, otherwise rules-only.</summary>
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
            return RulesOnly();
        }

        llm.Validate();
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
