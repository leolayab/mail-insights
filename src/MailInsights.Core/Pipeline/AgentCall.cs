namespace MailInsights.Core.Pipeline;

/// <summary>
/// One agent call made for an email: which agent, how long it took (all attempts), the tokens it spent, whether
/// it produced a value and why the model was called (<see cref="InvocationReasons"/>). Holds no prompt or response text.
/// </summary>
public sealed record AgentCall(string Agent, TimeSpan Duration, TokenUsage? Tokens, bool Succeeded, string? InvocationReason = null);

/// <summary>Why the pipeline called a model (telemetry tag and cost breakdown). Never anything else.</summary>
public static class InvocationReasons
{
    /// <summary>The rules matched no category (or not confidently enough).</summary>
    public const string RulesUnsure = "rules_unsure";

    /// <summary>The rules flagged the sender as suspicious, so the classifier decides.</summary>
    public const string SuspiciousSender = "suspicious_sender";

    /// <summary>A Purchases or Financial email needs its fields extracted.</summary>
    public const string ExtractionRequired = "extraction_required";

    public static IReadOnlyList<string> All { get; } = [RulesUnsure, SuspiciousSender, ExtractionRequired];
}
