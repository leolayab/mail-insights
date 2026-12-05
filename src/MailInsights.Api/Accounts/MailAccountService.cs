using MailInsights.Data;
using MailInsights.Data.Entities;
using MailInsights.Mail;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Api.Accounts;

public enum AccountStatus
{
    /// <summary>Enabled and readable: the next run reads it.</summary>
    Ready,

    /// <summary>Readable, but switched off in Settings.</summary>
    Disabled,

    /// <summary>No token (never connected, or disconnected).</summary>
    Disconnected,

    /// <summary>The refresh token stopped working: reconnect from Settings.</summary>
    Expired,

    /// <summary>The provider's client id or secret is missing.</summary>
    NotConfigured,
}

/// <summary>A mailbox as the dashboard sees it. Masked address only; never a token.</summary>
public sealed record MailAccountDto(
    Guid Id,
    string Provider,
    string ProviderName,
    string DisplayName,
    bool IsDemo,
    bool Enabled,
    AccountStatus Status,
    string? Problem,
    DateTimeOffset? ConnectedAt,
    DateTimeOffset? LastSuccessfulReadAt,
    DateTimeOffset? ExpiredAt);

/// <summary>A provider that can be connected from Settings.</summary>
public sealed record MailProviderDto(string Key, string DisplayName, bool Configured);

/// <summary>
/// Every mailbox, the providers that can be connected, and whether "Run now" can start (at least one enabled
/// mailbox is readable). <see cref="CannotRunReason"/> is shown next to the disabled button.
/// </summary>
public sealed record AccountsDto(
    IReadOnlyList<MailAccountDto> Accounts,
    IReadOnlyList<MailProviderDto> Providers,
    bool CanRun,
    string? CannotRunReason);

/// <summary>Body of PATCH /api/accounts/{id}.</summary>
public sealed record AccountUpdate(bool Enabled);

/// <summary>Section "Accounts".</summary>
public sealed class AccountOptions
{
    public const string SectionName = "Accounts";

