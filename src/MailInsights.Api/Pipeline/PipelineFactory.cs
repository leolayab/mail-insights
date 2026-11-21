using MailInsights.Agents;
using MailInsights.Api.Telemetry;
using MailInsights.Core;
using MailInsights.Core.Rules;
using MailInsights.Core.Validation;
using Microsoft.Extensions.Options;

namespace MailInsights.Api.Pipeline;

/// <summary>Builds an <see cref="EmailPipeline"/> over a run's mail source with the shared rules and model clients.</summary>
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

    /// <summary>
    /// API runs cap emails per mailbox themselves (Runs:MaxEmailsPerAccount), so the pipeline's own cap is the list
    /// limit here; Pipeline:MaxEmailsPerRun applies to evals.
    /// </summary>
    public EmailPipeline Create(IMailSource source) => new(
        source,
        new RuleClassifier(rules),
        new ClassifierAgent(clients.Classifier, clients.Options, loggerFactory, timeProvider, telemetry.EnableSensitiveData),
        new ExtractorAgent(clients.Extractor, clients.Options, loggerFactory, timeProvider, telemetry.EnableSensitiveData),
        new EvidenceValidator(timeProvider),
        new PipelineOptions { MaxEmailsPerRun = MailLimits.MaxListLimit, MinConfidence = pipelineOptions.Value.MinConfidence },
        loggerFactory.CreateLogger<EmailPipeline>(),
        call => pricing.Value.CostOf(
            clients.AgentModels.GetValueOrDefault(call.Agent),
            call.Tokens?.InputTokens ?? 0,
            call.Tokens?.OutputTokens ?? 0));
}
