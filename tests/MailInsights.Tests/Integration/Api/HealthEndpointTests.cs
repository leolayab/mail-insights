using System.Net;
using FluentAssertions;
using Microsoft.Data.Sqlite;

namespace MailInsights.Tests.Integration.Api;

/// <summary>
/// Health contract (protected, see CLAUDE.md): 200 "ok" when healthy, 503 "unhealthy" otherwise. /health runs every
/// check, /health/live only the process check, /health/ready only the SQLite check. Uses a temp database (ApiFactory).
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
}
