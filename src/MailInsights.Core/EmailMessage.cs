namespace MailInsights.Core;

/// <summary>
/// A full email. The positional members are kept as-is for compatibility;
/// <see cref="From"/> is the display form ("Name &lt;address&gt;") and
/// <see cref="Body"/> is the plain-text body.
/// </summary>
public sealed record EmailMessage(
    string Id,
    string From,
    string Subject,
    string Body,
    DateTimeOffset ReceivedAt)
{
    /// <summary>Structured sender, when the source provides it.</summary>
    public EmailAddress? Sender { get; init; }

    public IReadOnlyList<EmailAddress> To { get; init; } = [];

    public string? BodyHtml { get; init; }

    /// <summary>Attachment file names only.</summary>
    public IReadOnlyList<string> Attachments { get; init; } = [];
}
