using System.ComponentModel;
using System.Reflection;
using FluentAssertions;
using MailInsights.Core;
using MailInsights.Mcp;
using ModelContextProtocol.Server;

namespace MailInsights.Tests;

public class MailToolsTests
{
    private static readonly MailTools Tools = new(new JsonFolderMailSource(RepoPaths.EmailsFolder));

    [Fact]
    public async Task List_messages_defaults_to_50_newest_first()
    {
        var result = await Tools.ListMessages();

        result.Should().HaveCount(MailLimits.DefaultListLimit);
        result.Should().BeInDescendingOrder(s => s.ReceivedAt);
    }

    [Fact]
    public async Task List_messages_caps_limit_and_filters_by_since()
    {
        var since = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.FromHours(-5));

        var capped = await Tools.ListMessages(limit: 5000);
        var october = await Tools.ListMessages(since: since, limit: 200);

        capped.Should().HaveCount(60);
        october.Should().NotBeEmpty().And.OnlyContain(s => s.ReceivedAt >= since);
        october.Count.Should().BeLessThan(60);
    }

    [Fact]
    public async Task Get_message_returns_full_message()
    {
        var first = (await Tools.ListMessages(limit: 1)).Single();

        var result = await Tools.GetMessage(first.Id);

        result.Found.Should().BeTrue();
        result.Error.Should().BeNull();
        result.Message!.Id.Should().Be(first.Id);
        result.Message.From.Should().Be(first.From);
        result.Message.BodyText.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Get_message_unknown_id_returns_clear_not_found()
    {
        var result = await Tools.GetMessage("msg-999");

        result.Found.Should().BeFalse();
        result.Message.Should().BeNull();
        result.Error.Should().Be("Message 'msg-999' not found.");
    }

    [Fact]
    public void Only_read_only_tools_are_exposed()
    {
        var tools = typeof(MailTools).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() is not null)
            .SelectMany(t => t.GetMethods())
            .Select(m => (Method: m, Attr: m.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(x => x.Attr is not null)
            .ToList();

        tools.Select(t => t.Attr!.Name).Should().BeEquivalentTo("list_messages", "get_message");
        tools.Should().OnlyContain(t => t.Attr!.ReadOnly && !t.Attr.Destructive);
        tools.Should().OnlyContain(t => !string.IsNullOrWhiteSpace(t.Method.GetCustomAttribute<DescriptionAttribute>()!.Description));
    }
}
