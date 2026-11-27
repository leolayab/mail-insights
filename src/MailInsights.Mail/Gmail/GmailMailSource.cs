using System.Diagnostics;
using MailInsights.Core;

namespace MailInsights.Mail.Gmail;

/// <summary>Builds the users.messages.list query.</summary>
public static class GmailQuery
{
    /// <summary>
    /// "after:&lt;unix seconds&gt;" (when <paramref name="since"/> is given) plus exclusions: spam and trash (also excluded by
    /// includeSpamTrash=false), drafts, sent mail and chats, so only received mail is read. Gmail's after: is
    /// exclusive and in whole seconds, so the query starts one second before the floor; the exact floor is then applied
    /// in memory to internalDate.
    /// </summary>
    public static string Build(DateTimeOffset? since)
    {
        var exclusions = "-in:spam -in:trash -in:drafts -in:sent -in:chats";
        return since is { } floor
            ? $"after:{AfterSeconds(floor).ToString(System.Globalization.CultureInfo.InvariantCulture)} {exclusions}"
            : exclusions;
    }

    /// <summary>The unix seconds used in after: for a floor (one second earlier, see <see cref="Build"/>).</summary>
    public static long AfterSeconds(DateTimeOffset floor) => floor.ToUnixTimeSeconds() - 1;
}

/// <summary>Limits for one Gmail source.</summary>
public sealed record GmailSourceSettings
{
    /// <summary>
    /// Safety limit on ids per listing. Every id is listed down to the true oldest one (so the oldest-first order and the
    /// watermark stay correct); above this limit the read fails with <see cref="MailListingTooLargeException"/> instead
    /// of silently dropping mail.
    /// </summary>
    public int MaxListedIds { get; init; } = 50_000;

    /// <summary>Longest text and HTML body kept per email (each), in characters.</summary>
    public int MaxBodyChars { get; init; } = 100_000;

    public int BatchSize { get; init; } = GoogleGmailApi.MaxBatchSize;
}

/// <summary>
/// Read-only <see cref="IMailSource"/> over one Gmail account, valid for one run. Ids are namespaced by account
/// ("gmail:&lt;account id&gt;:&lt;Gmail id&gt;"): Gmail ids are unique only within one mailbox, so two connected mailboxes never
/// share an email row, and a source only ever fetches its own account's ids. Listing pages through every id after the
/// floor (cheap), then fetches metadata in batches of up to 50 from the oldest end and orders by (internalDate, id).
/// A page is returned only once a batch newer than its last email was seen (so a group of emails sharing one
/// internalDate is always complete), plus one extra batch for small differences in Gmail's list order: runs read
/// oldest first and the watermark never skips mail. Bodies are fetched only by <see cref="GetMessagesAsync"/>, one batch per page.
/// Metadata seen during the run is kept in memory for the run; bodies are never cached or stored.
/// </summary>
public sealed class GmailMailSource : IMailSource
{
    public const string ProviderPrefix = "gmail:";

    private readonly IGmailApi _api;
    private readonly GmailSourceSettings _settings;
    private readonly string _prefix;
    private readonly Dictionary<string, EmailSummary> _metadata = new(StringComparer.Ordinal);
    private string? _listedQuery;
    private List<string> _newestFirst = [];
    private int _walkedFromOldest;
    private DateTimeOffset? _lastBatchNewest;

