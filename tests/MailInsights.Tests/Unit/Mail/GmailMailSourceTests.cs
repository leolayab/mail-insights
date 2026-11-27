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
    private static readonly Guid Account = new("5a5a5a5a-1111-2222-3333-444455556666");
    private readonly FakeGmailServer _server = new();
    private readonly List<TimeSpan> _delays = [];

    public void Dispose() => _server.Dispose();

    private IMailSource Source(Guid? account = null, int maxListedIds = 50_000) =>
        new GmailMailProvider(new GmailOptions { ClientId = "id", ClientSecret = "secret", MaxListedIds = maxListedIds }, () => new NonDisposing(_server), delay: Record)
            .CreateSource(new MailAccountRef(account ?? Account, "gmail"), new FixedToken());

    /// <summary>The id the source gives a Gmail message of the test account.</summary>
    private static string Id(string raw) => GmailMailSource.IdPrefixFor(Account) + raw;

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

        page.Select(s => s.Id).Should().Equal(Id("id000"), Id("id001"), Id("id002"), Id("id003"), Id("id004"));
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

        first.Concat(second).Concat(third).Select(s => s.Id).Should().Equal(Id("id000"), Id("id001"), Id("id002"), Id("id003"), Id("id004"));
        empty.Should().BeEmpty();
        _server.Log.Count(l => l == "GET list").Should().Be(1, "the listing is reused within a run");
    }

    [Fact]
    public async Task Bodies_are_fetched_in_batches_of_at_most_50()
    {
        Seed(120);
        var source = Source();
        var ids = Enumerable.Range(0, 120).Select(i => Id($"id{i:D3}")).ToList();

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

        var messages = await source.GetMessagesAsync([Id("id000"), Id("gone"), "msg-001"], CancellationToken.None);

        messages.Select(m => m.Id).Should().Equal(Id("id000"));
        (await source.GetMessageAsync(Id("gone"), CancellationToken.None)).Should().BeNull();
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

        var messages = await source.GetMessagesAsync([Id("id000"), Id("id001"), Id("id002")], CancellationToken.None);

        messages.Select(m => m.Id).Should().Equal(Id("id000"), Id("id001"), Id("id002"));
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
    public async Task Emails_sharing_one_internal_date_across_several_batches_are_all_read_once_in_id_order()
    {
        // 120 emails received in the same millisecond: more than two metadata batches of 50.
        for (var i = 0; i < 120; i++)
        {
            _server.Add(Message($"tie{i:D3}", T0));
        }

        _server.Add(Message("later", T0.AddMinutes(1)));
        var source = Source();
        var read = new List<string>();
        MailCursor? cursor = null;

        for (var pages = 0; pages < 20; pages++)
        {
            var page = await source.ListMessagesAfterAsync(T0.AddMinutes(-1), cursor, 20, CancellationToken.None);
            if (page.Count == 0)
            {
                break;
            }

            read.AddRange(page.Select(p => p.Id));
            cursor = MailCursor.Of(page[^1]);
        }

        var expected = Enumerable.Range(0, 120).Select(i => Id($"tie{i:D3}")).Order(StringComparer.Ordinal).Append(Id("later"));
        read.Should().Equal(expected, "no email of the tie group is skipped or repeated");
    }

    [Fact]
    public async Task Ids_carry_the_account_so_two_mailboxes_never_share_an_email()
    {
        Seed(1);
        var other = new Guid("0b0b0b0b-0000-0000-0000-000000000001");
        var mine = Source();
        var theirs = Source(other);

        var myPage = await mine.ListMessagesAfterAsync(T0.AddMinutes(-1), null, 10, CancellationToken.None);
        var theirPage = await theirs.ListMessagesAfterAsync(T0.AddMinutes(-1), null, 10, CancellationToken.None);

        myPage.Single().Id.Should().Be($"gmail:{Account:N}:id000");
        theirPage.Single().Id.Should().Be($"gmail:{other:N}:id000", "the same Gmail id in another mailbox is another email");
        _server.Batches.Clear();
        (await mine.GetMessagesAsync([theirPage.Single().Id], CancellationToken.None)).Should().BeEmpty("a source only fetches its own account's ids");
        _server.Batches.Should().BeEmpty();
    }

    [Fact]
    public async Task Listing_goes_down_to_the_true_oldest_email()
    {
        _server.ListPageSize = 4;
        Seed(30);
        var source = Source();

        var page = await source.ListMessagesAfterAsync(T0.AddMinutes(-1), null, 3, CancellationToken.None);

        page.Select(p => p.Id).Should().Equal(Id("id000"), Id("id001"), Id("id002"));
        _server.Log.Count(l => l == "GET list").Should().Be(8, "30 ids in pages of 4");
    }

    [Fact]
    public async Task More_ids_than_the_safety_limit_fail_instead_of_dropping_the_oldest()
    {
        _server.ListPageSize = 4;
        Seed(30);
        var source = Source(maxListedIds: 20);

        var act = () => source.ListMessagesAfterAsync(T0.AddMinutes(-1), null, 3, CancellationToken.None);

        (await act.Should().ThrowAsync<MailListingTooLargeException>()).Which.Message
            .Should().Be($"Gmail has more than 20 emails to read since {T0.AddMinutes(-1):yyyy-MM-dd}; lower Runs:GmailInitialSinceDays");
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
