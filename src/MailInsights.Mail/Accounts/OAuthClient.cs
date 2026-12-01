using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MailInsights.Mail;

/// <summary>Tokens from a code exchange or a refresh. Kept in memory only.</summary>
public sealed record OAuthTokens(string AccessToken, string? RefreshToken, IReadOnlyList<string> Scopes, TimeSpan ExpiresIn);

/// <summary>A code exchange failed (bad code, wrong client, network). Holds no token or response body.</summary>
public sealed class OAuthException(string message) : Exception(message)
{
    public OAuthException()
        : this("OAuth request failed")
    {
    }

    public OAuthException(string message, Exception innerException)
        : this(message + ": " + innerException?.GetType().Name)
    {
    }
}

/// <summary>
/// The OAuth 2.0 token endpoint calls for any provider: code exchange with PKCE, refresh and revoke. Request and
/// response bodies hold secrets, so they are never logged; errors carry the HTTP status and OAuth error code only.
/// </summary>
public sealed class OAuthClient(IHttpClientFactory httpClients)
{
    public const string HttpClientName = "oauth";

    public async Task<OAuthTokens> ExchangeCodeAsync(OAuthProviderSettings settings, string code, string codeVerifier, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using var response = await PostAsync(settings.TokenEndpoint, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = codeVerifier,
            ["redirect_uri"] = settings.RedirectUri.ToString(),
            ["client_id"] = settings.ClientId,
            ["client_secret"] = settings.ClientSecret,
        }, ct).ConfigureAwait(false);
        var body = await ReadAsync(response, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || body?.AccessToken is not { Length: > 0 })
        {
            throw new OAuthException($"Code exchange failed (HTTP {(int)response.StatusCode} {body?.Error})".Trim());
        }

        return ToTokens(body);
    }

    /// <exception cref="MailConnectionExpiredException">The refresh token was revoked or expired (invalid_grant).</exception>
    public async Task<OAuthTokens> RefreshAsync(OAuthProviderSettings settings, string providerName, string refreshToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.IsConfigured)
        {
            throw new MailConnectionExpiredException(providerName, MailConnectionFailure.NotConfigured);
        }

        using var response = await PostAsync(settings.TokenEndpoint, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = settings.ClientId,
            ["client_secret"] = settings.ClientSecret,
        }, ct).ConfigureAwait(false);
        var body = await ReadAsync(response, ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
            && body?.Error is "invalid_grant" or "unauthorized_client" or "invalid_client")
        {
            throw new MailConnectionExpiredException(
                providerName,
                body.Error == "invalid_grant" ? MailConnectionFailure.Expired : MailConnectionFailure.ClientRejected,
                $"HTTP {(int)response.StatusCode} {body.Error}");
        }

        if (!response.IsSuccessStatusCode || body?.AccessToken is not { Length: > 0 })
        {
            throw new OAuthException($"Token refresh failed (HTTP {(int)response.StatusCode})");
        }

        return ToTokens(body);
    }

    /// <summary>Best effort: false when the provider could not be reached or refused (the local copy is deleted anyway).</summary>
    public async Task<bool> RevokeAsync(OAuthProviderSettings settings, string token, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.RevocationEndpoint is null)
        {
            return false;
        }

        try
        {
            using var response = await PostAsync(settings.RevocationEndpoint, new Dictionary<string, string> { ["token"] = token }, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task<HttpResponseMessage> PostAsync(Uri endpoint, Dictionary<string, string> form, CancellationToken ct)
    {
        var client = httpClients.CreateClient(HttpClientName);
        using var content = new FormUrlEncodedContent(form);
        return await client.PostAsync(endpoint, content, ct).ConfigureAwait(false);
    }

    private static async Task<TokenResponse?> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<TokenResponse>(ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static OAuthTokens ToTokens(TokenResponse body) => new(
        body.AccessToken!,
        string.IsNullOrEmpty(body.RefreshToken) ? null : body.RefreshToken,
        (body.Scope ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries),
        TimeSpan.FromSeconds(Math.Clamp(body.ExpiresIn ?? 3600, 60, 24 * 3600)));

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; set; }

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; set; }

        [JsonPropertyName("scope")]
        public string? Scope { get; set; }

        [JsonPropertyName("expires_in")]
        public int? ExpiresIn { get; set; }

        [JsonPropertyName("error")]
        public string? Error { get; set; }
    }
}
