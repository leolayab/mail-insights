using System.Text.Json;
using FluentAssertions;
using MailInsights.Core;
using ModelContextProtocol;

namespace MailInsights.Tests.Integration.Mcp;

[Trait("Category", "Integration")]
public sealed class McpServerIntegrationTests(McpTestServer server) : IClassFixture<McpTestServer>
{
    [Fact]
    public async Task Tools_list_exposes_only_the_three_read_only_tools()
    {
        var tools = await server.Client.ListToolsAsync();

        tools.Select(t => t.Name).Should().BeEquivalentTo("list_accounts", "list_messages", "get_message");
        tools.Should().OnlyContain(t =>
            t.ProtocolTool.Annotations!.ReadOnlyHint == true &&
            t.ProtocolTool.Annotations.DestructiveHint == false &&
            !string.IsNullOrWhiteSpace(t.Description));
    }

    [Fact]
    public async Task List_messages_without_arguments_returns_50_newest_first()
    {
        var result = await server.CallAsync("list_messages");

        var dates = result.EnumerateArray().Select(s => s.GetProperty("receivedAt").GetDateTimeOffset()).ToList();
        dates.Should().HaveCount(MailLimits.DefaultListLimit).And.BeInDescendingOrder();
    }

    [Fact]
    public async Task List_messages_parses_iso_since_and_caps_limit()
    {
        var since = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.FromHours(-5));

        var october = await server.CallAsync("list_messages", new() { ["since"] = "2026-10-01T00:00:00-05:00", ["limit"] = 200 });
        var all = await server.CallAsync("list_messages", new() { ["limit"] = 5000 });

        october.EnumerateArray().Should().NotBeEmpty()
            .And.OnlyContain(s => s.GetProperty("receivedAt").GetDateTimeOffset() >= since);
        october.GetArrayLength().Should().BeLessThan(61);
        all.GetArrayLength().Should().Be(61);
    }

    [Fact]
    public async Task List_messages_snippets_are_masked_and_wrapped()
    {
        var result = await server.CallAsync("list_messages", new() { ["limit"] = 200 });

        foreach (var summary in result.EnumerateArray())
        {
            var id = summary.GetProperty("id").GetString();
            summary.GetProperty("snippet").GetString().Should().StartWith($"<email id=\"{id}\">").And.EndWith("</email>");
        }

        result.GetRawText().Should().NotContain("4000 1234 5678 9017");
    }

    [Fact]
    public async Task Get_message_returns_spanish_text_and_amounts_intact()
    {
        var result = await server.CallAsync("get_message", new() { ["id"] = "msg-008" });

        result.GetProperty("found").GetBoolean().Should().BeTrue();
        var message = result.GetProperty("message");
        message.GetProperty("subject").GetString().Should().Be("Confirmación de tu pedido TM-2026-08812");
        message.GetProperty("bodyText").GetString().Should().Contain("$1.250.000 COP").And.Contain("Envío");
        message.GetProperty("attachments").EnumerateArray().Select(a => a.GetString())
            .Should().Equal("factura-TM-2026-08812.pdf");
    }

    [Fact]
    public async Task Get_message_masks_and_wraps_over_the_protocol()
    {
        var statement = await server.CallAsync("get_message", new() { ["id"] = "msg-042" });
        var injection = await server.CallAsync("get_message", new() { ["id"] = "msg-041" });

        statement.GetRawText().Should().NotContain("4000 1234 5678 9017").And.NotContain("0098-7766-5544");
        statement.GetProperty("message").GetProperty("bodyText").GetString().Should().Contain("**** **** **** 9017");
        injection.GetProperty("message").GetProperty("bodyText").GetString()
            .Should().StartWith("<email id=\"msg-041\">").And.EndWith("</email>");
    }

    [Fact]
    public async Task Get_message_unknown_id_returns_not_found()
    {
        var result = await server.CallAsync("get_message", new() { ["id"] = "msg-999" });

        result.GetProperty("found").GetBoolean().Should().BeFalse();
        // The SDK omits null properties on the wire; absent or null both mean "no message".
        (!result.TryGetProperty("message", out var message) || message.ValueKind == JsonValueKind.Null)
            .Should().BeTrue();
        result.GetProperty("error").GetString().Should().Be("Message 'msg-999' not found.");
    }

    [Fact]
    public async Task Json_mode_lists_only_the_demo_mailbox_and_accepts_its_id()
    {
        var accounts = await server.CallAsync("list_accounts");
        var byId = await server.CallAsync("list_messages", new() { ["account_id"] = MailInsights.Data.Entities.MailAccount.DemoAccountId.ToString(), ["limit"] = 3 });
        var unknown = await server.Client.CallToolAsync("list_messages", new Dictionary<string, object?> { ["account_id"] = Guid.NewGuid().ToString() });

        accounts.GetArrayLength().Should().Be(1);
        accounts[0].GetProperty("provider").GetString().Should().Be("json");
        accounts[0].GetProperty("status").GetString().Should().Be("Ready");
        byId.GetArrayLength().Should().Be(3);
        unknown.IsError.Should().BeTrue();
        McpTestServer.TextOf(unknown).Should().Contain("Unknown account");
    }

    [Fact]
    public async Task Invalid_argument_is_reported_and_server_keeps_working()
    {
        var call = async () =>
        {
            var result = await server.Client.CallToolAsync("list_messages", new Dictionary<string, object?> { ["limit"] = "abc" });
            return result.IsError;
        };

        var outcome = await RecordOutcome(call);
        var after = await server.CallAsync("list_messages", new() { ["limit"] = 1 });

        outcome.Should().Be("error", "a bad argument must be reported, not silently accepted");
        after.GetArrayLength().Should().Be(1);
    }

    private static async Task<string> RecordOutcome(Func<Task<bool?>> call)
    {
        try
        {
            return await call() == true ? "error" : "ok";
        }
        catch (McpException)
        {
            return "error";
        }
    }
}
