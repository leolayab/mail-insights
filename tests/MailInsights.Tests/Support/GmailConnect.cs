using System.Net;
using System.Net.Http.Json;
using MailInsights.Api.Accounts;
using MailInsights.Data.Entities;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;

namespace MailInsights.Tests.Support;

/// <summary>Drives the browser side of "Connect Gmail" against the fake Google: connect, consent, callback.</summary>
internal static class GmailConnect
{
    /// <summary>A client that keeps cookies and does not follow redirects (so tests can read Location).</summary>
    public static HttpClient BrowserClient(ApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    /// <summary>GET /connect, then the callback with the state Google would echo. Returns the final redirect.</summary>
    public static async Task<Uri> ConnectAsync(ApiFactory factory, HttpClient? browser = null, string code = "fake-auth-code")
    {
        ArgumentNullException.ThrowIfNull(factory);
        var client = browser ?? BrowserClient(factory);
        try
        {
            using var connect = await client.GetAsync(new Uri("/api/accounts/gmail/connect", UriKind.Relative));
            if (connect.StatusCode != HttpStatusCode.Redirect)
            {
                throw new InvalidOperationException($"connect answered {(int)connect.StatusCode}");
            }

            var consent = connect.Headers.Location!;
            if (!consent.IsAbsoluteUri)
            {
                return consent;
            }

            var state = QueryHelpers.ParseQuery(consent.Query)["state"].ToString();
            using var callback = await client.GetAsync(new Uri($"/api/accounts/gmail/callback?code={code}&state={state}&scope=x", UriKind.Relative));
            return callback.Headers.Location!;
        }
        finally
        {
            if (browser is null)
            {
                client.Dispose();
            }
        }
    }

    public static async Task<AccountsDto> AccountsAsync(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return (await client.GetFromJsonAsync<AccountsDto>(new Uri("/api/accounts", UriKind.Relative), ApiFactory.Json))!;
    }

    /// <summary>Turns the demo mailbox off, so a run reads only the connected accounts.</summary>
    public static async Task DisableDemoAsync(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var response = await client.PatchAsJsonAsync(new Uri($"/api/accounts/{MailAccount.DemoAccountId}", UriKind.Relative), new AccountUpdate(false));
        response.EnsureSuccessStatusCode();
    }
}
