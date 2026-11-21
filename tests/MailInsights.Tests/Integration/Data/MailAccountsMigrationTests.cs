using FluentAssertions;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MailInsights.Tests.Integration.Data;

/// <summary>Upgrading a Phase 6a database: old emails and watermarks move to the demo mailbox.</summary>
[Trait("Category", "Integration")]
public sealed class MailAccountsMigrationTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mail-insights-mig-" + Guid.NewGuid().ToString("N"));

    public MailAccountsMigrationTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    [Fact]
    public async Task Existing_emails_and_watermarks_belong_to_the_demo_mailbox_after_the_upgrade()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DataSetup.Configure(options, Path.Combine(_folder, "old.db"));
        await using var db = new AppDbContext(options.Options);
        await db.GetService<IMigrator>().MigrateAsync("20261119224521_RunTraceAndTrigger");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Emails" ("Id", "FromName", "FromAddress", "FromDomain", "Subject", "ReceivedAt") VALUES ('msg-001', '', 'a@b.example', 'b.example', 'S', '2026-08-02 00:00:00');
            INSERT INTO "Runs" ("Id", "StartedAt", "Status", "Kind", "ProcessedTo", "ProcessedToEmailId", "EmailsRead", "EmailsProcessed", "ByRules", "ByLlm", "InReview", "InputTokens", "OutputTokens")
            VALUES ('11111111-1111-1111-1111-111111111111', '2026-08-03 00:00:00', 'Completed', 'NewEmails', '2026-08-02 00:00:00', 'msg-001', 1, 1, 1, 0, 0, 0, 0);
            INSERT INTO "Runs" ("Id", "StartedAt", "Status", "Kind", "EmailsRead", "EmailsProcessed", "ByRules", "ByLlm", "InReview", "InputTokens", "OutputTokens")
            VALUES ('22222222-2222-2222-2222-222222222222', '2026-08-04 00:00:00', 'Completed', 'ReprocessReview', 0, 0, 0, 0, 0, 0, 0);
            """);

        await db.Database.MigrateAsync();

        var demo = await db.MailAccounts.SingleAsync();
        demo.Id.Should().Be(MailAccount.DemoAccountId);
        demo.Provider.Should().Be("json");
        demo.Enabled.Should().BeTrue();
        (await db.Emails.SingleAsync()).AccountId.Should().Be(MailAccount.DemoAccountId);
        var row = await db.RunAccounts.SingleAsync();
        row.AccountId.Should().Be(MailAccount.DemoAccountId);
        row.Status.Should().Be(RunStatus.Completed);
        row.ProcessedToEmailId.Should().Be("msg-001", "the demo mailbox continues from its old watermark");
    }
}
