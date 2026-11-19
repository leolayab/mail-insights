namespace MailInsights.Core;

/// <summary>
/// Keyset position in a mailbox ordered oldest first by (ReceivedAt instant, Id ordinal). "After a cursor" means
/// strictly later, or the same instant with a greater id, so paging never skips or repeats an email.
/// </summary>
public sealed record MailCursor(DateTimeOffset ReceivedAt, string Id)
{
    public static MailCursor Of(EmailSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return new MailCursor(summary.ReceivedAt, summary.Id);
    }

    /// <summary>True when an email at (<paramref name="receivedAt"/>, <paramref name="id"/>) comes after this cursor.</summary>
    public bool IsBefore(DateTimeOffset receivedAt, string id)
    {
        var byTime = receivedAt.UtcDateTime.CompareTo(ReceivedAt.UtcDateTime);
        return byTime > 0 || (byTime == 0 && string.CompareOrdinal(id, Id) > 0);
    }
}
