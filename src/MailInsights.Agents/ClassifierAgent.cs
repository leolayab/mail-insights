using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Extraction;
using MailInsights.Core.Rules;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace MailInsights.Agents;

/// <summary>Classifier agent (small model): temperature 0, JSON schema output <see cref="ClassificationResult"/>.</summary>
public sealed class ClassifierAgent
{
    public const string Name = "classifier";

    private readonly ChatClientAgent _agent;
    private readonly ResilientAgentCall _call;

    public ClassifierAgent(IChatClient chatClient, LlmOptions options, ILoggerFactory? loggerFactory = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentNullException.ThrowIfNull(options);
        _agent = new ChatClientAgent(chatClient, AgentSetup.Options(Name, AgentInstructions.Classifier, options), loggerFactory);
        _call = new ResilientAgentCall(options, loggerFactory?.CreateLogger<ClassifierAgent>(), timeProvider);
    }

    public Task<AgentOutcome<ClassificationResult>> ClassifyAsync(
        CleanEmail email,
        RuleResult rules,
        TrustedSender? sender,
        CancellationToken ct)
    {
        var prompt = AgentPrompts.Classifier(email, rules, sender);
        return _call.RunAsync(
            email.Id,
            Name,
            token => _agent.RunAsync<ClassificationResult>(prompt, session: null, AgentJson.Options, options: null, token),
            IsWellFormed,
            ct);
    }

    /// <summary>Out-of-range output is invalid, not something to clamp.</summary>
    private static bool IsWellFormed(ClassificationResult r) =>
        Enum.IsDefined(r.Category) && r.Confidence is >= 0 and <= 1 && !double.IsNaN(r.Confidence) && r.Reason is not null;
}
