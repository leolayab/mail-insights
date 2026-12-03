using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Core;
using MailInsights.Core.Pipeline;
using MailInsights.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Tests.Integration.Data;

/// <summary>WAL + busy timeout: the dashboard reads while a run writes, with no "database is locked" errors.</summary>
[Trait("Category", "Integration")]
public sealed class ConcurrentAccessTests : IDisposable
{
    private readonly TempDatabase _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Connections_use_wal_journal_mode()
    {
        await using var db = _db.CreateContext();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";

        (await command.ExecuteScalarAsync() as string).Should().Be("wal");
    }

    [Fact]
    public async Task Readers_never_fail_while_a_run_is_writing()
    {
        const int emails = 300;
        var context = new SaveContext(DateTime.UtcNow, null, new Dictionary<string, string>());
        using var done = new CancellationTokenSource();
        var errors = new List<Exception>();
        var reads = 0;

        var writer = Task.Run(async () =>
        {
            try
            {
                for (var i = 0; i < emails; i++)
                {
                    await using var db = _db.CreateContext();
                    var message = new EmailMessage($"m{i:000}", "a@b.example", "s", "body", DateTimeOffset.UtcNow.AddMinutes(i));
                    var result = new PipelineResult(message.Id, DemoCategories.OtherId, PipelineSources.Rules, 1, [], null, null, false, [], null);
                    await new EmailResultWriter(db).SaveAsync(message, result, context, CancellationToken.None);
                }
            }
            finally
            {
                await done.CancelAsync();
            }
        });

        var readers = Enumerable.Range(0, 4).Select(reader => Task.Run(async () =>
        {
            while (!done.IsCancellationRequested)
            {
                try
                {
                    await using var db = _db.CreateContext();
                    _ = await db.Emails.CountAsync();
                    _ = await db.Classifications.GroupBy(c => c.CategoryId).Select(g => g.Count()).ToListAsync();
                    Interlocked.Increment(ref reads);
                }
                catch (SqliteException ex)
                {
                    lock (errors)
                    {
                        errors.Add(ex);
                    }
                }
            }
        })).ToList();

        await writer;
        await Task.WhenAll(readers);

        errors.Should().BeEmpty();
        reads.Should().BeGreaterThan(0);
        await using var check = _db.CreateContext();
        (await check.Emails.CountAsync()).Should().Be(emails);
    }
}
