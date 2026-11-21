using System.Net;
using FluentAssertions;
using MailInsights.Core;
using MailInsights.Mail;
using MailInsights.Mail.Gmail;
using static MailInsights.Tests.Support.GmailFixtures;

namespace MailInsights.Tests.Unit.Mail;

/// <summary>The real Google client and our source over <see cref="FakeGmailServer"/>: no network, no account.</summary>
public sealed class GmailMailSourceTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly FakeGmailServer _server = new();
    private readonly List<TimeSpan> _delays = [];

    public void Dispose() => _server.Dispose();

    private IMailSource Source() =>
        new GmailMailProvider(new GmailOptions { ClientId = "id", ClientSecret = "secret" }, () => new NonDisposing(_server), delay: Record)
            .CreateSource(new MailAccountRef(Guid.NewGuid(), "gmail"), new FixedToken());

    private Task Record(TimeSpan delay, CancellationToken ct)
    {
        _delays.Add(delay);
        return Task.CompletedTask;
    }

    private void Seed(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _server.Add(Message($"id{i:D3}", T0.AddMinutes(i), subject: $"Subject {i}"));
        }
    }

    [Fact]
    public void Query_uses_unix_seconds_and_excludes_spam_trash_drafts_and_sent()
    {
        GmailQuery.Build(T0).Should().Be($"after:{T0.ToUnixTimeSeconds() - 1} -in:spam -in:trash -in:drafts -in:sent -in:chats");
        GmailQuery.Build(null).Should().Be("-in:spam -in:trash -in:drafts -in:sent -in:chats");
    }

    [Fact]
    public async Task Lists_across_several_pages_oldest_first_with_namespaced_ids()
    {
        _server.ListPageSize = 2;
        Seed(5);
        var source = Source();

        var page = await source.ListMessagesAfterAsync(T0.AddMinutes(-1), null, 10, CancellationToken.None);

        page.Select(s => s.Id).Should().Equal("gmail:id000", "gmail:id001", "gmail:id002", "gmail:id003", "gmail:id004");
        page[0].Subject.Should().Be("Subject 0");
        _server.Log.Count(l => l == "GET list").Should().Be(3, "5 ids in pages of 2");
        _server.Queries.Should().AllBe(GmailQuery.Build(T0.AddMinutes(-1)));
    }

    [Fact]
    public async Task Paging_by_cursor_continues_without_skipping_or_listing_again()
    {
        Seed(5);
        var source = Source();

        var first = await source.ListMessagesAfterAsync(T0, null, 2, CancellationToken.None);
        var second = await source.ListMessagesAfterAsync(T0, MailCursor.Of(first[^1]), 2, CancellationToken.None);
        var third = await source.ListMessagesAfterAsync(T0, MailCursor.Of(second[^1]), 2, CancellationToken.None);
        var empty = await source.ListMessagesAfterAsync(T0, MailCursor.Of(third[^1]), 2, CancellationToken.None);

        first.Concat(second).Concat(third).Select(s => s.Id).Should().Equal("gmail:id000", "gmail:id001", "gmail:id002", "gmail:id003", "gmail:id004");
        empty.Should().BeEmpty();
        _server.Log.Count(l => l == "GET list").Should().Be(1, "the listing is reused within a run");
    }

    [Fact]
    public async Task Bodies_are_fetched_in_batches_of_at_most_50()
    {
        Seed(120);
        var source = Source();
        var ids = Enumerable.Range(0, 120).Select(i => $"gmail:id{i:D3}").ToList();

        var messages = await source.GetMessagesAsync(ids, CancellationToken.None);

        messages.Should().HaveCount(120);
        messages[0].Body.Should().Be("Hello id000");
        _server.Batches.Select(b => b.Count).Should().Equal(50, 50, 20);
        _server.BatchBodies.Should().AllSatisfy(b => b.Should().NotContain("format=metadata", "full is Gmail's default format"));
    }

    [Fact]
    public async Task Unknown_and_foreign_ids_are_left_out()
    {
        Seed(1);
        var source = Source();

        var messages = await source.GetMessagesAsync(["gmail:id000", "gmail:gone", "msg-001"], CancellationToken.None);

        messages.Select(m => m.Id).Should().Equal("gmail:id000");
        (await source.GetMessageAsync("gmail:gone", CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task List_call_rate_limited_with_429_is_retried_with_backoff()
    {
        Seed(2);
        _server.ListFailures.Enqueue(HttpStatusCode.TooManyRequests);
        _server.ListFailures.Enqueue(HttpStatusCode.TooManyRequests);
        var source = Source();

        var page = await source.ListMessagesAfterAsync(T0.AddMinutes(-1), null, 10, CancellationToken.None);

        page.Should().HaveCount(2);
        _server.Log.Count(l => l == "GET list").Should().Be(3);
        _delays.Should().HaveCount(2);
        _delays[1].Should().BeGreaterThan(_delays[0] / 2, "the wait grows (with jitter)");
    }

    [Fact]
    public async Task Rate_limited_batch_items_are_retried()
    {
        Seed(3);
        _server.ItemRateLimits["id001"] = 2;
        var source = Source();

        var messages = await source.GetMessagesAsync(["gmail:id000", "gmail:id001", "gmail:id002"], CancellationToken.None);

        messages.Select(m => m.Id).Should().Equal("gmail:id000", "gmail:id001", "gmail:id002");
        _server.Batches.Select(b => b.Count).Should().Equal(3, 1, 1);
        _delays.Should().HaveCount(2);
    }

    [Fact]
    public async Task Revoked_access_reports_an_expired_connection()
    {
        Seed(1);
        _server.Unauthorized = true;
        var source = Source();

        var act = () => source.ListMessagesAfterAsync(T0, null, 10, CancellationToken.None);

        (await act.Should().ThrowAsync<MailConnectionExpiredException>()).Which.Message.Should().Be("Gmail connection expired, reconnect from Settings");
    }

    [Fact]
    public async Task Only_read_requests_are_ever_sent()
    {
        Seed(3);
        var source = Source();

        var page = await source.ListMessagesAfterAsync(T0.AddMinutes(-1), null, 10, CancellationToken.None);
        await source.GetMessagesAsync(page.Select(p => p.Id).ToList(), CancellationToken.None);

        _server.Requests.Should().AllSatisfy(r => r.Should().Match(x => x.StartsWith("GET ", StringComparison.Ordinal) || x.StartsWith("POST https://gmail.googleapis.com/batch", StringComparison.Ordinal)));
        string.Join("\n", _server.BatchBodies).Should().NotMatchRegex("(?m)^(POST|PUT|PATCH|DELETE) ");
    }

    [Fact]
    public void Gmail_code_never_mentions_a_modifying_call()
    {
        var folder = Path.Combine(RepoPaths.Root, "src", "MailInsights.Mail", "Gmail");
        var code = string.Join("\n", Directory.GetFiles(folder, "*.cs").Select(File.ReadAllText));

        foreach (var call in new[] { ".Modify(", ".BatchModify(", ".Trash(", ".Untrash(", ".Delete(", ".BatchDelete(", ".Send(", ".Insert(", ".Import(", ".Labels.", ".Drafts.", ".Settings.", ".Threads.", ".Watch(", ".Stop(" })
        {
            code.Should().NotContain(call, "the Gmail source is read-only");
        }

        typeof(IGmailApi).GetMethods().Select(m => m.Name).Should().BeEquivalentTo("ListIdsAsync", "GetBatchAsync", "GetProfileAddressAsync");
    }

    private sealed class FixedToken : ITokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken ct) => Task.FromResult(FakeGmailServer.AccessToken);

        public void Invalidate()
        {
        }
    }
}
