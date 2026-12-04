using MailInsights.Core.Categories;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Extraction;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace MailInsights.Agents;

/// <summary>
/// Extractor agent (medium model) for emails in a category with Purchase or Statement extraction: temperature 0, JSON schema output with
/// literal evidence for every field. Its output is checked by EvidenceValidator before anything uses it.
/// </summary>
public sealed class ExtractorAgent
{
    public const string PurchaseName = "purchase-extractor";
    public const string StatementName = "statement-extractor";

    /// <summary>gen_ai.agent.name of both extractors; the kind is in mailinsights.extraction.kind.</summary>
    public const string TelemetryName = "extractor";

    private readonly AIAgent _purchase;
    private readonly AIAgent _statement;
    private readonly ResilientAgentCall _call;

    /// <param name="enableSensitiveTelemetry">Prompts and responses in spans; must stay false with real email.</param>
    public ExtractorAgent(
        IChatClient chatClient,
        LlmOptions options,
        ILoggerFactory? loggerFactory = null,
        TimeProvider? timeProvider = null,
        bool enableSensitiveTelemetry = false,
        string? promptVersion = null)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentNullException.ThrowIfNull(options);
        var model = options.ExtractorDeployment;
        _purchase = AgentSetup.Build(
            chatClient, TelemetryName, AgentInstructions.PurchaseExtractor, options, model, enableSensitiveTelemetry, loggerFactory, promptVersion, "purchase");
        _statement = AgentSetup.Build(
            chatClient, TelemetryName, AgentInstructions.StatementExtractor, options, model, enableSensitiveTelemetry, loggerFactory, promptVersion, "statement");
        _call = new ResilientAgentCall(options, loggerFactory?.CreateLogger<ExtractorAgent>(), timeProvider);
    }

    public Task<AgentOutcome<PurchaseData>> ExtractPurchaseAsync(CleanEmail email, CancellationToken ct)
    {
        var prompt = AgentPrompts.Extractor(email, ExtractionType.Purchase);
        return _call.RunAsync(
            email.Id,
            PurchaseName,
            token => _purchase.RunAsync<PurchaseData>(prompt, session: null, AgentJson.Options, options: null, token),
            validate: null,
            ct);
    }

    public Task<AgentOutcome<StatementData>> ExtractStatementAsync(CleanEmail email, CancellationToken ct)
    {
        var prompt = AgentPrompts.Extractor(email, ExtractionType.Statement);
        return _call.RunAsync(
            email.Id,
            StatementName,
            token => _statement.RunAsync<StatementData>(prompt, session: null, AgentJson.Options, options: null, token),
            validate: null,
            ct);
    }
}
