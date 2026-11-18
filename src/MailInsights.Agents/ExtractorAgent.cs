using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Extraction;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace MailInsights.Agents;

/// <summary>
/// Extractor agent (medium model) for Purchases and Financial emails: temperature 0, JSON schema output with
/// literal evidence for every field. Its output is checked by EvidenceValidator before anything uses it.
/// </summary>
public sealed class ExtractorAgent
{
    public const string PurchaseName = "purchase-extractor";
    public const string StatementName = "statement-extractor";

    private readonly ChatClientAgent _purchase;
    private readonly ChatClientAgent _statement;
    private readonly ResilientAgentCall _call;

    public ExtractorAgent(IChatClient chatClient, LlmOptions options, ILoggerFactory? loggerFactory = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentNullException.ThrowIfNull(options);
        _purchase = new ChatClientAgent(chatClient, AgentSetup.Options(PurchaseName, AgentInstructions.PurchaseExtractor, options), loggerFactory);
        _statement = new ChatClientAgent(chatClient, AgentSetup.Options(StatementName, AgentInstructions.StatementExtractor, options), loggerFactory);
        _call = new ResilientAgentCall(options, loggerFactory?.CreateLogger<ExtractorAgent>(), timeProvider);
    }

    public Task<AgentOutcome<PurchaseData>> ExtractPurchaseAsync(CleanEmail email, CancellationToken ct)
    {
        var prompt = AgentPrompts.Extractor(email, EmailCategory.Purchases);
        return _call.RunAsync(
            email.Id,
            PurchaseName,
            token => _purchase.RunAsync<PurchaseData>(prompt, session: null, AgentJson.Options, options: null, token),
            validate: null,
            ct);
    }

    public Task<AgentOutcome<StatementData>> ExtractStatementAsync(CleanEmail email, CancellationToken ct)
    {
        var prompt = AgentPrompts.Extractor(email, EmailCategory.Financial);
        return _call.RunAsync(
            email.Id,
            StatementName,
            token => _statement.RunAsync<StatementData>(prompt, session: null, AgentJson.Options, options: null, token),
            validate: null,
            ct);
    }
}
