using FluentAssertions;
using MailInsights.Core.Backup;
using MailInsights.Core.Categories;
using MailInsights.Data.Backup;
using MailInsights.Ops;
using MailInsights.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Tests.Integration.Ops;

/// <summary>The ops console: list, verify, restore (refused while the API answers), exit codes and output.</summary>
[Trait("Category", "Integration")]
public sealed class OpsCommandsTests : IDisposable
{
    private static readonly DateTimeOffset BackedUpAt = new(2026, 12, 4, 19, 35, 12, TimeSpan.Zero);

    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    private readonly TempDatabase _db = new();

    private readonly StringWriter _out = new();

    private readonly StringWriter _err = new();

    private bool _apiRunning;

    private string Backups => Path.Combine(_db.Folder, "backups");

    public void Dispose()
    {
        _db.Dispose();
        _out.Dispose();
        _err.Dispose();
    }

    [Fact]
    public async Task List_shows_backups_newest_first_and_ignores_other_files()
    {
        await SeedAsync("a");
        await BackUpAsync(BackedUpAt.AddDays(-1));
        await BackUpAsync(BackedUpAt, BackupKind.PreMigration);
        await File.WriteAllTextAsync(Path.Combine(Backups, "notes.txt"), "x");

        (await RunAsync("list")).Should().Be(0);

        var lines = _out.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        lines[0].Should().Be($"Backups in {Backups}:");
        lines[1].Should().StartWith("mailinsights-backup-2026-12-04_14-35-12-premigration.zip").And.EndWith("before migration");
        lines[2].Should().StartWith("mailinsights-backup-2026-12-03_14-35-12.zip");
        _out.ToString().Should().NotContain("notes.txt");
    }

    [Fact]
    public async Task List_of_a_missing_folder_says_none()
    {
        (await RunAsync("list")).Should().Be(0);
        _out.ToString().Should().Contain("(none)");
    }

    [Fact]
    public async Task Verify_by_file_name_describes_the_backup()
    {
        await SeedAsync("a", "b");
        var backup = await BackUpAsync(BackedUpAt);

        (await RunAsync("verify", backup.FileName)).Should().Be(0);

        _out.ToString().Should().Contain("Manual backup of 2026-12-04 14:35:12 -05:00 (America/Bogota)")
            .And.Contain("Rows: Emails 2")
            .And.Contain("OK: the backup is complete");
    }

    [Fact]
    public async Task Verify_of_a_damaged_file_fails_with_exit_1()
    {
        Directory.CreateDirectory(Backups);
        var fake = Path.Combine(Backups, "mailinsights-backup-2026-12-04_14-35-12.zip");
        await File.WriteAllTextAsync(fake, "not a zip");

        (await RunAsync("verify", fake)).Should().Be(1);

        _err.ToString().Should().Contain("not a readable zip").And.Contain("Not a usable backup.");
    }

    [Fact]
    public async Task Restore_is_refused_while_the_api_answers_and_nothing_changes()
    {
        await SeedAsync("a");
        var backup = await BackUpAsync(BackedUpAt);
        await SeedAsync("b");
        SqliteConnection.ClearAllPools();
        var before = await File.ReadAllBytesAsync(_db.Path);
        _apiRunning = true;

        (await RunAsync("restore", backup.FileName)).Should().Be(1);

        _err.ToString().Should().Contain("The API is running").And.Contain("docker compose stop api").And.Contain("Nothing was changed");
        (await File.ReadAllBytesAsync(_db.Path)).Should().Equal(before);
    }

    [Fact]
    public async Task Restore_replaces_the_database_and_says_what_to_do_next()
    {
        await SeedAsync("a");
        Directory.CreateDirectory(Path.Combine(_db.Folder, "keys"));
        await File.WriteAllTextAsync(Path.Combine(_db.Folder, "keys", "key-1.xml"), "<key/>");
        var backup = await BackUpAsync(BackedUpAt);
        await SeedAsync("b", "c");
        SqliteConnection.ClearAllPools();

        (await RunAsync("restore", backup.FileName)).Should().Be(0);

        var text = _out.ToString();
        text.Should().Contain($"Restored {backup.FileName} into {_db.Path}.")
            .And.Contain("The replaced database was moved to")
            .And.Contain("reconnect each mailbox in Settings")
            .And.Contain("Keys: 0 added")
            .And.NotContain("WARNING");
        await using var db = _db.CreateContext();
        (await db.Emails.Select(e => e.Id).ToListAsync()).Should().Equal("a");
    }

    [Fact]
    public async Task Restore_of_a_missing_file_fails_cleanly()
    {
        (await RunAsync("restore", "mailinsights-backup-2026-01-01_00-00-00.zip")).Should().Be(1);
        _err.ToString().Should().Contain("Backup file not found");
    }

    [Theory]
    [InlineData]
    [InlineData("restore")]
    [InlineData("backup")]
    [InlineData("verify", "a.zip", "extra")]
    public async Task Wrong_arguments_print_usage_with_exit_2(params string[] args)
    {
        (await RunAsync(args)).Should().Be(2);
        _err.ToString().Should().Contain("docker compose stop api");
    }

    private Task<int> RunAsync(params string[] args)
    {
        var options = new OpsOptions(_db.Path, Backups, "http://api.test:8080", Bogota);
        return new OpsCommands(options, _out, _err, _ => Task.FromResult(_apiRunning), new FixedTimeProvider(BackedUpAt.AddDays(2)))
            .RunAsync(args, CancellationToken.None);
    }

    private Task<BackupResult> BackUpAsync(DateTimeOffset at, BackupKind kind = BackupKind.Manual)
    {
        SqliteConnection.ClearAllPools();
        return new BackupWriter(new FixedTimeProvider(at), Bogota)
            .CreateAsync(new BackupRequest(_db.Path, Backups, kind, "local-user", KeysFolder: Path.Combine(_db.Folder, "keys")), CancellationToken.None);
    }

    private async Task SeedAsync(params string[] ids)
    {
        await using var db = _db.CreateContext();
        foreach (var id in ids)
        {
            SeedData.Email(db, id, DemoCategories.OtherId, BackedUpAt);
        }

        await db.SaveChangesAsync();
    }
}
