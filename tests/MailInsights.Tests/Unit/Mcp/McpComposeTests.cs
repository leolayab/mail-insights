using FluentAssertions;

namespace MailInsights.Tests.Unit.Mcp;

/// <summary>The mcp service in docker-compose.yml: opt-in off by default, and the data volume mounted read-only.</summary>
public class McpComposeTests
{
    private static readonly string Mcp = McpService(File.ReadAllText(Path.Combine(RepoPaths.Root, "docker-compose.yml")));

    [Fact]
    public void Real_mailboxes_are_opt_in()
    {
        Mcp.Should().Contain("Mcp__MailSource: ${Mcp__MailSource:-Json}");
    }

    [Fact]
    public void Data_volume_and_emails_are_mounted_read_only()
    {
        Mcp.Should().Contain("- mailinsights-data:/data:ro");
        Mcp.Should().Contain("- ./data/emails:/mail/emails:ro");
        Mcp.Split('\n').Where(l => l.TrimStart().StartsWith("- ", StringComparison.Ordinal) && l.Contains(':', StringComparison.Ordinal))
            .Should().OnlyContain(l => l.TrimEnd().EndsWith(":ro", StringComparison.Ordinal), "the MCP server never writes anything");
    }

    [Fact]
    public void Only_the_mcp_service_sets_the_mail_source()
    {
        var compose = File.ReadAllText(Path.Combine(RepoPaths.Root, "docker-compose.yml"));
        compose.Split("Mcp__MailSource: ").Length.Should().Be(2, "the opt-in is set on the mcp service only");
    }

    private static string McpService(string compose)
    {
        var start = compose.IndexOf("\n  mcp:\n", StringComparison.Ordinal);
        start.Should().BePositive();
        var end = compose.IndexOf("\nvolumes:", start, StringComparison.Ordinal);
        return compose[start..end];
    }
}
