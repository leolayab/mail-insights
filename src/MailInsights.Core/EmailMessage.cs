namespace MailInsights.Core;

public sealed record EmailMessage(
    string Id,
    string From,
    string Subject,
    string Body,
    DateTimeOffset ReceivedAt);
