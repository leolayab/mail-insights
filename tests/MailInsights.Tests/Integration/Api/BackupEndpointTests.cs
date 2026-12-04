using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Api.Backups;
using MailInsights.Api.Runs;
using MailInsights.Core.Backup;
using MailInsights.Data;
using MailInsights.Data.Backup;
using MailInsights.Data.Entities;
using MailInsights.Tests.Support;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace MailInsights.Tests.Integration.Api;

/// <summary>POST/GET /api/backups, retention, runs and backups never overlapping, and the pre-migration backup.</summary>
[Trait("Category", "Integration")]
public sealed class BackupEndpointTests : IDisposable
{
    // 2026-12-04 14:35:12 in Bogota (UTC-5).
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 19, 35, 12, TimeSpan.Zero);

    private static readonly Uri Backups = new("/api/backups", UriKind.Relative);

    private static readonly Uri Runs = new("/api/runs", UriKind.Relative);

    private readonly ApiFactory _factory = new() { InitialSince = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.FromHours(-5)), Time = new FixedTimeProvider(Now) };

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Back_up_now_creates_a_dated_verified_backup()
    {
        TestEmails.Write(_factory.EmailsFolder, "a", new DateTimeOffset(2026, 9, 1, 10, 0, 0, TimeSpan.Zero));
        using var client = CreateClient();
        (await _factory.RunAndWaitAsync(client)).Status.Should().Be(RunStatus.Completed);

        var response = await client.PostAsync(Backups, null);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await response.Content.ReadFromJsonAsync<BackupCreatedDto>(ApiFactory.Json);
        created!.Backup.FileName.Should().Be("mailinsights-backup-2026-12-04_14-35-12.zip");
        created.Backup.Kind.Should().Be(BackupKind.Manual);
        created.Backup.CreatedAt.Should().Be(Now);
        created.RowCounts["Emails"].Should().Be(1);
        created.RowCounts["Runs"].Should().Be(1);
        created.Deleted.Should().BeEmpty();

        var path = Path.Combine(_factory.BackupFolder, created.Backup.FileName);
        new FileInfo(path).Length.Should().Be(created.Backup.SizeBytes);
        var verification = await BackupVerifier.VerifyAsync(path, CancellationToken.None);
        verification.IsValid.Should().BeTrue(string.Join(" ", verification.Errors));
        verification.Manifest!.TriggeredBy.Should().Be("local-user");
    }

    [Fact]
    public async Task List_shows_backups_newest_first_with_the_host_folder()
    {
        _factory.Settings["Backup:HostPath"] = @"C:\backups";
        using var client = CreateClient();
        (await client.PostAsync(Backups, null)).EnsureSuccessStatusCode();
        (await client.PostAsync(Backups, null)).EnsureSuccessStatusCode();

        var list = await client.GetFromJsonAsync<BackupsDto>(Backups, ApiFactory.Json);

        list!.Folder.Should().Be(@"C:\backups");
        list.RetentionDays.Should().Be(7);
        list.InProgress.Should().BeFalse();
        list.LastError.Should().BeNull();
        list.Backups.Select(b => b.FileName).Should().Equal(
            "mailinsights-backup-2026-12-04_14-35-12-2.zip",
            "mailinsights-backup-2026-12-04_14-35-12.zip");
        list.Backups.Should().OnlyContain(b => b.CreatedAt == Now && b.SizeBytes > 0 && b.Kind == BackupKind.Manual);
    }

    [Fact]
    public async Task List_without_a_folder_is_empty()
    {
        using var client = CreateClient();

        var list = await client.GetFromJsonAsync<BackupsDto>(Backups, ApiFactory.Json);

        list!.Backups.Should().BeEmpty();
        list.Folder.Should().Be(_factory.BackupFolder);
    }

    [Fact]
    public async Task Retention_deletes_backups_older_than_seven_days_and_nothing_else()
    {
        Directory.CreateDirectory(_factory.BackupFolder);
        var local = new DateTime(2026, 12, 4, 14, 35, 12);
        var old = Touch(BackupFileName.Format(local.AddDays(-8), BackupKind.Manual));
        var oldPre = Touch(BackupFileName.Format(local.AddDays(-30), BackupKind.PreMigration));
        var recent = Touch(BackupFileName.Format(local.AddDays(-6), BackupKind.Manual));
        var notes = Touch("notes.txt");
        var temp = Touch(BackupFileName.Format(local.AddDays(-20), BackupKind.Manual) + BackupFileName.TempSuffix);
        Directory.CreateDirectory(Path.Combine(_factory.BackupFolder, "pre-restore-2026-11-01_10-00-00"));
        using var client = CreateClient();

        var response = await client.PostAsync(Backups, null);

        var created = await response.Content.ReadFromJsonAsync<BackupCreatedDto>(ApiFactory.Json);
        created!.Deleted.Should().BeEquivalentTo(old, oldPre);
        Directory.GetFileSystemEntries(_factory.BackupFolder).Select(Path.GetFileName).Should().BeEquivalentTo(
            recent, notes, temp, "pre-restore-2026-11-01_10-00-00", created.Backup.FileName);
    }

    [Fact]
    public async Task Back_up_now_is_refused_while_a_run_is_active()
    {
        using var client = CreateClient();
        await _factory.WithDbAsync(async db =>
        {
            db.Runs.Add(new PipelineRun { Id = Guid.NewGuid(), Status = RunStatus.Running, StartedAt = Now.UtcDateTime });
            await db.SaveChangesAsync();
        });

        var response = await client.PostAsync(Backups, null);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadFromJsonAsync<ProblemDetails>())!.Title.Should().Be("Run in progress");
        Directory.Exists(_factory.BackupFolder).Should().BeFalse();
    }

    [Fact]
    public async Task Run_now_and_a_second_backup_are_refused_during_a_backup()
    {
        using var client = CreateClient();
        var coordinator = _factory.Services.GetRequiredService<RunCoordinator>();
        (await coordinator.TryBeginBackupAsync(CancellationToken.None)).Status.Should().Be(BackupStartStatus.Started);

        var run = await client.PostAsync(Runs, null);
        var reprocess = await client.PostAsync(new Uri("/api/runs/reprocess-review", UriKind.Relative), null);
        var backup = await client.PostAsync(Backups, null);
        var list = await client.GetFromJsonAsync<BackupsDto>(Backups, ApiFactory.Json);

        run.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await run.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Title.Should().Be("Backup in progress");
        problem.Detail.Should().Be(RunEndpoints.BackupInProgressMessage);
        reprocess.StatusCode.Should().Be(HttpStatusCode.BadRequest, "without a model the model check answers first");
        backup.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await backup.Content.ReadFromJsonAsync<ProblemDetails>())!.Title.Should().Be("Backup in progress");
        list!.InProgress.Should().BeTrue();

        await coordinator.EndBackupAsync();
        (await client.PostAsync(Runs, null)).StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task Unwritable_folder_returns_503_and_the_error_is_listed_until_the_next_success()
    {
        var blocker = Path.Combine(_factory.Folder, "blocker");
        await File.WriteAllTextAsync(blocker, "a file, not a folder");
        _factory.BackupFolder = Path.Combine(blocker, "backups");
        using var client = CreateClient();

        var response = await client.PostAsync(Backups, null);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Title.Should().Be("Backup folder not available");
        problem.Detail.Should().Contain(_factory.BackupFolder);
        var list = await client.GetFromJsonAsync<BackupsDto>(Backups, ApiFactory.Json);
        list!.LastError!.Message.Should().Contain("cannot be created or is not writable");
        list.LastError.At.Should().Be(Now);

        File.Delete(blocker);
        (await client.PostAsync(Backups, null)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await client.GetFromJsonAsync<BackupsDto>(Backups, ApiFactory.Json))!.LastError.Should().BeNull();
    }

    [Fact]
    public async Task Back_up_now_needs_the_client_header()
    {
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, Backups);
        client.DefaultRequestHeaders.Remove(ApiFactory.ClientHeader);

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Backups_record_metrics_and_a_span()
    {
        using var client = CreateClient();
        (await client.PostAsync(Backups, null)).EnsureSuccessStatusCode();

        _factory.FlushMetrics();
        _factory.Telemetry.MetricPoints().Should().Contain(p => p.Metric == "mailinsights.backup.runs"
            && p.Tags.Contains("kind=Manual") && p.Tags.Contains("outcome=success"));
        _factory.Telemetry.MetricPoints().Should().Contain(p => p.Metric == "mailinsights.backup.size");
        var span = await _factory.Telemetry.WaitForSpanAsync(s => s.OperationName == "backup.create");
        span.GetTagItem("backup.file").Should().Be("mailinsights-backup-2026-12-04_14-35-12.zip");
    }

    [Fact]
    public async Task Pending_migrations_on_an_existing_database_are_backed_up_first()
    {
        await CreateOldDatabaseAsync();
        using var client = CreateClient();

        var list = await client.GetFromJsonAsync<BackupsDto>(Backups, ApiFactory.Json);

        var backup = list!.Backups.Should().ContainSingle().Subject;
        backup.FileName.Should().Be("mailinsights-backup-2026-12-04_14-35-12-premigration.zip");
        backup.Kind.Should().Be(BackupKind.PreMigration);
        var verification = await BackupVerifier.VerifyAsync(Path.Combine(_factory.BackupFolder, backup.FileName), CancellationToken.None);
        verification.IsValid.Should().BeTrue();
        verification.Manifest!.LastMigration.Should().Be("20261119171638_InitialCreate", "the backup holds the database before migrating");
        (await LastMigrationAsync()).Should().NotBe("20261119171638_InitialCreate", "startup then migrated it");
    }

    [Fact]
    public async Task A_new_database_or_an_up_to_date_one_is_not_backed_up_at_startup()
    {
        using var client = CreateClient();
        (await client.GetFromJsonAsync<BackupsDto>(Backups, ApiFactory.Json))!.Backups.Should().BeEmpty("a brand-new database has nothing to protect");

        // A second host on the same, now up-to-date database: startup runs again with nothing pending.
        using var restarted = _factory.WithWebHostBuilder(_ => { });
        using var again = restarted.CreateClient();
        (await again.GetFromJsonAsync<BackupsDto>(Backups, ApiFactory.Json))!.Backups.Should().BeEmpty();
        Directory.Exists(_factory.BackupFolder).Should().BeFalse();
    }

    [Fact]
    public async Task Pre_migration_backup_can_be_turned_off()
    {
        await CreateOldDatabaseAsync();
        _factory.Settings["Backup:PreMigration"] = "false";
        using var client = CreateClient();

        (await client.GetFromJsonAsync<BackupsDto>(Backups, ApiFactory.Json))!.Backups.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_pre_migration_backup_stops_startup_and_migrates_nothing()
    {
        await CreateOldDatabaseAsync();
        var blocker = Path.Combine(_factory.Folder, "blocker");
        await File.WriteAllTextAsync(blocker, "a file, not a folder");
        _factory.BackupFolder = Path.Combine(blocker, "backups");

        var act = () => CreateClient();

        act.Should().Throw<InvalidOperationException>().WithMessage("Pre-migration backup failed, so no migration was applied*Backup__PreMigration=false*");
        SqliteConnection.ClearAllPools();
        (await LastMigrationAsync()).Should().Be("20261119171638_InitialCreate");
    }

    private HttpClient CreateClient() => _factory.CreateClient();

    private string Touch(string name)
    {
        File.WriteAllText(Path.Combine(_factory.BackupFolder, name), "x");
        return name;
    }

    /// <summary>A database from before Phase 5's later migrations, with one email, at the factory's path.</summary>
    private async Task CreateOldDatabaseAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_factory.DatabasePath)!);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DataSetup.Configure(options, _factory.DatabasePath);
        await using (var db = new AppDbContext(options.Options))
        {
            await db.GetService<IMigrator>().MigrateAsync("20261119171638_InitialCreate");
        }

        SqliteConnection.ClearAllPools();
    }

    private async Task<string?> LastMigrationAsync()
    {
        await using var connection = new SqliteConnection($"Data Source={_factory.DatabasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1;";
        return await command.ExecuteScalarAsync() as string;
    }
}
