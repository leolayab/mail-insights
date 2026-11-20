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

    public EmailPipeline Create(IMailSource source) => new(
        source,
        new RuleClassifier(rules),
        new ClassifierAgent(clients.Classifier, clients.Options, loggerFactory, timeProvider, telemetry.EnableSensitiveData),
        new ExtractorAgent(clients.Extractor, clients.Options, loggerFactory, timeProvider, telemetry.EnableSensitiveData),
        new EvidenceValidator(timeProvider),
        pipelineOptions.Value,
        loggerFactory.CreateLogger<EmailPipeline>(),
        call => pricing.Value.CostOf(
            clients.AgentModels.GetValueOrDefault(call.Agent),
            call.Tokens?.InputTokens ?? 0,
            call.Tokens?.OutputTokens ?? 0));
}
