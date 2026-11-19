using System.Text.Json;
using MailInsights.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailInsights.Mcp;

/// <summary>
/// Read-only <see cref="IMailSource"/> over a folder of {id}.json files. Loaded once, then cached.
/// Messages are raw (unmasked) for deterministic C# code; snippets are masked. Model-facing
/// masking and wrapping happen in <see cref="MailTools"/>.
/// </summary>
public sealed class JsonFolderMailSource : IMailSource
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _folder;
    private readonly ILogger<JsonFolderMailSource> _logger;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private IReadOnlyList<EmailMessage>? _messages;
    private Dictionary<string, EmailMessage>? _byId;

    public JsonFolderMailSource(string folder, ILogger<JsonFolderMailSource>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        _folder = folder;
        _logger = logger ?? NullLogger<JsonFolderMailSource>.Instance;
    }

    public async Task<IReadOnlyList<EmailSummary>> ListMessagesAsync(DateTimeOffset? since, int limit, CancellationToken ct)
    {
        var messages = await LoadAsync(ct).ConfigureAwait(false);
        var take = MailLimits.ClampListLimit(limit);

        return messages
            .Where(m => since is null || m.ReceivedAt >= since.Value)
            .Take(take)
            .Select(ToSummary)
            .ToList();
    }

    private static EmailSummary ToSummary(EmailMessage m) => new(
        m.Id,
        m.Sender ?? new EmailAddress(string.Empty, m.From),
        m.Subject,
        m.ReceivedAt,
        // Mask before truncating so a number crossing the cutoff never leaks partially.
        Snippet.From(SensitiveDataMasker.Mask(m.Body)));

    public async Task<IReadOnlyList<EmailSummary>> ListMessagesAfterAsync(
        DateTimeOffset? since,
        MailCursor? after,
        int limit,
        CancellationToken ct)
    {
        var messages = await LoadAsync(ct).ConfigureAwait(false);
        var take = MailLimits.ClampListLimit(limit);

        return messages
            .Where(m => since is null || m.ReceivedAt >= since.Value)
            .Where(m => after is null || after.IsBefore(m.ReceivedAt, m.Id))
            .OrderBy(m => m.ReceivedAt.UtcDateTime)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .Take(take)
            .Select(ToSummary)
            .ToList();
    }

    public async Task<EmailMessage?> GetMessageAsync(string id, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        await LoadAsync(ct).ConfigureAwait(false);
        return _byId!.GetValueOrDefault(id.Trim());
    }

    private async Task<IReadOnlyList<EmailMessage>> LoadAsync(CancellationToken ct)
    {
        if (_messages is not null)
        {
            return _messages;
        }

        await _loadLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_messages is not null)
            {
                return _messages;
            }

            if (!Directory.Exists(_folder))
            {
                throw new DirectoryNotFoundException($"Email folder not found: {_folder}");
            }

            var loaded = new List<EmailMessage>();
            foreach (var file in Directory.EnumerateFiles(_folder, "*.json").Order(StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                await using var stream = File.OpenRead(file);
                var dto = await JsonSerializer.DeserializeAsync<EmailFile>(stream, JsonOptions, ct).ConfigureAwait(false);
                if (dto is null || string.IsNullOrWhiteSpace(dto.Id))
                {
                    _logger.LogWarning("Skipping {File}: missing id", Path.GetFileName(file));
                    continue;
                }

                loaded.Add(dto.ToMessage());
            }

            var duplicates = loaded.GroupBy(m => m.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (duplicates.Count > 0)
            {
                throw new InvalidDataException($"Duplicate email ids: {string.Join(", ", duplicates)}");
            }

            _byId = loaded.ToDictionary(m => m.Id, StringComparer.Ordinal);
            _messages = loaded
                .OrderByDescending(m => m.ReceivedAt)
                .ThenBy(m => m.Id, StringComparer.Ordinal)
                .ToList();

            // Count only: never log bodies.
            _logger.LogInformation("Loaded {Count} emails from {Folder}", _messages.Count, _folder);
            return _messages;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    private sealed record EmailFile(
        string Id,
        EmailAddress? From,
        IReadOnlyList<EmailAddress>? To,
        string? Subject,
        DateTimeOffset ReceivedAt,
        string? BodyText,
        string? BodyHtml,
        IReadOnlyList<string>? Attachments)
    {
        public EmailMessage ToMessage()
        {
            var from = From ?? new EmailAddress(string.Empty, string.Empty);
            return new EmailMessage(Id, from.ToString(), Subject ?? string.Empty, BodyText ?? string.Empty, ReceivedAt)
            {
                Sender = from,
                To = To ?? [],
                BodyHtml = BodyHtml,
                Attachments = Attachments ?? [],
            };
        }
    }
}
