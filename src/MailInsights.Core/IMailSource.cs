namespace MailInsights.Core;

/// <summary>Read-only access to a mailbox.</summary>
public interface IMailSource
{
    /// <summary>Summaries newest first, received at or after <paramref name="since"/> when given.</summary>
    Task<IReadOnlyList<EmailSummary>> ListMessagesAsync(DateTimeOffset? since, int limit, CancellationToken ct);

    /// <summary>
    /// One page of summaries oldest first, ordered by (ReceivedAt, Id): received at or after <paramref name="since"/>
    /// when given, and strictly after <paramref name="after"/> when given. Pass the last item of a page as the next
    /// cursor (<see cref="MailCursor.Of"/>); an empty page means there are no more emails.
    /// </summary>
    Task<IReadOnlyList<EmailSummary>> ListMessagesAfterAsync(DateTimeOffset? since, MailCursor? after, int limit, CancellationToken ct);

    /// <summary>The full message, or null when the id is unknown.</summary>
    Task<EmailMessage?> GetMessageAsync(string id, CancellationToken ct);

    /// <summary>
    /// Full messages for <paramref name="ids"/>, in the same order; unknown ids are left out. The default reads them
    /// one at a time; sources with a batch API (Gmail, Graph) override it to save round trips.
    /// </summary>
    async Task<IReadOnlyList<EmailMessage>> GetMessagesAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var messages = new List<EmailMessage>(ids.Count);
        foreach (var id in ids)
        {
            if (await GetMessageAsync(id, ct).ConfigureAwait(false) is { } message)
            {
                messages.Add(message);
            }
        }

        return messages;
    }
}
