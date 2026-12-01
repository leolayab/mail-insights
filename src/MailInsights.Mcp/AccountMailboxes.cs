using MailInsights.Core;
using MailInsights.Data.Entities;
using MailInsights.Mail;
using MailInsights.Mail.Gmail;
using ModelContextProtocol;

namespace MailInsights.Mcp;

/// <summary>The demo mailbox (Json dataset) as a provider, so readiness and status work the same as in the API.</summary>
public sealed class DemoMailProvider(IMailSource demo) : IMailProvider
{
    public string Key => MailAccount.DemoProvider;

    public string DisplayName => JsonMailboxes.DemoName;

    public OAuthProviderSettings? OAuth => null;

    public TimeSpan WatermarkOverlap => TimeSpan.Zero;

    public int? InitialLookbackDays => null;

    public Task<string> GetAccountAddressAsync(string accessToken, CancellationToken ct) =>
        throw new NotSupportedException("The demo mailbox has no account address.");

    public IMailSource CreateSource(MailAccountRef account, ITokenProvider tokens) => demo;
}

/// <summary>
/// Mcp:MailSource=Accounts: the mailboxes connected in the dashboard. Read-only towards the mailboxes AND the database:
/// rows are read fresh per call, refresh tokens are decrypted in memory, access tokens stay in memory, and nothing is
/// ever written back (no refresh-token update, no ExpiredAt). An expired connection is reported to the client instead.
/// </summary>
public sealed class AccountMailboxes(
    ReadOnlyAccountStore store,
    MailProviderRegistry providers,
    AccountSecrets secrets,
    OAuthClient oauth,
    AccessTokenCache cache,
    TimeProvider time) : IMailboxes
{
    public async Task<IReadOnlyList<MailboxInfo>> ListAsync(CancellationToken ct)
    {
        var accounts = await LoadAsync(ct).ConfigureAwait(false);
        return accounts
            .OrderByDescending(a => a.IsDemo)
            .ThenBy(a => a.Provider, StringComparer.Ordinal)
            .ThenBy(a => a.CreatedAt)
            .Select(ToInfo)
            .ToList();
    }

    public async Task<IReadOnlyList<IMailSource>> SourcesForListAsync(Guid? accountId, CancellationToken ct)
    {
        var accounts = await LoadAsync(ct).ConfigureAwait(false);
        if (accountId is { } id)
        {
            return [SourceFor(Readable(Find(accounts, id)))];
        }

        // Without account_id: every enabled mailbox that can be read now (an expired one is skipped, not an error).
        return accounts
            .Where(a => a.Enabled && Problem(a) is null)
            .OrderByDescending(a => a.IsDemo)
            .ThenBy(a => a.CreatedAt)
            .Select(SourceFor)
            .ToList();
    }

    public async Task<IMailSource?> SourceForMessageAsync(string messageId, Guid? accountId, CancellationToken ct)
    {
        var accounts = await LoadAsync(ct).ConfigureAwait(false);
        var owner = OwnerOf(messageId);
        if (accountId is { } id)
        {
            var account = Readable(Find(accounts, id));
            return owner == account.Id ? SourceFor(account) : null;
        }

        return accounts.FirstOrDefault(a => a.Id == owner) is { } match ? SourceFor(Readable(match)) : null;
    }

    /// <summary>Which account an id belongs to: "gmail:&lt;account&gt;:..." ids name it; anything else is the demo dataset.</summary>
    private static Guid OwnerOf(string messageId)
    {
        if (messageId.StartsWith(GmailMailSource.ProviderPrefix, StringComparison.Ordinal))
        {
            var rest = messageId[GmailMailSource.ProviderPrefix.Length..];
            var colon = rest.IndexOf(':', StringComparison.Ordinal);
            return colon > 0 && Guid.TryParseExact(rest[..colon], "N", out var id) ? id : Guid.Empty;
        }

        return MailAccount.DemoAccountId;
    }

    private async Task<IReadOnlyList<MailAccount>> LoadAsync(CancellationToken ct)
    {
        try
        {
            return await store.ListAsync(ct).ConfigureAwait(false);
        }
        catch (FileNotFoundException ex)
        {
            throw new McpException(ex.Message);
        }
        catch (MailDatabaseUnavailableException ex)
        {
            throw new McpException(ex.Message);
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            throw new McpException("The MailInsights database could not be read (is the data volume mounted?).");
        }
    }

    private static MailAccount Find(IReadOnlyList<MailAccount> accounts, Guid id) =>
        accounts.FirstOrDefault(a => a.Id == id)
        ?? throw new McpException($"Unknown account '{id}'. Use list_accounts to see the mailboxes.");

    /// <summary>The account, or a clear tool error when it is switched off or cannot be read.</summary>
    private MailAccount Readable(MailAccount account)
    {
        if (!account.Enabled)
        {
            throw new McpException($"Mailbox {account.DisplayName} is disabled; enable it from the dashboard Settings.");
        }

        return Problem(account) is { } problem ? throw new McpException(ForClient(problem)) : account;
    }

    private string? Problem(MailAccount account) =>
        MailAccountReadiness.Problem(account.Provider, account.EncryptedRefreshToken is not null, account.ExpiredAt, providers);

    private IMailSource SourceFor(MailAccount account)
    {
        var provider = providers.Get(account.Provider);
        var source = provider.CreateSource(
            new MailAccountRef(account.Id, account.Provider),
            new AccountTokenProvider(account.Id, account.EncryptedRefreshToken, provider, secrets, oauth, cache));
        return provider.InitialLookbackDays is { } days ? new LookbackMailSource(source, TimeSpan.FromDays(days), time) : source;
    }

    private MailboxInfo ToInfo(MailAccount account)
    {
        var providerName = providers.TryGet(account.Provider, out var provider) ? provider.DisplayName : account.Provider;
        var problem = Problem(account);
        var status = problem switch
        {
            null => account.Enabled ? MailboxStatus.Ready : MailboxStatus.Disabled,
            _ when account.EncryptedRefreshToken is null && !account.IsDemo => MailboxStatus.Disconnected,
            _ when account.ExpiredAt is not null => MailboxStatus.Expired,
            _ => MailboxStatus.NotConfigured,
        };
        return new MailboxInfo(account.Id, account.Provider, providerName, account.DisplayName, account.Enabled, status, problem is null ? null : ForClient(problem));
    }

    /// <summary>Messages written for the dashboard say "from Settings"; here the client must know it is the dashboard's.</summary>
    internal static string ForClient(string problem) => problem
        .Replace("from Settings", "from the dashboard Settings", StringComparison.Ordinal)
        .Replace("(client id and secret are missing)", "for the MCP server (set GOOGLE_CLIENT_ID and GOOGLE_CLIENT_SECRET on the mcp service)", StringComparison.Ordinal);
}

/// <summary>
/// For providers with a first-run lookback (Gmail): list_messages without "since" reads the last N days instead of
/// listing a whole real mailbox.
/// </summary>
internal sealed class LookbackMailSource(IMailSource inner, TimeSpan lookback, TimeProvider time) : IMailSource
{
    public Task<IReadOnlyList<EmailSummary>> ListMessagesAsync(DateTimeOffset? since, int limit, CancellationToken ct) =>
        inner.ListMessagesAsync(since ?? time.GetUtcNow() - lookback, limit, ct);

    public Task<IReadOnlyList<EmailSummary>> ListMessagesAfterAsync(DateTimeOffset? since, MailCursor? after, int limit, CancellationToken ct) =>
        inner.ListMessagesAfterAsync(since ?? time.GetUtcNow() - lookback, after, limit, ct);

    public Task<EmailMessage?> GetMessageAsync(string id, CancellationToken ct) => inner.GetMessageAsync(id, ct);

    public Task<IReadOnlyList<EmailMessage>> GetMessagesAsync(IReadOnlyList<string> ids, CancellationToken ct) => inner.GetMessagesAsync(ids, ct);
}
