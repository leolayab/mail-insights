using FluentAssertions;
using MailInsights.Core;
using MailInsights.Mcp;

namespace MailInsights.Tests.Unit.Mcp;

/// <summary>Keyset paging (oldest first) used by API runs.</summary>
public sealed class JsonFolderMailSourcePagingTests : IDisposable
{
    private static readonly DateTimeOffset Base = new(2026, 9, 1, 12, 0, 0, TimeSpan.FromHours(-5));
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mail-insights-tests-" + Guid.NewGuid().ToString("N"));

    public JsonFolderMailSourcePagingTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task After_returns_oldest_first_and_pages_without_gaps_or_repeats()
    {
        for (var i = 1; i <= 7; i++)
        {
            TestEmails.Write(_folder, $"m-{i:000}", Base.AddHours(i));
        }

        var source = new JsonFolderMailSource(_folder);
        var seen = new List<string>();
        MailCursor? cursor = null;
        while (true)
        {
            var page = await source.ListMessagesAfterAsync(null, cursor, 3, CancellationToken.None);
            if (page.Count == 0)
            {
                break;
            }

            seen.AddRange(page.Select(p => p.Id));
            cursor = MailCursor.Of(page[^1]);
        }

        seen.Should().Equal("m-001", "m-002", "m-003", "m-004", "m-005", "m-006", "m-007");
    }

    [Fact]
    public async Task After_breaks_timestamp_ties_by_id()
    {
        TestEmails.Write(_folder, "b", Base);
        TestEmails.Write(_folder, "a", Base);
        TestEmails.Write(_folder, "c", Base);
        var source = new JsonFolderMailSource(_folder);

        var first = await source.ListMessagesAfterAsync(null, null, 2, CancellationToken.None);
        var second = await source.ListMessagesAfterAsync(null, MailCursor.Of(first[^1]), 2, CancellationToken.None);

        first.Select(s => s.Id).Should().Equal("a", "b");
        second.Select(s => s.Id).Should().Equal("c");
    }

    [Fact]
    public async Task After_applies_since_inclusive_across_time_zones()
    {
        TestEmails.Write(_folder, "old", Base.AddHours(-1));
        TestEmails.Write(_folder, "at", Base);
        TestEmails.Write(_folder, "new", Base.AddHours(1));
        var source = new JsonFolderMailSource(_folder);

        var result = await source.ListMessagesAfterAsync(Base.ToUniversalTime(), null, 50, CancellationToken.None);

        result.Select(s => s.Id).Should().Equal("at", "new");
    }

    [Fact]
    public async Task After_cursor_is_strictly_after()
    {
        TestEmails.Write(_folder, "x", Base);
        TestEmails.Write(_folder, "y", Base.AddMinutes(1));
        var source = new JsonFolderMailSource(_folder);

        var result = await source.ListMessagesAfterAsync(null, new MailCursor(Base, "x"), 50, CancellationToken.None);

        result.Select(s => s.Id).Should().Equal("y");
    }
}