    /// <summary>Longest wait for the provider to revoke a token on disconnect; the local copy is deleted either way.</summary>
    public TimeSpan RevokeTimeout { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>Mailbox accounts: list, enable/disable, disconnect, and save a new connection.</summary>
public sealed class MailAccountService(
    AppDbContext db,
    MailProviderRegistry providers,
    AccountSecrets secrets,
    OAuthClient oauth,
    AccessTokenCache cache,
    TimeProvider time,
    Microsoft.Extensions.Options.IOptions<AccountOptions> options)
{
    public async Task<AccountsDto> ListAsync(CancellationToken ct)
    {
        var accounts = await db.MailAccounts.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var ordered = accounts.OrderByDescending(a => a.IsDemo).ThenBy(a => a.Provider, StringComparer.Ordinal).ThenBy(a => a.CreatedAt).ToList();
        var dtos = ordered.Select(ToDto).ToList();
        var connectable = providers.All
            .Where(p => p.OAuth is not null)
            .OrderBy(p => p.DisplayName, StringComparer.Ordinal)
            .Select(p => new MailProviderDto(p.Key, p.DisplayName, p.OAuth!.IsConfigured))
            .ToList();
        var (canRun, reason) = Runnable(ordered, connectable);
        return new AccountsDto(dtos, connectable, canRun, reason);
    }

    /// <summary>Whether a NewEmails run can start, and why not.</summary>
    public async Task<(bool CanRun, string? Reason)> CanRunAsync(CancellationToken ct)
    {
        var list = await ListAsync(ct).ConfigureAwait(false);
        return (list.CanRun, list.CannotRunReason);
    }

    public async Task<MailAccountDto?> SetEnabledAsync(Guid id, bool enabled, CancellationToken ct)
    {
        var account = await db.MailAccounts.SingleOrDefaultAsync(a => a.Id == id, ct).ConfigureAwait(false);
        if (account is null)
        {
            return null;
        }

        account.Enabled = enabled;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return ToDto(account);
    }

    /// <summary>
    /// Revokes the token at the provider (best effort, with its own timeout) and ALWAYS deletes it locally, even when the
    /// request is cancelled meanwhile (e.g. the browser is closed). The account row (history) stays, disabled.
    /// </summary>
    public async Task<(MailAccountDto? Account, bool IsDemo)> DisconnectAsync(Guid id, CancellationToken ct)
    {
        var account = await db.MailAccounts.SingleOrDefaultAsync(a => a.Id == id, ct).ConfigureAwait(false);
        if (account is null)
        {
            return (null, false);
        }

        if (account.IsDemo)
        {
            return (ToDto(account), true);
        }

        if (account.EncryptedRefreshToken is { } stored && providers.TryGet(account.Provider, out var provider) && provider.OAuth is { } settings)
        {
            string? token = null;
            try
            {
                token = secrets.UnprotectToken(stored);
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                // Keys lost: nothing left to revoke from here.
            }

            if (token is not null)
            {
                // Not the request's token: cancelling the request must not skip the local deletion below.
                using var timeout = new CancellationTokenSource(options.Value.RevokeTimeout);
                try
                {
                    await oauth.RevokeAsync(settings, token, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Google did not answer in time; the token is still deleted here and expires unused.
                }
            }
        }

        account.EncryptedRefreshToken = null;
        account.Scopes = null;
        account.ConnectedAt = null;
        account.ExpiredAt = null;
        account.Enabled = false;
        cache.Remove(account.Id);
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        return (ToDto(account), false);
    }

    /// <summary>
    /// Saves a new connection: the same mailbox (matched by its decrypted address) is updated in place, a new one
    /// gets a new account. Enabled, not expired.
    /// </summary>
    public async Task<MailAccount> SaveConnectionAsync(IMailProvider provider, string address, OAuthTokens tokens, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(tokens);
        var normalized = address.Trim().ToLowerInvariant();
        var candidates = await db.MailAccounts.Where(a => a.Provider == provider.Key).ToListAsync(ct).ConfigureAwait(false);
        var account = candidates.FirstOrDefault(a => secrets.TryUnprotectAddress(a.EncryptedAddress) == normalized);
        var now = time.GetUtcNow().UtcDateTime;
        if (account is null)
        {
            account = new MailAccount { Id = Guid.NewGuid(), Provider = provider.Key, CreatedAt = now };
            db.MailAccounts.Add(account);
        }

        account.DisplayName = AccountAddress.Mask(normalized);
        account.EncryptedAddress = secrets.ProtectAddress(normalized);
        account.EncryptedRefreshToken = secrets.ProtectToken(tokens.RefreshToken!);
        account.Scopes = string.Join(' ', tokens.Scopes);
        account.ConnectedAt = now;
        account.ExpiredAt = null;
        account.Enabled = true;
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        cache.Set(account.Id, tokens.AccessToken, tokens.ExpiresIn);
        return account;
    }

    public MailAccountDto ToDto(MailAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        var providerName = providers.TryGet(account.Provider, out var provider) ? provider.DisplayName : account.Provider;
        var problem = AccountReadiness.Problem(account, providers);

        // A stored token the current keys cannot read (keys lost or replaced) can never work again: show it as
        // expired now, not only after the next run fails. Display only; nothing is written.
        var unreadable = problem is null && !account.IsDemo && account.EncryptedRefreshToken is { } token && !secrets.CanReadToken(token);
        if (unreadable)
        {
            problem = $"{providerName} connection expired, reconnect from Settings";
        }

        var status = problem switch
        {
            null => account.Enabled ? AccountStatus.Ready : AccountStatus.Disabled,
            _ when account.EncryptedRefreshToken is null => AccountStatus.Disconnected,
            _ when account.ExpiredAt is not null || unreadable => AccountStatus.Expired,
            _ => AccountStatus.NotConfigured,
        };
        return new MailAccountDto(
            account.Id,
            account.Provider,
            providerName,
            account.DisplayName,
            account.IsDemo,
            account.Enabled,
            status,
            problem,
            Utc(account.ConnectedAt),
            Utc(account.LastSuccessfulReadAt),
            Utc(account.ExpiredAt));
    }

    private (bool CanRun, string? Reason) Runnable(IReadOnlyList<MailAccount> accounts, IReadOnlyList<MailProviderDto> connectable)
    {
        var enabled = accounts.Where(a => a.Enabled).ToList();
        if (enabled.Any(a => AccountReadiness.Problem(a, providers) is null))
        {
            return (true, null);
        }

        if (enabled.Select(a => AccountReadiness.Problem(a, providers)).FirstOrDefault(p => p is not null) is { } problem)
        {
            return (false, problem);
        }

        var provider = connectable.FirstOrDefault()?.DisplayName ?? "a mailbox";
        return (false, $"Connect {provider} in Settings");
    }

    private static DateTimeOffset? Utc(DateTime? value) =>
        value is { } v ? new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)) : null;
}
