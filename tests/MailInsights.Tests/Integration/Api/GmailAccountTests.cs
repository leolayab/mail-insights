using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using MailInsights.Api.Accounts;
using MailInsights.Data.Entities;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MailInsights.Tests.Integration.Api;

/// <summary>"Connect Gmail" end to end against the fake Google: state, PKCE, scopes, encryption, disconnect.</summary>
[Trait("Category", "Integration")]
public sealed class GmailAccountTests : IDisposable
{
    private const string GmailReadOnly = "https://www.googleapis.com/auth/gmail.readonly";
    private readonly ApiFactory _factory = new() { GmailConfigured = true };

    public void Dispose() => _factory.Dispose();

    private Task<List<MailAccount>> GmailAccountsAsync() =>
        _factory.WithDbAsync(db => db.MailAccounts.Where(a => a.Provider == "gmail").ToListAsync());

    [Fact]
    public async Task Connect_redirects_to_google_with_read_only_scope_state_and_pkce()
    {
        using var browser = GmailConnect.BrowserClient(_factory);

        using var response = await browser.GetAsync(new Uri("/api/accounts/gmail/connect", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var location = response.Headers.Location!;
        location.GetLeftPart(UriPartial.Path).Should().Be("https://accounts.google.com/o/oauth2/v2/auth");
        var query = QueryHelpers.ParseQuery(location.Query);
        query["scope"].ToString().Should().Be(GmailReadOnly, "gmail.readonly is the only scope requested");
        query["response_type"].ToString().Should().Be("code");
        query["access_type"].ToString().Should().Be("offline");
        query["prompt"].ToString().Should().Be("consent");
        query["redirect_uri"].ToString().Should().Be("http://localhost:8081/api/accounts/gmail/callback");
        query["code_challenge_method"].ToString().Should().Be("S256");
        query["code_challenge"].ToString().Should().HaveLength(43);
        query["state"].ToString().Should().HaveLength(43);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AccountEndpoints.StateCookie, StringComparison.Ordinal));
        cookie.Should().Contain("httponly").And.Contain("samesite=lax").And.Contain("path=/api/accounts");
        cookie.Should().NotContain(query["state"].ToString(), "the state is stored encrypted");
    }

    [Fact]
    public async Task Connect_without_client_credentials_sends_the_user_back_with_an_error()
    {
        _factory.GmailConfigured = false;

        var back = await GmailConnect.ConnectAsync(_factory);

        back.ToString().Should().Be("/settings?account=error&reason=not_configured");
    }

