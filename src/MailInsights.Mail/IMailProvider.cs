using MailInsights.Core;

namespace MailInsights.Mail;

/// <summary>The account a source reads: its id and its provider key.</summary>
public sealed record MailAccountRef(Guid Id, string Provider);

/// <summary>
/// One kind of mailbox (Strategy): how to connect to it and how to read it. The run loop, the OAuth plumbing, token
/// storage and the dashboard depend only on this interface, so a new provider (Outlook, ...) is a new class plus one
/// registration, with no change to the others. Every provider is READ-ONLY: it never sends, deletes, moves or labels mail.
/// </summary>
public interface IMailProvider
{
    /// <summary>Lower-case key stored on accounts and used in routes ("json", "gmail").</summary>
    string Key { get; }

    /// <summary>Name for people ("Gmail"); also used in error messages.</summary>
    string DisplayName { get; }

    /// <summary>OAuth settings, or null for a provider that needs no connection (the Json demo mailbox).</summary>
    OAuthProviderSettings? OAuth { get; }

    /// <summary>
    /// Read again before every run: the first page starts this long before the last saved email, so mail that the
    /// provider indexes late is not missed. Emails already saved are skipped by id.
    /// </summary>
    TimeSpan WatermarkOverlap { get; }

    /// <summary>Days read on an account's first run; null means the app's Runs:InitialSince (Json).</summary>
    int? InitialLookbackDays { get; }

    /// <summary>The mailbox address for an access token (stored masked and encrypted, never logged).</summary>
    Task<string> GetAccountAddressAsync(string accessToken, CancellationToken ct);

    /// <summary>A read-only source for one account, valid for one run.</summary>
    IMailSource CreateSource(MailAccountRef account, ITokenProvider tokens);
}

/// <summary>OAuth 2.0 authorization code flow settings for one provider (PKCE S256 is always used).</summary>
public sealed record OAuthProviderSettings(
    Uri AuthorizationEndpoint,
    Uri TokenEndpoint,
    Uri? RevocationEndpoint,
    string ClientId,
    string ClientSecret,
    Uri RedirectUri,
    IReadOnlyList<string> Scopes,
    IReadOnlyDictionary<string, string> ExtraAuthorizationParameters)
{
    /// <summary>True when the client id and secret are set (otherwise the provider cannot be connected).</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);

    /// <summary>
    /// The granted scopes must be exactly the requested ones: anything extra (e.g. a write scope) or anything missing
    /// means the token is discarded.
    /// </summary>
    public bool GrantedExactly(IEnumerable<string> granted)
    {
        ArgumentNullException.ThrowIfNull(granted);
        var set = granted.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToHashSet(StringComparer.Ordinal);
        return set.SetEquals(Scopes);
    }
}

/// <summary>Hands a valid access token to a source; refreshes it when needed.</summary>
public interface ITokenProvider
{
    /// <exception cref="MailConnectionExpiredException">The refresh token was revoked or expired.</exception>
    Task<string> GetAccessTokenAsync(CancellationToken ct);

    /// <summary>Forget the cached access token (after a 401), so the next call refreshes it.</summary>
    void Invalidate();
}

/// <summary>The account's refresh token no longer works: the person has to reconnect it from Settings.</summary>
public sealed class MailConnectionExpiredException : Exception
{
    public MailConnectionExpiredException()
        : this("Mail")
    {
    }

    public MailConnectionExpiredException(string providerName)
        : this(providerName, MailConnectionFailure.Expired)
    {
    }

    /// <param name="failure">Why the token cannot be used; the message stays the same for every reason.</param>
    /// <param name="detail">A safe detail such as the OAuth error code ("invalid_client"); never a token or a secret.</param>
    public MailConnectionExpiredException(string providerName, MailConnectionFailure failure, string? detail = null)
        : base($"{providerName} connection expired, reconnect from Settings")
    {
        ProviderName = providerName;
        Failure = failure;
        Detail = detail;
    }

    public MailConnectionExpiredException(string message, Exception innerException)
        : base(message, innerException)
    {
        ProviderName = "Mail";
    }

    public string ProviderName { get; } = "Mail";

    public MailConnectionFailure Failure { get; } = MailConnectionFailure.Expired;

    public string? Detail { get; }
}

/// <summary>Why a stored connection could not give an access token.</summary>
public enum MailConnectionFailure
{
    /// <summary>The provider says the refresh token is expired or revoked (invalid_grant), or there is none.</summary>
    Expired,

    /// <summary>The provider rejected this app's client id or secret (invalid_client, unauthorized_client).</summary>
    ClientRejected,

    /// <summary>The client id or secret is not set in this process.</summary>
    NotConfigured,

    /// <summary>The stored refresh token could not be decrypted: the Data Protection keys are missing or different.</summary>
    KeysUnreadable,
}

/// <summary>
/// The mailbox has more emails to read since the floor than the safety limit. The read fails (its watermark does not
/// move) instead of skipping mail; lowering the first-run lookback fixes it.
/// </summary>
public sealed class MailListingTooLargeException : Exception
{
    public MailListingTooLargeException()
        : this("Mail", 0, null)
    {
    }

    public MailListingTooLargeException(string message)
        : base(message)
    {
    }

    public MailListingTooLargeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public MailListingTooLargeException(string providerName, int limit, DateTimeOffset? since)
        : base($"{providerName} has more than {limit.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} emails to read"
            + (since is { } s ? $" since {s:yyyy-MM-dd}" : string.Empty)
            + "; lower Runs:GmailInitialSinceDays")
    {
    }
}

/// <summary>Resolves a provider by the key stored on an account.</summary>
public sealed class MailProviderRegistry
{
    private readonly Dictionary<string, IMailProvider> _providers;

    public MailProviderRegistry(IEnumerable<IMailProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = new Dictionary<string, IMailProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in providers)
        {
            if (!_providers.TryAdd(provider.Key, provider))
            {
                throw new InvalidOperationException($"Mail provider '{provider.Key}' is registered twice.");
            }
        }
    }

    public IReadOnlyCollection<IMailProvider> All => _providers.Values;

    public bool TryGet(string? key, out IMailProvider provider)
    {
        provider = null!;
        return key is not null && _providers.TryGetValue(key, out provider!);
    }

    public IMailProvider Get(string key) =>
        TryGet(key, out var provider) ? provider : throw new InvalidOperationException($"Unknown mail provider '{key}'.");
}
