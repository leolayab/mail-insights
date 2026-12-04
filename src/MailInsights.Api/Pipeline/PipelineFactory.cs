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
public sealed partial class PipelineFactory(
    AgentClients clients,
    IOptions<PipelineOptions> pipelineOptions,
    ILoggerFactory loggerFactory,
    TimeProvider timeProvider,
    AgentTelemetrySettings telemetry,
    IOptions<PricingOptions> pricing)
{
    private readonly ILogger _logger = loggerFactory.CreateLogger<PipelineFactory>();

    public PipelineOptions Options => pipelineOptions.Value;

    /// <summary>
    /// API runs cap emails per mailbox themselves (Runs:MaxEmailsPerAccount), so the pipeline's own cap is the list
    /// limit here; Pipeline:MaxEmailsPerRun applies to evals.
    /// </summary>
    /// <param name="ruleConfig">The rules, trusted senders and settings from the database (a run's snapshot).</param>
    public EmailPipeline Create(IMailSource source, CategorySet categories, RuleConfig ruleConfig) => new(
        source,
        categories,
        new RuleEngine(ruleConfig, categories, ruleId => LogRegexTimeout(ruleId)),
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

    /// <summary>The rule id only: the pattern is user data.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Rule {RuleId}: the subject regex timed out and counted as no match")]
    private partial void LogRegexTimeout(int ruleId);
}
