using System.Collections.Concurrent;
using MailInsights.Core;
using MailInsights.Data.Entities;
using MailInsights.Mail;

namespace MailInsights.Api.Accounts;

/// <summary>Access tokens in memory only (never stored or logged), per account, until shortly before they expire.</summary>
public sealed class AccessTokenCache(TimeProvider time)
{
    private readonly ConcurrentDictionary<Guid, (string Token, DateTimeOffset ExpiresAt)> _tokens = new();

    public bool TryGet(Guid accountId, out string token)
    {
        token = string.Empty;
        if (_tokens.TryGetValue(accountId, out var entry) && entry.ExpiresAt > time.GetUtcNow())
        {
            token = entry.Token;
            return true;
        }

        return false;
    }

    /// <summary>Kept until one minute before the provider's expiry.</summary>
    public void Set(Guid accountId, string token, TimeSpan expiresIn) =>
        _tokens[accountId] = (token, time.GetUtcNow() + expiresIn - TimeSpan.FromMinutes(1));

    public void Remove(Guid accountId) => _tokens.TryRemove(accountId, out _);
}

/// <summary>Why an account cannot be read right now, or null when it can.</summary>
public static class AccountReadiness
{
    public static string? Problem(MailAccount account, MailProviderRegistry providers)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(providers);
        if (!providers.TryGet(account.Provider, out var provider))
        {
            return $"Unknown mail provider '{account.Provider}'";
        }

        if (provider.OAuth is not { } oauth)
        {
            return null;
        }

        if (account.EncryptedRefreshToken is null)
        {
            return $"{provider.DisplayName} is disconnected, connect it from Settings";
        }

        if (account.ExpiredAt is not null)
        {
            return new MailConnectionExpiredException(provider.DisplayName).Message;
        }

        return oauth.IsConfigured ? null : $"{provider.DisplayName} is not configured (client id and secret are missing)";
    }
}

/// <summary>Builds the read-only source for an account, with its token provider.</summary>
public sealed class AccountSources(MailProviderRegistry providers, AccountSecrets secrets, OAuthClient oauth, AccessTokenCache cache)
{
    public IMailProvider ProviderOf(MailAccount account) => providers.Get(account.Provider);

    public IMailSource Create(MailAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        var provider = providers.Get(account.Provider);
        return provider.CreateSource(new MailAccountRef(account.Id, account.Provider), new AccountTokenProvider(account, provider, secrets, oauth, cache));
    }

    public void Forget(Guid accountId) => cache.Remove(accountId);

    private sealed class AccountTokenProvider(MailAccount account, IMailProvider provider, AccountSecrets secrets, OAuthClient oauth, AccessTokenCache cache)
        : ITokenProvider
    {
        private readonly Guid _id = account.Id;
        private readonly string? _protectedRefreshToken = account.EncryptedRefreshToken;

        public async Task<string> GetAccessTokenAsync(CancellationToken ct)
        {
            if (cache.TryGet(_id, out var token))
            {
                return token;
            }

            if (provider.OAuth is not { } settings || _protectedRefreshToken is null)
            {
                throw new MailConnectionExpiredException(provider.DisplayName);
            }

            string refreshToken;
            try
            {
                refreshToken = secrets.UnprotectToken(_protectedRefreshToken);
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                // The Data Protection keys were lost: the stored token can never be read again.
                throw new MailConnectionExpiredException(provider.DisplayName);
            }

            var tokens = await oauth.RefreshAsync(settings, provider.DisplayName, refreshToken, ct).ConfigureAwait(false);
            cache.Set(_id, tokens.AccessToken, tokens.ExpiresIn);
            return tokens.AccessToken;
        }

        public void Invalidate() => cache.Remove(_id);
    }
}
