using Google.Apis.Auth.OAuth2;
using Google.Apis.Gmail.v1;
using Google.Apis.Services;
using MailInsights.Core;

namespace MailInsights.Mail.Gmail;

/// <summary>Section "Gmail". The client id and secret come from GOOGLE_CLIENT_ID / GOOGLE_CLIENT_SECRET (.env only).</summary>
public sealed class GmailOptions
{
    public const string SectionName = "Gmail";

    /// <summary>The only scope requested and the only one accepted.</summary>
    public const string ReadOnlyScope = "https://www.googleapis.com/auth/gmail.readonly";

    /// <summary>Must match, character for character, the redirect URI registered in Google Cloud.</summary>
    public const string DefaultRedirectUri = "http://localhost:8081/api/accounts/gmail/callback";

    public string ClientId { get; set; } = string.Empty;

    public string ClientSecret { get; set; } = string.Empty;

    public string RedirectUri { get; set; } = DefaultRedirectUri;

    /// <summary>Days read on an account's first run (Runs:GmailInitialSinceDays).</summary>
    public int InitialSinceDays { get; set; } = 30;

    /// <summary>Mail read again before the watermark on every run, in minutes.</summary>
    public int OverlapMinutes { get; set; } = 10;

    /// <summary>Safety limit on ids per listing; above it the read fails instead of skipping mail.</summary>
    public int MaxListedIds { get; set; } = 50_000;

    public int MaxBodyChars { get; set; } = 100_000;
}

/// <summary>Gmail as a mail provider: OAuth with gmail.readonly only, read through <see cref="GoogleGmailApi"/>.</summary>
public sealed class GmailMailProvider : IMailProvider
{
    public const string ProviderKey = "gmail";

    /// <summary>Google's current OAuth 2.0 authorization endpoint (supports PKCE).</summary>
    public const string AuthorizationUrl = "https://accounts.google.com/o/oauth2/v2/auth";

    private readonly GmailOptions _options;
    private readonly Func<HttpMessageHandler> _primaryHandler;
    private readonly RetryPolicy _policy;
    private readonly RetryDelay? _delay;

    /// <param name="primaryHandler">The handler that does the HTTP (pooled by the host; a fake in tests). Must not be disposed by callers.</param>
    public GmailMailProvider(GmailOptions options, Func<HttpMessageHandler> primaryHandler, RetryPolicy? policy = null, RetryDelay? delay = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _primaryHandler = primaryHandler ?? throw new ArgumentNullException(nameof(primaryHandler));
        _policy = policy ?? RetryPolicy.Default;
        _delay = delay;
        OAuth = new OAuthProviderSettings(
            new Uri(AuthorizationUrl),
            new Uri(GoogleAuthConsts.OidcTokenUrl),
            new Uri(GoogleAuthConsts.RevokeTokenUrl),
            options.ClientId?.Trim() ?? string.Empty,
            options.ClientSecret?.Trim() ?? string.Empty,
            new Uri(string.IsNullOrWhiteSpace(options.RedirectUri) ? GmailOptions.DefaultRedirectUri : options.RedirectUri.Trim()),
            [GmailOptions.ReadOnlyScope],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["access_type"] = "offline",
                ["prompt"] = "consent",
                ["include_granted_scopes"] = "false",
            });
    }

    public string Key => ProviderKey;

    public string DisplayName => GoogleGmailApi.ProviderName;

    public OAuthProviderSettings OAuth { get; }

    OAuthProviderSettings? IMailProvider.OAuth => OAuth;

    public TimeSpan WatermarkOverlap => TimeSpan.FromMinutes(Math.Max(0, _options.OverlapMinutes));

    public int? InitialLookbackDays => Math.Max(1, _options.InitialSinceDays);

    public async Task<string> GetAccountAddressAsync(string accessToken, CancellationToken ct)
    {
        using var service = CreateService(new StaticTokenProvider(accessToken));
        return await new GoogleGmailApi(service, new StaticTokenProvider(accessToken), _policy, _delay).GetProfileAddressAsync(ct).ConfigureAwait(false);
    }

    public IMailSource CreateSource(MailAccountRef account, ITokenProvider tokens)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(tokens);
        var service = CreateService(tokens);
        return new GmailMailSource(
            new GoogleGmailApi(service, tokens, _policy, _delay),
            account.Id,
            new GmailSourceSettings { MaxListedIds = Math.Max(1, _options.MaxListedIds), MaxBodyChars = Math.Max(1000, _options.MaxBodyChars) });
    }

    private GmailService CreateService(ITokenProvider tokens) => new(new BaseClientService.Initializer
    {
        HttpClientInitializer = new BearerTokenInitializer(tokens),
        HttpClientFactory = new GmailHttpClientFactory(_primaryHandler, _policy, _delay),
        ApplicationName = "MailInsights",
        GZipEnabled = false,
        // Retries are ours (rate limits only, with jitter); the client's own back-off is off.
        DefaultExponentialBackOffPolicy = Google.Apis.Http.ExponentialBackOffPolicy.None,
    });

    private sealed class StaticTokenProvider(string token) : ITokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken ct) => Task.FromResult(token);

        public void Invalidate()
        {
        }
    }
}
