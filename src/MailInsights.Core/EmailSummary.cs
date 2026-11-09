namespace MailInsights.Core;

public sealed record EmailSummary(
    string Id,
    EmailAddress From,
    string Subject,
    DateTimeOffset ReceivedAt,
    string Snippet);
