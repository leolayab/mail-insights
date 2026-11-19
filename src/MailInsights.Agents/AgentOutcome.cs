using MailInsights.Core.Pipeline;

namespace MailInsights.Agents;

/// <summary>
/// Result of one agent call after retries: a value, or a failure reason (<see cref="ReviewReasons.ParseError"/> or
/// <see cref="ReviewReasons.ModelError"/>). Tokens and <see cref="Duration"/> include every attempt.
/// </summary>
public sealed record AgentOutcome<T>(T? Value, TokenUsage? Tokens, string? Failure)
    where T : class
{
    /// <summary>Wall time of the whole call, retries and retry delays included.</summary>
    public TimeSpan Duration { get; init; }

    public static AgentOutcome<T> Success(T value, TokenUsage? tokens) => new(value, tokens, null);

    public static AgentOutcome<T> Failed(string reason, TokenUsage? tokens) => new(null, tokens, reason);
}
