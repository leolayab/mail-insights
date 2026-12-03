using MailInsights.Agents;
using MailInsights.Api.Telemetry;
using MailInsights.Core;
using MailInsights.Core.Categories;
using MailInsights.Core.Rules;
using MailInsights.Core.Validation;
using Microsoft.Extensions.Options;

namespace MailInsights.Api.Pipeline;

/// <summary>
/// Builds an <see cref="EmailPipeline"/> over a run's mail source with the shared rules and model clients, and the
/// run's snapshot of the active categories (the classifier's prompt, schema and prompt version come from it).
/// </summary>
public sealed class PipelineFactory(
    AgentClients clients,
    RulesConfig rules,
    IOptions<PipelineOptions> pipelineOptions,
    ILoggerFactory loggerFactory,
    TimeProvider timeProvider,
    AgentTelemetrySettings telemetry,
    IOptions<PricingOptions> pricing)
{
    public PipelineOptions Options => pipelineOptions.Value;

    private RulesConfig SpoofingChecksOnly { get; } = rules with
    {
        KindWeights = new Dictionary<SenderKind, IReadOnlyDictionary<string, double>>(),
        Keywords = new Dictionary<string, CategoryKeywords>(),
    };

    /// <summary>
    /// API runs cap emails per mailbox themselves (Runs:MaxEmailsPerAccount), so the pipeline's own cap is the list
    /// limit here; Pipeline:MaxEmailsPerRun applies to evals.
    /// </summary>
    /// <param name="demoMailbox">
    /// True only for the Json demo mailbox: the demo rules in config/rules.json (keyword and sender-kind weights keyed by
    /// category NAME) are fictional and written for that dataset. Real mailboxes keep the trusted-sender and spoofing
    /// checks but get no weights, so a real category named like a demo one never inherits them; the model decides.
    /// </param>
    public EmailPipeline Create(IMailSource source, CategorySet categories, bool demoMailbox) => new(
        source,
        categories,
        new RuleClassifier(demoMailbox ? rules : SpoofingChecksOnly, categories),
        new ClassifierAgent(clients.Classifier, clients.Options, categories, loggerFactory, timeProvider, telemetry.EnableSensitiveData),
        new ExtractorAgent(
            clients.Extractor, clients.Options, loggerFactory, timeProvider, telemetry.EnableSensitiveData, PromptHash.PipelineVersion(categories)),
        new EvidenceValidator(timeProvider),
        new PipelineOptions { MaxEmailsPerRun = MailLimits.MaxListLimit, MinConfidence = pipelineOptions.Value.MinConfidence },
        loggerFactory.CreateLogger<EmailPipeline>(),
        call => pricing.Value.CostOf(
            clients.AgentModels.GetValueOrDefault(call.Agent),
            call.Tokens?.InputTokens ?? 0,
            call.Tokens?.OutputTokens ?? 0));
}
