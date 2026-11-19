using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;

namespace MailInsights.Tests.Integration.Api;

/// <summary>
/// dashboard/openapi.json is the source of the dashboard's TypeScript types (npm run gen:api). This fails when the
/// API changes without refreshing it. To refresh: UPDATE_OPENAPI=1 dotnet test --filter OpenApiSnapshotTests
/// </summary>
[Trait("Category", "Integration")]
public sealed class OpenApiSnapshotTests : IDisposable
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Committed_openapi_document_matches_the_api()
    {
        using var client = _factory.CreateClient();
        var live = JsonNode.Parse(await client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative)))!;
        live.AsObject().Remove("servers");
        var text = live.ToJsonString(Indented).ReplaceLineEndings("\n") + "\n";
        var path = Path.Combine(RepoPaths.Root, "dashboard", "openapi.json");

        if (Environment.GetEnvironmentVariable("UPDATE_OPENAPI") == "1")
        {
            await File.WriteAllTextAsync(path, text);
        }

        File.Exists(path).Should().BeTrue("run with UPDATE_OPENAPI=1 to create it");
        JsonNode.DeepEquals(JsonNode.Parse(await File.ReadAllTextAsync(path)), JsonNode.Parse(text))
            .Should().BeTrue("dashboard/openapi.json is stale; run UPDATE_OPENAPI=1 dotnet test --filter OpenApiSnapshotTests, then npm run gen:api in dashboard/");
    }
}