    [Fact]
    public async Task Callback_with_an_invalid_state_is_rejected_and_nothing_is_exchanged()
    {
        using var browser = GmailConnect.BrowserClient(_factory);
        using var connect = await browser.GetAsync(new Uri("/api/accounts/gmail/connect", UriKind.Relative));

        using var callback = await browser.GetAsync(new Uri("/api/accounts/gmail/callback?code=abc&state=forged-state-value", UriKind.Relative));

        callback.Headers.Location!.ToString().Should().Be("/settings?account=error&reason=state");
        _factory.Gmail.TokenRequests.Should().BeEmpty();
        (await GmailAccountsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Refused_code_exchange_logs_googles_error_code_without_secrets()
    {
        _factory.Gmail.ExchangeError = "invalid_client";

        var back = await GmailConnect.ConnectAsync(_factory);

        back.ToString().Should().Be("/settings?account=error&reason=exchange");
        var log = _factory.Telemetry.Logs().Single(l => l.Message != null && l.Message.Contains("rejected", StringComparison.Ordinal));
        log.Message.Should().Contain("HTTP 400").And.Contain("invalid_client");
        string.Join(' ', log.AllText()).Should().NotContain("fake-auth-code").And.NotContain("test-client-secret-not-real");
        (await GmailAccountsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Callback_without_the_state_cookie_is_rejected()
    {
        using var browser = GmailConnect.BrowserClient(_factory);

        using var callback = await browser.GetAsync(new Uri("/api/accounts/gmail/callback?code=abc&state=anything", UriKind.Relative));

        callback.Headers.Location!.ToString().Should().Be("/settings?account=error&reason=state");
        _factory.Gmail.TokenRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Callback_state_is_single_use()
    {
        using var browser = GmailConnect.BrowserClient(_factory);
        using var connect = await browser.GetAsync(new Uri("/api/accounts/gmail/connect", UriKind.Relative));
        var state = QueryHelpers.ParseQuery(connect.Headers.Location!.Query)["state"].ToString();

        using var first = await browser.GetAsync(new Uri($"/api/accounts/gmail/callback?code=abc&state={state}", UriKind.Relative));
        using var replay = await browser.GetAsync(new Uri($"/api/accounts/gmail/callback?code=abc&state={state}", UriKind.Relative));

        first.Headers.Location!.ToString().Should().Be("/settings?account=connected");
        replay.Headers.Location!.ToString().Should().Be("/settings?account=error&reason=state");
    }

    [Fact]
    public async Task Successful_connect_stores_the_refresh_token_encrypted_and_shows_a_masked_address()
    {
        using var browser = GmailConnect.BrowserClient(_factory);
        using var connect = await browser.GetAsync(new Uri("/api/accounts/gmail/connect", UriKind.Relative));
        var consent = QueryHelpers.ParseQuery(connect.Headers.Location!.Query);

        using var callback = await browser.GetAsync(new Uri($"/api/accounts/gmail/callback?code=abc&state={consent["state"]}", UriKind.Relative));

        callback.Headers.Location!.ToString().Should().Be("/settings?account=connected");
        var account = (await GmailAccountsAsync()).Single();
        account.EncryptedRefreshToken.Should().NotBeNullOrEmpty();
        account.EncryptedRefreshToken.Should().NotContain(FakeGmailServer.RefreshToken, "the stored value is not the plain token");
        account.EncryptedAddress.Should().NotContain("someone.test");
        account.DisplayName.Should().Be("s***@gmail.com");
        account.Scopes.Should().Be(GmailReadOnly);
        account.Enabled.Should().BeTrue();

        // PKCE: the verifier sent with the code matches the challenge sent to Google.
        var exchange = QueryHelpers.ParseQuery(_factory.Gmail.TokenRequests.Single());
        var verifier = exchange["code_verifier"].ToString();
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        challenge.Should().Be(consent["code_challenge"].ToString());
        exchange["redirect_uri"].ToString().Should().Be("http://localhost:8081/api/accounts/gmail/callback");

        // No endpoint returns a token or the full address.
        var json = await browser.GetStringAsync(new Uri("/api/accounts", UriKind.Relative));
        json.Should().NotContain(FakeGmailServer.RefreshToken).And.NotContain(FakeGmailServer.AccessToken).And.NotContain("someone.test@").And.NotContain("Encrypted");
        var list = await GmailConnect.AccountsAsync(browser);
        list.Accounts.Single(a => a.Provider == "gmail").Should().Match<MailAccountDto>(a =>
            a.Status == AccountStatus.Ready && a.DisplayName == "s***@gmail.com" && a.ConnectedAt != null);
    }

    [Theory]
    [InlineData("https://www.googleapis.com/auth/gmail.readonly https://www.googleapis.com/auth/gmail.modify")]
    [InlineData("https://www.googleapis.com/auth/gmail.readonly https://mail.google.com/")]
    [InlineData("https://www.googleapis.com/auth/gmail.send")]
    [InlineData("")]
    public async Task Tokens_with_any_scope_other_than_gmail_readonly_are_revoked_and_discarded(string granted)
    {
        _factory.Gmail.GrantedScope = granted;

        var back = await GmailConnect.ConnectAsync(_factory);

        back.ToString().Should().Be("/settings?account=error&reason=scope");
        (await GmailAccountsAsync()).Should().BeEmpty("the token is never stored");
        _factory.Gmail.RevokedTokens.Should().Equal(FakeGmailServer.RefreshToken);
    }

    [Fact]
    public async Task Denied_consent_comes_back_as_an_error()
    {
        using var browser = GmailConnect.BrowserClient(_factory);
        using var connect = await browser.GetAsync(new Uri("/api/accounts/gmail/connect", UriKind.Relative));
        var state = QueryHelpers.ParseQuery(connect.Headers.Location!.Query)["state"].ToString();

        using var callback = await browser.GetAsync(new Uri($"/api/accounts/gmail/callback?error=access_denied&state={state}", UriKind.Relative));

        callback.Headers.Location!.ToString().Should().Be("/settings?account=error&reason=denied");
        _factory.Gmail.TokenRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Reconnecting_the_same_mailbox_updates_its_account()
    {
        await GmailConnect.ConnectAsync(_factory);
        await GmailConnect.ConnectAsync(_factory);

        (await GmailAccountsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task A_second_mailbox_gets_its_own_account()
    {
        await GmailConnect.ConnectAsync(_factory);
        _factory.Gmail.ProfileAddress = "another.box@gmail.com";
        await GmailConnect.ConnectAsync(_factory);

        (await GmailAccountsAsync()).Select(a => a.DisplayName).Should().BeEquivalentTo("s***@gmail.com", "a***@gmail.com");
    }

    [Fact]
    public async Task Disconnect_revokes_at_google_and_deletes_the_token_locally()
    {
        await GmailConnect.ConnectAsync(_factory);
        var id = (await GmailAccountsAsync()).Single().Id;
        using var client = _factory.CreateClient();

        using var response = await client.PostAsync(new Uri($"/api/accounts/{id}/disconnect", UriKind.Relative), null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        _factory.Gmail.RevokedTokens.Should().Equal(FakeGmailServer.RefreshToken);
        var account = (await GmailAccountsAsync()).Single();
        account.EncryptedRefreshToken.Should().BeNull();
        account.Enabled.Should().BeFalse();
        (await GmailConnect.AccountsAsync(client)).Accounts.Single(a => a.Id == id).Status.Should().Be(AccountStatus.Disconnected);
    }

    [Fact]
    public async Task Disconnect_deletes_the_token_locally_even_if_the_request_is_cancelled_while_google_hangs()
    {
        _factory.Settings["Accounts:RevokeTimeout"] = "00:00:01";
        await GmailConnect.ConnectAsync(_factory);
        var id = (await GmailAccountsAsync()).Single().Id;

        // The browser goes away exactly while Google's revoke call is in flight, and Google never answers.
        using var request = new CancellationTokenSource();
        _factory.Gmail.OnRevoke = request.Cancel;
        _factory.Gmail.RevokeHangs = true;
        using (var scope = _factory.Services.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<MailAccountService>();
            var (result, _) = await service.DisconnectAsync(id, request.Token);
            result!.Status.Should().Be(AccountStatus.Disconnected);
        }

        request.IsCancellationRequested.Should().BeTrue("the request was cancelled during the revoke");
        var account = (await GmailAccountsAsync()).Single();
        account.EncryptedRefreshToken.Should().BeNull("the local token is deleted whatever happens to the request or to Google");
        account.Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task Disconnect_needs_the_client_header_and_the_demo_mailbox_cannot_be_disconnected()
    {
        using var client = _factory.CreateClient();
        using var anonymous = new HttpClient(_factory.Server.CreateHandler()) { BaseAddress = _factory.Server.BaseAddress };

        using var noHeader = await anonymous.PostAsync(new Uri($"/api/accounts/{MailAccount.DemoAccountId}/disconnect", UriKind.Relative), null);
        using var demo = await client.PostAsync(new Uri($"/api/accounts/{MailAccount.DemoAccountId}/disconnect", UriKind.Relative), null);
        using var unknown = await client.PostAsync(new Uri($"/api/accounts/{Guid.NewGuid()}/disconnect", UriKind.Relative), null);

        noHeader.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        demo.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Unknown_provider_is_404()
    {
        using var browser = GmailConnect.BrowserClient(_factory);

        using var response = await browser.GetAsync(new Uri("/api/accounts/hotmail/connect", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Accounts_list_starts_with_the_demo_mailbox_and_offers_gmail()
    {
        using var client = _factory.CreateClient();

        var list = await GmailConnect.AccountsAsync(client);

        list.Accounts.Should().ContainSingle().Which.Should().Match<MailAccountDto>(a => a.IsDemo && a.Status == AccountStatus.Ready);
        list.Providers.Should().ContainSingle().Which.Should().Be(new MailProviderDto("gmail", "Gmail", true));
        list.CanRun.Should().BeTrue();
    }

    [Fact]
    public async Task Enable_and_disable_a_mailbox()
    {
        using var client = _factory.CreateClient();

        using var off = await client.PatchAsJsonAsync(new Uri($"/api/accounts/{MailAccount.DemoAccountId}", UriKind.Relative), new AccountUpdate(false));
        var list = await GmailConnect.AccountsAsync(client);

        off.StatusCode.Should().Be(HttpStatusCode.OK);
        list.Accounts.Single().Status.Should().Be(AccountStatus.Disabled);
        list.CanRun.Should().BeFalse();
        list.CannotRunReason.Should().Be("Connect Gmail in Settings");
    }
}
