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
/// Backups hold the Data Protection keys but never a mailbox connection. Restored on a new machine (empty volume),
/// every email is there and Gmail shows Disconnected; reconnecting the same address reuses the same account (its
/// emails and watermark), exactly like a manual disconnect and connect.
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
    public async Task Restored_gmail_is_disconnected_and_reconnecting_reuses_the_same_account()
    {
        // The old machine: Gmail connected, one run over Gmail and the demo mailbox, then Back up now.
        _old.Gmail.Add(Message("g1", _now.AddDays(-2), Text("text/plain", "Hi"), subject: "Hello", from: "News <news@letters.example>"));
        TestEmails.Write(_old.EmailsFolder, "d1", Initial.AddDays(3));
        (await GmailConnect.ConnectAsync(_old)).ToString().Should().Be("/settings?account=connected");
        Guid gmailId;
        using (var client = _old.CreateClient())
        {
            (await _old.RunAndWaitAsync(client)).Status.Should().Be(RunStatus.Completed);
            gmailId = (await GmailConnect.AccountsAsync(client)).Accounts.Single(a => a.Provider == "gmail").Id;
            var created = await (await client.PostAsync(new Uri("/api/backups", UriKind.Relative), null)).Content.ReadFromJsonAsync<BackupCreatedDto>(ApiFactory.Json);
            created!.RowCounts["Emails"].Should().Be(2);
        }

        var backup = Directory.GetFiles(_old.BackupFolder).Single();
        SqliteConnection.ClearAllPools();

        // The new machine: empty volume, restore (database and keys) before the API starts.
        var keys = Path.Combine(Path.GetDirectoryName(_new.DatabasePath)!, "keys");
        var restoredResult = await BackupRestorer.RestoreAsync(backup, _new.DatabasePath, keys, DataSetup.KnownMigrations(), TimeProvider.System, CancellationToken.None);
        restoredResult.KeysAdded.Should().BeGreaterThan(0);
        TestEmails.Write(_new.EmailsFolder, "d2", Initial.AddDays(4));
        using var restored = _new.CreateClient();

        (await _new.WithDbAsync(db => db.Emails.CountAsync())).Should().Be(2, "every email from the backup is there");
        var gmail = (await GmailConnect.AccountsAsync(restored)).Accounts.Single(a => a.Provider == "gmail");
        gmail.Id.Should().Be(gmailId);
        gmail.Status.Should().Be(AccountStatus.Disconnected, "connections are never in backups");

        // A run before reconnecting reads only the demo mailbox and never calls Google.
        var before = await _new.RunAndWaitAsync(restored);
        before.Accounts.Should().Contain(a => a.Provider == "json" && a.Status == RunStatus.Completed && a.EmailsProcessed == 1);
        _new.Gmail.Queries.Should().BeEmpty();

        // Reconnect: the same address matches the restored account, so nothing is duplicated.
        _new.Gmail.Add(Message("g1", _now.AddDays(-2), Text("text/plain", "Hi"), subject: "Hello", from: "News <news@letters.example>"));
        (await GmailConnect.ConnectAsync(_new)).ToString().Should().Be("/settings?account=connected");
        var accounts = (await GmailConnect.AccountsAsync(restored)).Accounts.Where(a => a.Provider == "gmail").ToList();
        accounts.Should().ContainSingle().Which.Id.Should().Be(gmailId);
        accounts[0].Status.Should().Be(AccountStatus.Ready);

        var after = await _new.RunAndWaitAsync(restored);
        after.Accounts.Should().Contain(a => a.Provider == "gmail" && a.Status == RunStatus.Completed);
        (await _new.WithDbAsync(db => db.Emails.CountAsync())).Should().Be(3, "g1 is not stored twice");
    }

    [Fact]
    public async Task A_token_the_keys_cannot_read_shows_expired_without_a_run()
    {
        (await GmailConnect.ConnectAsync(_old)).ToString().Should().Be("/settings?account=connected");
        SqliteConnection.ClearAllPools();

        // The keys are lost (or replaced): the stored token can never be decrypted again.
        Directory.Delete(Path.Combine(Path.GetDirectoryName(_old.DatabasePath)!, "keys"), recursive: true);
        Directory.CreateDirectory(Path.GetDirectoryName(_new.DatabasePath)!);
        foreach (var suffix in new[] { "", "-wal" }.Where(x => File.Exists(_old.DatabasePath + x)))
        {
            File.Copy(_old.DatabasePath + suffix, _new.DatabasePath + suffix);
        }

        using var client = _new.CreateClient();

        var gmail = (await GmailConnect.AccountsAsync(client)).Accounts.Single(a => a.Provider == "gmail");
        gmail.Status.Should().Be(AccountStatus.Expired);
        (await _new.WithDbAsync(db => db.Runs.CountAsync())).Should().Be(0);
    }
}
