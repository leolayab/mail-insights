using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MailInsights.Mail;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MailInsights.Api.Accounts;

/// <summary>
/// Mailbox accounts. Connect and callback are browser navigations (redirects), so they need no client header; the
/// anti-CSRF protection for them is the OAuth state, kept with the PKCE verifier in a short-lived encrypted HttpOnly
/// cookie. Tokens are never returned or logged; addresses are only returned masked.
/// </summary>
public static partial class AccountEndpoints
{
    public const string StateCookie = "mailinsights_oauth";
    public const string SettingsPage = "/settings";
    public static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);

    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/accounts").WithTags("Accounts");
        group.MapGet("/", ListAsync)
            .WithSummary("Mailboxes (masked addresses only), the providers that can be connected, and whether Run now can start.");
        group.MapPatch("/{id:guid}", UpdateAsync)
            .WithSummary("Enable or disable a mailbox for the next runs.");
        group.MapPost("/{id:guid}/disconnect", DisconnectAsync)
            .WithSummary("Revoke the mailbox's token at the provider and delete it locally. The demo mailbox cannot be disconnected.");
        group.MapGet("/{provider}/connect", Connect)
            .WithSummary("Browser navigation: redirects to the provider's consent page (read-only scope, state and PKCE).")
            .ExcludeFromDescription();
        group.MapGet("/{provider}/callback", CallbackAsync)
            .WithSummary("OAuth redirect URI: validates state, exchanges the code, checks the scopes, stores the encrypted refresh token, then redirects to Settings.")
            .ExcludeFromDescription();
        return app;
    }

    private static async Task<Ok<AccountsDto>> ListAsync(MailAccountService accounts, CancellationToken ct) =>
        TypedResults.Ok(await accounts.ListAsync(ct).ConfigureAwait(false));

    private static async Task<Results<Ok<MailAccountDto>, NotFound>> UpdateAsync(Guid id, AccountUpdate update, MailAccountService accounts, CancellationToken ct)
    {
        var account = await accounts.SetEnabledAsync(id, update.Enabled, ct).ConfigureAwait(false);
        return account is null ? TypedResults.NotFound() : TypedResults.Ok(account);
    }

    private static async Task<Results<Ok<MailAccountDto>, NotFound, ProblemHttpResult>> DisconnectAsync(Guid id, MailAccountService accounts, CancellationToken ct)
    {
        var (account, isDemo) = await accounts.DisconnectAsync(id, ct).ConfigureAwait(false);
        if (account is null)
        {
            return TypedResults.NotFound();
        }

        return isDemo
            ? TypedResults.Problem("The demo mailbox has no connection; disable it instead.", statusCode: StatusCodes.Status400BadRequest, title: "Cannot disconnect")
            : TypedResults.Ok(account);
    }

    private static Results<RedirectHttpResult, NotFound> Connect(string provider, MailProviderRegistry providers, IDataProtectionProvider protection, HttpContext http, TimeProvider time)
    {
        if (!providers.TryGet(provider, out var mailProvider) || mailProvider.OAuth is not { } settings)
        {
            return TypedResults.NotFound();
        }

        if (!settings.IsConfigured)
        {
            return Back("error", "not_configured");
        }

        var state = RandomToken();
        var verifier = RandomToken();
        var pending = new PendingAuthorization(mailProvider.Key, state, verifier);
        var cookie = Protector(protection).Protect(JsonSerializer.Serialize(pending), time.GetUtcNow() + StateLifetime);
        http.Response.Cookies.Append(StateCookie, cookie, CookieOptions(http, StateLifetime));

        var query = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["response_type"] = "code",
            ["client_id"] = settings.ClientId,
            ["redirect_uri"] = settings.RedirectUri.ToString(),
            ["scope"] = string.Join(' ', settings.Scopes),
            ["state"] = state,
            ["code_challenge"] = Challenge(verifier),
            ["code_challenge_method"] = "S256",
        };
        foreach (var (key, value) in settings.ExtraAuthorizationParameters)
        {
            query[key] = value;
        }

        return TypedResults.Redirect(Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(settings.AuthorizationEndpoint.ToString(), query));
    }

    private static async Task<Results<RedirectHttpResult, NotFound>> CallbackAsync(
        string provider,
        HttpContext http,
        MailProviderRegistry providers,
        IDataProtectionProvider protection,
        OAuthClient oauth,
        MailAccountService accounts,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        var logger = loggers.CreateLogger(typeof(AccountEndpoints).FullName!);
        if (!providers.TryGet(provider, out var mailProvider) || mailProvider.OAuth is not { } settings)
        {
            return TypedResults.NotFound();
        }

        // The state cookie is single use, whatever happens next.
        var cookie = http.Request.Cookies[StateCookie];
        http.Response.Cookies.Delete(StateCookie, CookieOptions(http, TimeSpan.Zero));

        var query = http.Request.Query;
        var pending = Read(protection, cookie);
        if (pending is null || pending.Provider != mailProvider.Key || !SameState(pending.State, query["state"]))
        {
            LogRejected(logger, mailProvider.Key, "state");
            return Back("error", "state");
        }

        if (!string.IsNullOrEmpty(query["error"]))
        {
            LogRejected(logger, mailProvider.Key, "denied");
            return Back("error", "denied");
        }

        if (query["code"] is not { Count: 1 } code || string.IsNullOrWhiteSpace(code))
        {
            return Back("error", "code");
        }

        OAuthTokens tokens;
        try
        {
            tokens = await oauth.ExchangeCodeAsync(settings, code!, pending.Verifier, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OAuthException or HttpRequestException)
        {
            // The HTTP status and the OAuth error code (invalid_client, invalid_grant, redirect_uri_mismatch, ...) say
            // what to fix; the message never holds the code, the verifier, the secret or a token.
            LogRejected(logger, mailProvider.Key, $"exchange: {ex.Message}");
            return Back("error", "exchange");
        }

        // Read-only or nothing: a token with any other scope is revoked and never stored.
        if (!settings.GrantedExactly(tokens.Scopes))
        {
            await oauth.RevokeAsync(settings, tokens.RefreshToken ?? tokens.AccessToken, ct).ConfigureAwait(false);
            LogRejected(logger, mailProvider.Key, "scope");
            return Back("error", "scope");
        }

        if (tokens.RefreshToken is null)
        {
            await oauth.RevokeAsync(settings, tokens.AccessToken, ct).ConfigureAwait(false);
            LogRejected(logger, mailProvider.Key, "no_refresh_token");
            return Back("error", "no_refresh_token");
        }

        string address;
        try
        {
            address = await mailProvider.GetAccountAddressAsync(tokens.AccessToken, ct).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Any failure reading the profile means the connection is not saved.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            await oauth.RevokeAsync(settings, tokens.RefreshToken, ct).ConfigureAwait(false);
            LogRejected(logger, mailProvider.Key, "profile");
            return Back("error", "profile");
        }

        var account = await accounts.SaveConnectionAsync(mailProvider, address, tokens, ct).ConfigureAwait(false);
        LogConnected(logger, mailProvider.Key, account.Id);
        return Back("connected", null);
    }

    private sealed record PendingAuthorization(string Provider, string State, string Verifier);

    private static ITimeLimitedDataProtector Protector(IDataProtectionProvider protection) =>
        protection.CreateProtector("MailInsights.OAuth.State.v1").ToTimeLimitedDataProtector();

    private static PendingAuthorization? Read(IDataProtectionProvider protection, string? cookie)
    {
        if (string.IsNullOrEmpty(cookie))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PendingAuthorization>(Protector(protection).Unprotect(cookie));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return null;
        }
    }

    private static bool SameState(string expected, string? actual) =>
        actual is not null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual));

    private static CookieOptions CookieOptions(HttpContext http, TimeSpan lifetime) => new()
    {
        HttpOnly = true,
        Secure = http.Request.IsHttps,
        SameSite = SameSiteMode.Lax,
        Path = "/api/accounts",
        MaxAge = lifetime,
        IsEssential = true,
    };

    private static RedirectHttpResult Back(string outcome, string? reason) =>
        TypedResults.Redirect(reason is null ? $"{SettingsPage}?account={outcome}" : $"{SettingsPage}?account={outcome}&reason={reason}");

    /// <summary>32 random bytes, base64url (43 chars): used for the state and the PKCE verifier.</summary>
    public static string RandomToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>PKCE S256: base64url(SHA-256(ASCII(verifier))).</summary>
    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mail connection for {Provider} rejected: {Reason}")]
    private static partial void LogRejected(ILogger logger, string provider, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Mail account {AccountId} connected ({Provider})")]
    private static partial void LogConnected(ILogger logger, string provider, Guid accountId);
}
