namespace MailInsights.Core;

/// <summary>Read-only access to a mailbox.</summary>
public interface IMailSource
{
    /// <summary>Summaries newest first, received at or after <paramref name="since"/> when given.</summary>
    Task<IReadOnlyList<EmailSummary>> ListMessagesAsync(DateTimeOffset? since, int limit, CancellationToken ct);

    /// <summary>The full message, or null when the id is unknown.</summary>
    Task<EmailMessage?> GetMessageAsync(string id, CancellationToken ct);
}
