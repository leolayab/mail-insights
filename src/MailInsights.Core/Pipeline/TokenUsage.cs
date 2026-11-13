namespace MailInsights.Core.Pipeline;

/// <summary>Model tokens spent on one email (or a whole run).</summary>
public sealed record TokenUsage(long InputTokens, long OutputTokens, long TotalTokens)
{
    public static TokenUsage Zero { get; } = new(0, 0, 0);

    public static TokenUsage operator +(TokenUsage a, TokenUsage b) =>
        new(a.InputTokens + b.InputTokens, a.OutputTokens + b.OutputTokens, a.TotalTokens + b.TotalTokens);

    /// <summary>Sum that keeps null when nothing was spent.</summary>
    public static TokenUsage? Add(TokenUsage? a, TokenUsage? b) => (a, b) switch
    {
        (null, null) => null,
        (null, _) => b,
        (_, null) => a,
        _ => a + b,
    };
}
