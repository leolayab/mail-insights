using System.Net;
using FluentAssertions;
using MailInsights.Api.Health;
using MailInsights.Data.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MailInsights.Tests.Integration.Api;

/// <summary>
/// Health contract (protected, see CLAUDE.md): 200 "ok" when healthy, 503 "unhealthy" otherwise. /health runs every
/// check except the "dependencies" ones, /health/live only the process check, /health/ready only the SQLite check,
/// /health/dependencies only mail-accounts and model-provider. Uses a temp database (ApiFactory).
/// </summary>
[Trait("Category", "Integration")]
public sealed class HealthEndpointTests : IDisposable
{
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Theory]
    [InlineData("/health")]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    [InlineData("/health/dependencies")]
    public async Task Health_returns_ok(string path)
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("ok");
    }

    [Fact]
    public async Task Ready_and_health_are_unhealthy_when_the_database_cannot_be_opened_but_live_is_ok()
    {
        using var client = _factory.CreateClient();

        // Replace the database file with a folder so no connection can open it.
        SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(_factory.DatabasePath)!))
        {
            File.Delete(file);
        }

        Directory.CreateDirectory(_factory.DatabasePath);

        var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));
        var health = await client.GetAsync(new Uri("/health", UriKind.Relative));
        var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative));

        ready.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ready.Content.ReadAsStringAsync()).Should().Be("unhealthy");
        health.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await health.Content.ReadAsStringAsync()).Should().Be("unhealthy");
        live.StatusCode.Should().Be(HttpStatusCode.OK);
        (await live.Content.ReadAsStringAsync()).Should().Be("ok");
    }

    [Fact]
    public async Task Dependencies_is_unhealthy_when_no_enabled_mailbox_can_be_read_and_the_other_endpoints_stay_ok()
    {
        using var client = _factory.CreateClient();
        await _factory.WithDbAsync(async db =>
        {
            (await db.MailAccounts.FindAsync(MailAccount.DemoAccountId))!.Enabled = false;
            db.MailAccounts.Add(ExpiredGmail());
            await db.SaveChangesAsync();
        });

        (await GetAsync(client, "/health/dependencies")).Should().Be((HttpStatusCode.ServiceUnavailable, "unhealthy"));
        (await GetAsync(client, "/health")).Should().Be((HttpStatusCode.OK, "ok"));
        (await GetAsync(client, "/health/ready")).Should().Be((HttpStatusCode.OK, "ok"));
        (await GetAsync(client, "/health/live")).Should().Be((HttpStatusCode.OK, "ok"));
    }

    [Fact]
    public async Task Dependencies_stays_ok_when_one_mailbox_expired_but_another_enabled_one_is_readable()
    {
        using var client = _factory.CreateClient();
        await _factory.WithDbAsync(async db =>
        {
            db.MailAccounts.Add(ExpiredGmail());
            await db.SaveChangesAsync();
        });

        (await GetAsync(client, "/health/dependencies")).Should().Be((HttpStatusCode.OK, "ok"));
    }

    [Fact]
    public async Task Dependencies_is_ok_when_no_mailbox_is_enabled()
    {
        using var client = _factory.CreateClient();
        await _factory.WithDbAsync(async db =>
        {
            (await db.MailAccounts.FindAsync(MailAccount.DemoAccountId))!.Enabled = false;
            db.MailAccounts.Add(ExpiredGmail(enabled: false));
            await db.SaveChangesAsync();
        });

        (await GetAsync(client, "/health/dependencies")).Should().Be((HttpStatusCode.OK, "ok"));
    }

    [Fact]
    public async Task Model_provider_probe_spends_no_tokens_and_is_cached()
    {
        var provider = new CapturingHttpHandler().Respond(HttpStatusCode.OK, ModelJson);
        UseAnthropic(provider);
        using var client = _factory.CreateClient();

        var first = await GetAsync(client, "/health/dependencies");
        var second = await GetAsync(client, "/health/dependencies");

        first.Should().Be((HttpStatusCode.OK, "ok"));
        second.Should().Be((HttpStatusCode.OK, "ok"));
        provider.Requests.Should().ContainSingle("the answer is cached for five minutes");
        provider.Requests[0].Method.Should().Be(HttpMethod.Get);
        provider.Requests[0].Uri.AbsolutePath.Should().Be("/v1/models/claude-haiku-5-5", "a model lookup, never a message");
    }

    [Fact]
    public async Task Model_provider_rejecting_the_request_makes_only_dependencies_unhealthy()
    {
        UseAnthropic(new CapturingHttpHandler().Respond(
            HttpStatusCode.Unauthorized,
            """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}"""));
        using var client = _factory.CreateClient();

        (await GetAsync(client, "/health/dependencies")).Should().Be((HttpStatusCode.ServiceUnavailable, "unhealthy"));
        (await GetAsync(client, "/health")).Should().Be((HttpStatusCode.OK, "ok"));
        (await GetAsync(client, "/health/ready")).Should().Be((HttpStatusCode.OK, "ok"));
    }

    [Fact]
    public async Task Invalid_model_settings_make_dependencies_unhealthy()
    {
        _factory.LlmSettings = new Dictionary<string, string>
        {
            ["Provider"] = "Anthropic",
            ["Endpoint"] = "https://your-resource.openai.azure.com/",
            ["ClassifierDeployment"] = "claude-haiku-5-5",
            ["ExtractorDeployment"] = "claude-sonnet-5-5",
            ["ApiKey"] = "test-key-not-real",
        };
        using var client = _factory.CreateClient();

        (await GetAsync(client, "/health/dependencies")).Should().Be((HttpStatusCode.ServiceUnavailable, "unhealthy"));
        (await GetAsync(client, "/health")).Should().Be((HttpStatusCode.OK, "ok"));
    }

    [Fact]
    public async Task Incomplete_model_settings_make_only_dependencies_unhealthy()
    {
        // Model ids without a key: runs stay rules-only, but the half-finished setup must not look healthy.
        _factory.LlmSettings = new Dictionary<string, string>
        {
            ["Provider"] = "Anthropic",
            ["ClassifierDeployment"] = "claude-haiku-5-5",
            ["ExtractorDeployment"] = "claude-sonnet-5-5",
        };
        using var client = _factory.CreateClient();

        (await GetAsync(client, "/health/dependencies")).Should().Be((HttpStatusCode.ServiceUnavailable, "unhealthy"));
        (await GetAsync(client, "/health")).Should().Be((HttpStatusCode.OK, "ok"));
        (await GetAsync(client, "/health/ready")).Should().Be((HttpStatusCode.OK, "ok"));
    }

    private const string ModelJson =
        """{"type":"model","id":"claude-haiku-5-5","display_name":"Claude Haiku 5.5","created_at":"2026-01-01T00:00:00Z"}""";

    private void UseAnthropic(CapturingHttpHandler handler)
    {
        _factory.LlmSettings = new Dictionary<string, string>
        {
            ["Provider"] = "Anthropic",
            ["ClassifierDeployment"] = "claude-haiku-5-5",
            ["ExtractorDeployment"] = "claude-sonnet-5-5",
            ["ApiKey"] = "test-key-not-real",
        };
        _factory.TestServices = services => services.AddHttpClient(ModelProviderHealthCheck.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new NonDisposing(handler));
    }

    private static MailAccount ExpiredGmail(bool enabled = true) => new()
    {
        Id = Guid.NewGuid(),
        Provider = "gmail",
        DisplayName = "s***@gmail.com",
        EncryptedRefreshToken = "not-a-real-protected-token",
        Enabled = enabled,
        CreatedAt = DateTime.UtcNow,
        ConnectedAt = DateTime.UtcNow,
        ExpiredAt = DateTime.UtcNow,
    };

    private static async Task<(HttpStatusCode Status, string Body)> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
