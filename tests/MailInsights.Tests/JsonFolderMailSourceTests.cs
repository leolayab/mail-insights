using System.Text.Json;
using FluentAssertions;
using MailInsights.Core;
using MailInsights.Mcp;

namespace MailInsights.Tests;

public sealed class JsonFolderMailSourceTests : IDisposable
{
    private static readonly DateTimeOffset Base = new(2026, 9, 1, 12, 0, 0, TimeSpan.FromHours(-5));
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mail-insights-tests-" + Guid.NewGuid().ToString("N"));

    public JsonFolderMailSourceTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    internal static void WriteEmail(string folder, string id, DateTimeOffset receivedAt, string body = "Hello")
    {
        var json = JsonSerializer.Serialize(new
        {
            id,
            from = new { name = "Sender " + id, address = id + "@sender.example" },
            to = new[] { new { name = "Me", address = "me@correo.example" } },
            subject = "Subject " + id,
            receivedAt = receivedAt.ToString("O"),
            bodyText = body,
            bodyHtml = "<p>" + body + "</p>",
            attachments = new[] { id + ".pdf" },
        });
        File.WriteAllText(Path.Combine(folder, id + ".json"), json);
    }

    private JsonFolderMailSource SourceWith(int count)
    {
        for (var i = 1; i <= count; i++)
        {
            WriteEmail(_folder, $"m-{i:000}", Base.AddHours(i));
        }

        return new JsonFolderMailSource(_folder);
    }

    [Fact]
    public async Task List_returns_newest_first()
    {
        var source = SourceWith(5);

        var result = await source.ListMessagesAsync(null, 50, CancellationToken.None);

        result.Select(s => s.Id).Should().Equal("m-005", "m-004", "m-003", "m-002", "m-001");
        result.Should().BeInDescendingOrder(s => s.ReceivedAt);
    }

    [Fact]
    public async Task List_respects_limit()
    {
        var source = SourceWith(5);

        var result = await source.ListMessagesAsync(null, 2, CancellationToken.None);

        result.Select(s => s.Id).Should().Equal("m-005", "m-004");
    }

    [Fact]
    public async Task List_caps_limit_at_200()
    {
        var source = SourceWith(205);

        var result = await source.ListMessagesAsync(null, 1000, CancellationToken.None);

        result.Should().HaveCount(MailLimits.MaxListLimit);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task List_with_non_positive_limit_returns_one(int limit)
    {
        var source = SourceWith(3);

        var result = await source.ListMessagesAsync(null, limit, CancellationToken.None);

        result.Should().ContainSingle().Which.Id.Should().Be("m-003");
    }

    [Fact]
    public async Task List_filters_by_since_inclusive()
    {
        var source = SourceWith(5);

        var result = await source.ListMessagesAsync(Base.AddHours(3), 50, CancellationToken.None);

        result.Select(s => s.Id).Should().Equal("m-005", "m-004", "m-003");
    }

    [Fact]
    public async Task List_compares_since_across_time_zones()
    {
        var source = SourceWith(3);
        var sinceUtc = Base.AddHours(2).ToUniversalTime();

        var result = await source.ListMessagesAsync(sinceUtc, 50, CancellationToken.None);

        result.Select(s => s.Id).Should().Equal("m-003", "m-002");
    }

    [Fact]
    public async Task List_snippet_is_collapsed_and_at_most_200_chars()
    {
        WriteEmail(_folder, "long", Base, string.Join("\n\n", Enumerable.Repeat("palabra   larga", 100)));
        var source = new JsonFolderMailSource(_folder);

        var summary = (await source.ListMessagesAsync(null, 50, CancellationToken.None)).Single();

        summary.Snippet.Length.Should().BeLessThanOrEqualTo(200);
        summary.Snippet.Should().StartWith("palabra larga palabra larga").And.EndWith("…").And.NotContain("\n");
        summary.From.Should().Be(new EmailAddress("Sender long", "long@sender.example"));
    }

    [Fact]
    public async Task List_snippet_is_masked_before_truncation()
    {
        WriteEmail(_folder, "card", Base, new string('a', 190) + " 4000 1234 5678 9010");
        var source = new JsonFolderMailSource(_folder);

        var summary = (await source.ListMessagesAsync(null, 50, CancellationToken.None)).Single();

        summary.Snippet.Should().NotContainAny("4000", "1234", "5678");
    }

    [Fact]
    public async Task Get_returns_raw_unmasked_body_for_deterministic_code()
    {
        WriteEmail(_folder, "card", Base, "Card 4000 1234 5678 9010");
        var source = new JsonFolderMailSource(_folder);

        var message = await source.GetMessageAsync("card", CancellationToken.None);

        message!.Body.Should().Be("Card 4000 1234 5678 9010");
    }

    [Fact]
    public async Task Get_returns_full_message_by_id()
    {
        var source = SourceWith(3);

        var message = await source.GetMessageAsync("m-002", CancellationToken.None);

        message.Should().NotBeNull();
        message!.Id.Should().Be("m-002");
        message.From.Should().Be("Sender m-002 <m-002@sender.example>");
        message.Sender.Should().Be(new EmailAddress("Sender m-002", "m-002@sender.example"));
        message.To.Should().ContainSingle().Which.Address.Should().Be("me@correo.example");
        message.Subject.Should().Be("Subject m-002");
        message.Body.Should().Be("Hello");
        message.BodyHtml.Should().Be("<p>Hello</p>");
        message.Attachments.Should().Equal("m-002.pdf");
        message.ReceivedAt.Should().Be(Base.AddHours(2));
    }

    [Theory]
    [InlineData("does-not-exist")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Get_unknown_id_returns_null(string id)
    {
        var source = SourceWith(2);

        var message = await source.GetMessageAsync(id, CancellationToken.None);

        message.Should().BeNull();
    }

    [Fact]
    public async Task Missing_folder_throws()
    {
        var source = new JsonFolderMailSource(Path.Combine(_folder, "missing"));

        var act = () => source.ListMessagesAsync(null, 10, CancellationToken.None);

        await act.Should().ThrowAsync<DirectoryNotFoundException>();
    }

    [Fact]
    public async Task Real_dataset_loads_all_60_emails()
    {
        var source = new JsonFolderMailSource(RepoPaths.EmailsFolder);

        var all = await source.ListMessagesAsync(null, 200, CancellationToken.None);

        all.Should().HaveCount(60);
        all.Should().BeInDescendingOrder(s => s.ReceivedAt);
        all.Should().OnlyContain(s => s.Snippet.Length > 0 && s.Snippet.Length <= 200);
    }
}
