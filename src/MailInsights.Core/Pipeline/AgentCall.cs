namespace MailInsights.Core.Pipeline;

/// <summary>
/// One agent call made for an email: which agent, how long it took (all attempts), the tokens it spent and whether
/// it produced a value. Holds no prompt or response text.
/// </summary>
public sealed record AgentCall(string Agent, TimeSpan Duration, TokenUsage? Tokens, bool Succeeded);