    public GmailMailSource(IGmailApi api, Guid accountId, GmailSourceSettings? settings = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _settings = settings ?? new GmailSourceSettings();
        ArgumentOutOfRangeException.ThrowIfLessThan(_settings.BatchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(_settings.BatchSize, GoogleGmailApi.MaxBatchSize);
        ArgumentOutOfRangeException.ThrowIfLessThan(_settings.MaxListedIds, 1);
        _prefix = IdPrefixFor(accountId);
    }

    /// <summary>"gmail:&lt;account id, 32 hex&gt;:".</summary>
    public static string IdPrefixFor(Guid accountId) => $"{ProviderPrefix}{accountId:N}:";

    /// <summary>The Gmail id inside one of THIS account's ids; empty for any other id (another account or provider).</summary>
    public string ToRawId(string id) =>
        id.StartsWith(_prefix, StringComparison.Ordinal) ? id[_prefix.Length..] : string.Empty;

    public async Task<IReadOnlyList<EmailSummary>> ListMessagesAsync(DateTimeOffset? since, int limit, CancellationToken ct)
    {
        var take = MailLimits.ClampListLimit(limit);
        var ids = await ListIdsAsync(since, ct).ConfigureAwait(false);
        var missing = ids.Take(take).Where(id => !_metadata.ContainsKey(id)).ToList();
        await FetchMetadataAsync(missing, ct).ConfigureAwait(false);
        return ids.Take(take)
            .Where(_metadata.ContainsKey)
            .Select(id => _metadata[id])
            .Where(s => since is null || s.ReceivedAt >= since.Value)
            .OrderByDescending(s => s.ReceivedAt.UtcDateTime)
            .ThenByDescending(s => s.Id, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<IReadOnlyList<EmailSummary>> ListMessagesAfterAsync(DateTimeOffset? since, MailCursor? after, int limit, CancellationToken ct)
    {
        var take = MailLimits.ClampListLimit(limit);
        await ListIdsAsync(since ?? after?.ReceivedAt, ct).ConfigureAwait(false);

        bool Wanted(EmailSummary s) =>
            (since is null || s.ReceivedAt >= since.Value) && (after is null || after.IsBefore(s.ReceivedAt, s.Id));

        List<EmailSummary> Page() => _metadata.Values
            .Where(Wanted)
            .OrderBy(s => s.ReceivedAt.UtcDateTime)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .Take(take)
            .ToList();

        // Gmail lists newest first, so walk from the oldest end. The page is final only when the last batch read holds
        // an email strictly newer than the page's last one (a tie group sharing that internalDate is then complete,
        // however large), plus one extra batch that absorbs small differences between Gmail's list order and internalDate.
        var extra = 0;
        var oldestFirst = Enumerable.Reverse(_newestFirst).ToList();
        while (_walkedFromOldest < oldestFirst.Count)
        {
            var page = Page();
            if (page.Count >= take && _lastBatchNewest is { } newest && newest > page[^1].ReceivedAt && extra++ >= 1)
            {
                break;
            }

            var window = oldestFirst.Skip(_walkedFromOldest).Take(_settings.BatchSize).ToList();
            _walkedFromOldest += window.Count;
            await FetchMetadataAsync(window.Where(id => !_metadata.ContainsKey(id)).ToList(), ct).ConfigureAwait(false);
            var seen = window.Where(_metadata.ContainsKey).Select(id => _metadata[id].ReceivedAt).ToList();
            if (seen.Count > 0)
            {
                _lastBatchNewest = seen.Max();
            }
        }

        return Page();
    }

    public async Task<EmailMessage?> GetMessageAsync(string id, CancellationToken ct) =>
        (await GetMessagesAsync([id], ct).ConfigureAwait(false)).FirstOrDefault();

    public async Task<IReadOnlyList<EmailMessage>> GetMessagesAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var raw = ids.Select(ToRawId).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var result = new List<EmailMessage>(raw.Count);
        foreach (var chunk in raw.Chunk(_settings.BatchSize))
        {
            var messages = await GetBatchTracedAsync(chunk, GmailFormat.Full, ct).ConfigureAwait(false);
            result.AddRange(messages.Select(m => GmailMimeParser.Parse(m, _prefix + m.Id, _settings.MaxBodyChars)));
        }

        return result;
    }

    /// <summary>
    /// Every id for the floor (newest first), down to the true oldest one, listed once per query and source.
    /// </summary>
    /// <exception cref="MailListingTooLargeException">More than MaxListedIds ids: nothing is dropped silently.</exception>
    private async Task<IReadOnlyList<string>> ListIdsAsync(DateTimeOffset? floor, CancellationToken ct)
    {
        var query = GmailQuery.Build(floor);
        if (_listedQuery == query)
        {
            return _newestFirst;
        }

        using var span = MailTelemetry.Source.StartActivity(MailTelemetry.Spans.List, ActivityKind.Client);
        span?.SetTag(MailTelemetry.Tags.Provider, "gmail");
        var ids = new List<string>();
        var pages = 0;
        string? token = null;
        try
        {
            do
            {
                var page = await _api.ListIdsAsync(query, token, ct).ConfigureAwait(false);
                pages++;
                ids.AddRange(page.Ids.Select(id => _prefix + id));
                token = page.NextPageToken;
                if (ids.Count > _settings.MaxListedIds)
                {
                    throw new MailListingTooLargeException(GoogleGmailApi.ProviderName, _settings.MaxListedIds, floor);
                }
            }
            while (token is not null);
        }
        catch (Exception ex)
        {
            span?.SetTag(MailTelemetry.Tags.Outcome, ex is MailConnectionExpiredException ? MailTelemetry.Outcomes.AuthExpired : MailTelemetry.Outcomes.Error);
            span?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            throw;
        }

        span?.SetTag(MailTelemetry.Tags.PageCount, pages);
        span?.SetTag(MailTelemetry.Tags.MessageCount, ids.Count);
        span?.SetTag(MailTelemetry.Tags.Outcome, MailTelemetry.Outcomes.Success);

        _listedQuery = query;
        _newestFirst = ids.Distinct(StringComparer.Ordinal).ToList();
        _walkedFromOldest = 0;
        _lastBatchNewest = null;
        return _newestFirst;
    }

    private async Task FetchMetadataAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        foreach (var chunk in ids.Select(ToRawId).Where(id => id.Length > 0).Chunk(_settings.BatchSize))
        {
            var messages = await GetBatchTracedAsync(chunk, GmailFormat.Metadata, ct).ConfigureAwait(false);
            foreach (var message in messages)
            {
                var id = _prefix + message.Id;
                _metadata[id] = GmailMimeParser.ParseSummary(message, id);
            }
        }
    }

    private async Task<IReadOnlyList<Google.Apis.Gmail.v1.Data.Message>> GetBatchTracedAsync(string[] rawIds, GmailFormat format, CancellationToken ct)
    {
        using var span = MailTelemetry.Source.StartActivity(MailTelemetry.Spans.GetBatch, ActivityKind.Client);
        span?.SetTag(MailTelemetry.Tags.Provider, "gmail");
        span?.SetTag(MailTelemetry.Tags.BatchSize, rawIds.Length);
        span?.SetTag("mail.format", format == GmailFormat.Full ? "full" : "metadata");
        try
        {
            var messages = await _api.GetBatchAsync(rawIds, format, ct).ConfigureAwait(false);
            span?.SetTag(MailTelemetry.Tags.MessageCount, messages.Count);
            span?.SetTag(MailTelemetry.Tags.Outcome, MailTelemetry.Outcomes.Success);
            return messages;
        }
        catch (Exception ex)
        {
            span?.SetTag(MailTelemetry.Tags.Outcome, ex is MailConnectionExpiredException ? MailTelemetry.Outcomes.AuthExpired : MailTelemetry.Outcomes.Error);
            span?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            throw;
        }
    }
}
