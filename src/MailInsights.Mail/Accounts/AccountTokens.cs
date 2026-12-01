using System.Collections.Concurrent;

namespace MailInsights.Mail;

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

/// <summary>
/// Hands out an account's access token: from the in-memory cache, or by decrypting the stored refresh token and
/// refreshing it at the provider. Never writes anything: marking an account expired is the caller's decision (the API
/// does it after a failed run; the MCP server never does).
/// </summary>
public sealed class AccountTokenProvider(
    Guid accountId,
    string? protectedRefreshToken,
    IMailProvider provider,
    AccountSecrets secrets,
    OAuthClient oauth,
    AccessTokenCache cache) : ITokenProvider
{
    public async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        if (cache.TryGet(accountId, out var token))
        {
            return token;
        }

        if (provider.OAuth is not { } settings || protectedRefreshToken is null)
        {
            throw new MailConnectionExpiredException(provider.DisplayName);
        }

        string refreshToken;
        try
        {
            refreshToken = secrets.UnprotectToken(protectedRefreshToken);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // The Data Protection keys were lost (or are not readable here): the stored token can never be read again.
            throw new MailConnectionExpiredException(provider.DisplayName, MailConnectionFailure.KeysUnreadable);
        }

        var tokens = await oauth.RefreshAsync(settings, provider.DisplayName, refreshToken, ct).ConfigureAwait(false);
        cache.Set(accountId, tokens.AccessToken, tokens.ExpiresIn);
        return tokens.AccessToken;
    }

    public void Invalidate() => cache.Remove(accountId);
}

/// <summary>Why an account cannot be read right now, or null when it can. Shared by the API and the MCP server.</summary>
public static class MailAccountReadiness
{
    /// <param name="provider">The provider key stored on the account.</param>
    /// <param name="hasRefreshToken">True when an (encrypted) refresh token is stored.</param>
    /// <param name="expiredAt">When the refresh token stopped working, or null.</param>
    public static string? Problem(string provider, bool hasRefreshToken, DateTime? expiredAt, MailProviderRegistry providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        if (!providers.TryGet(provider, out var mailProvider))
        {
            return $"Unknown mail provider '{provider}'";
        }

        if (mailProvider.OAuth is not { } oauth)
        {
            return null;
        }

        if (!hasRefreshToken)
        {
            return $"{mailProvider.DisplayName} is disconnected, connect it from Settings";
        }

        if (expiredAt is not null)
        {
            return new MailConnectionExpiredException(mailProvider.DisplayName).Message;
        }

        return oauth.IsConfigured ? null : $"{mailProvider.DisplayName} is not configured (client id and secret are missing)";
    }
}
