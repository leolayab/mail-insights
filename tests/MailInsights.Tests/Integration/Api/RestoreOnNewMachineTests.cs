using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Api.Accounts;
using MailInsights.Api.Backups;
using MailInsights.Api.Runs;
using MailInsights.Data;
using MailInsights.Data.Backup;
using MailInsights.Data.Entities;
using MailInsights.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static MailInsights.Tests.Support.GmailFixtures;

namespace MailInsights.Tests.Integration.Api;

/// <summary>
/// Backups never contain the Data Protection keys. A backup restored where the keys are different (a new volume or
/// machine) keeps all data; the Gmail account cannot decrypt its token, so it turns Expired ("reconnect from
/// Settings") on the next run, which still reads the other mailboxes.
/// </summary>
[Trait("Category", "Integration")]
public sealed class RestoreOnNewMachineTests : IDisposable
{
    private static readonly DateTimeOffset Initial = new(2026, 8, 1, 0, 0, 0, TimeSpan.FromHours(-5));
    private readonly ApiFactory _old = new() { GmailConfigured = true, InitialSince = Initial };
    private readonly ApiFactory _new = new() { GmailConfigured = true, InitialSince = Initial };
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    public void Dispose()
    {
        _old.Dispose();
        _new.Dispose();
    }

    [Fact]
    public async Task Restored_database_keeps_the_data_and_the_gmail_account_turns_expired()
    {
        // The old machine: Gmail connected, one run over Gmail and the demo mailbox, then Back up now.
        _old.Gmail.Add(Message("g1", _now.AddDays(-2), Text("text/plain", "Hi"), subject: "Hello", from: "News <news@letters.example>"));
        TestEmails.Write(_old.EmailsFolder, "d1", Initial.AddDays(3));
        (await GmailConnect.ConnectAsync(_old)).ToString().Should().Be("/settings?account=connected");
        using (var client = _old.CreateClient())
        {
            (await _old.RunAndWaitAsync(client)).Status.Should().Be(RunStatus.Completed);
            var created = await (await client.PostAsync(new Uri("/api/backups", UriKind.Relative), null)).Content.ReadFromJsonAsync<BackupCreatedDto>(ApiFactory.Json);
            created!.RowCounts["Emails"].Should().Be(2);
        }

        var backup = Directory.GetFiles(_old.BackupFolder).Single();
        SqliteConnection.ClearAllPools();

        // The new machine: empty volume (new Data Protection keys), restore before the API starts.
        await BackupRestorer.RestoreAsync(backup, _new.DatabasePath, DataSetup.KnownMigrations(), TimeProvider.System, CancellationToken.None);
        TestEmails.Write(_new.EmailsFolder, "d2", Initial.AddDays(4));
        using var restored = _new.CreateClient();

        var emails = await _new.WithDbAsync(db => db.Emails.CountAsync());
        emails.Should().Be(2, "every email from the backup is there");

        var run = await _new.RunAndWaitAsync(restored);

        run.Accounts.Should().Contain(a => a.Provider == "gmail" && a.Status == RunStatus.Failed && a.ErrorMessage == "Gmail connection expired, reconnect from Settings");
        run.Accounts.Should().Contain(a => a.Provider == "json" && a.Status == RunStatus.Completed && a.EmailsProcessed == 1, "the other mailboxes are still read");
        var accounts = await restored.GetFromJsonAsync<AccountsDto>(new Uri("/api/accounts", UriKind.Relative), ApiFactory.Json);
        accounts!.Accounts.Should().Contain(a => a.Provider == "gmail" && a.Status == AccountStatus.Expired);
        _new.Gmail.Queries.Should().BeEmpty("the token could not be decrypted, so Google was never called");
    }
}
