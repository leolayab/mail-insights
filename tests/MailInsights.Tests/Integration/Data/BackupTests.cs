using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Core.Backup;
using MailInsights.Data;
using MailInsights.Data.Backup;
using MailInsights.Data.Entities;
using MailInsights.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MailInsights.Tests.Integration.Data;

/// <summary>Backups: consistent snapshot, dated name, manifest, verification, and nothing left behind on failure.</summary>
[Trait("Category", "Integration")]
public sealed class BackupTests : IDisposable
{
    // 2026-12-04 14:35:12 in Bogota (UTC-5).
    private static readonly DateTimeOffset ExecutedAt = new(2026, 12, 4, 19, 35, 12, TimeSpan.Zero);

    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    private readonly TempDatabase _db = new();

    private string Destination => Path.Combine(_db.Folder, "backups");

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Backup_is_named_after_the_execution_time_and_verifies()
    {
        await SeedAsync(emails: 3, accounts: 1);

        var result = await CreateAsync();

        result.FileName.Should().Be("mailinsights-backup-2026-12-04_14-35-12.zip");
        File.Exists(result.FilePath).Should().BeTrue();
        result.SizeBytes.Should().Be(new FileInfo(result.FilePath).Length);
        Directory.GetFiles(Destination).Select(Path.GetFileName).Should().Equal(result.FileName);

        var verification = await BackupVerifier.VerifyAsync(result.FilePath, CancellationToken.None);
        verification.IsValid.Should().BeTrue(string.Join(" ", verification.Errors));
    }

    [Fact]
    public async Task Manifest_records_the_snapshot_without_content()
    {
        await SeedAsync(emails: 3, accounts: 1);

        var result = await CreateAsync(kind: BackupKind.Manual, appCommit: "abc123");

        var manifest = result.Manifest;
        manifest.FormatVersion.Should().Be(BackupManifest.CurrentFormatVersion);
        manifest.CreatedAtUtc.Should().Be(ExecutedAt);
        manifest.CreatedAtLocal.Should().Be(ExecutedAt);
        manifest.CreatedAtLocal.Offset.Should().Be(TimeSpan.FromHours(-5));
        manifest.TimeZone.Should().Be(Bogota.Id);
        manifest.Kind.Should().Be(BackupKind.Manual);
        manifest.TriggeredBy.Should().Be("local-user");
        manifest.AppCommit.Should().Be("abc123");
        manifest.LastMigration.Should().Be(LatestMigration());
        manifest.IntegrityCheck.Should().Be("ok");
        manifest.DatabaseSha256.Should().MatchRegex("^[0-9a-f]{64}$");
        manifest.RowCounts.Should().BeEquivalentTo(new Dictionary<string, long> { ["Emails"] = 3, ["Runs"] = 0, ["MailAccounts"] = 2 }, "the demo mailbox row plus one Gmail account");

        using var zip = ZipFile.OpenRead(result.FilePath);
        zip.Entries.Select(e => e.FullName).Should().BeEquivalentTo(BackupManifest.DatabaseEntry, BackupManifest.ManifestEntry);
        var json = await ReadEntryAsync(zip, BackupManifest.ManifestEntry);
        json.Should().Contain("\"kind\": \"Manual\"");
        json.Should().NotContain("@").And.NotContain("Subject ");
    }

    [Fact]
    public async Task Archive_holds_the_data_and_the_keys_but_no_wal_files()
    {
        await SeedAsync(emails: 2, accounts: 0);
        Directory.CreateDirectory(Path.Combine(_db.Folder, "keys"));
        await File.WriteAllTextAsync(Path.Combine(_db.Folder, "keys", "key-1.xml"), "<key/>");
        await File.WriteAllTextAsync(Path.Combine(_db.Folder, "keys", "notes.txt"), "not a key");

        var result = await CreateAsync();

        var extracted = await ExtractDatabaseAsync(result.FilePath);
        await using var connection = new SqliteConnection($"Data Source={extracted};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT group_concat(Id, ',') FROM (SELECT Id FROM Emails ORDER BY Id);";
        (await command.ExecuteScalarAsync()).Should().Be("e0,e1");
        command.CommandText = "PRAGMA journal_mode;";
        (await command.ExecuteScalarAsync()).Should().Be("delete", "VACUUM INTO writes one self-contained file");

        using var zip = ZipFile.OpenRead(result.FilePath);
        zip.Entries.Select(e => e.FullName).Should().BeEquivalentTo(BackupManifest.DatabaseEntry, BackupManifest.ManifestEntry, "keys/key-1.xml");
        result.Manifest.Keys.Should().ContainSingle().Which.Name.Should().Be("key-1.xml");
        (await BackupVerifier.VerifyAsync(result.FilePath, CancellationToken.None)).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task Snapshot_during_an_open_write_transaction_holds_only_committed_rows()
    {
        await SeedAsync(emails: 2, accounts: 0);

        await using var writer = _db.CreateContext();
        await using var transaction = await writer.Database.BeginTransactionAsync();
        SeedData.Email(writer, "uncommitted", DemoCategories.OtherId, ExecutedAt);
        await writer.SaveChangesAsync();

        var result = await CreateAsync();
        await transaction.RollbackAsync();

        result.Manifest.RowCounts["Emails"].Should().Be(2);
        result.Manifest.IntegrityCheck.Should().Be("ok");
        (await BackupVerifier.VerifyAsync(result.FilePath, CancellationToken.None)).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task Second_backup_in_the_same_second_gets_a_suffix_and_never_overwrites()
    {
        await SeedAsync(emails: 1, accounts: 0);

        var first = await CreateAsync();
        var second = await CreateAsync();
        var third = await CreateAsync();

        first.FileName.Should().Be("mailinsights-backup-2026-12-04_14-35-12.zip");
        second.FileName.Should().Be("mailinsights-backup-2026-12-04_14-35-12-2.zip");
        third.FileName.Should().Be("mailinsights-backup-2026-12-04_14-35-12-3.zip");
        Directory.GetFiles(Destination).Should().HaveCount(3);
    }

    [Fact]
    public async Task Leftover_temp_file_is_skipped_not_overwritten()
    {
        await SeedAsync(emails: 1, accounts: 0);
        Directory.CreateDirectory(Destination);
        var leftover = Path.Combine(Destination, "mailinsights-backup-2026-12-04_14-35-12.zip.tmp");
        await File.WriteAllTextAsync(leftover, "in progress");

        var result = await CreateAsync();

        result.FileName.Should().Be("mailinsights-backup-2026-12-04_14-35-12-2.zip");
        (await File.ReadAllTextAsync(leftover)).Should().Be("in progress");
    }

    [Fact]
    public async Task Pre_migration_backup_of_an_older_schema()
    {
        // A database from before Phase 6b: no MailAccounts table yet.
        var old = Path.Combine(_db.Folder, "old.db");
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        DataSetup.Configure(builder, old);
        await using (var context = new AppDbContext(builder.Options))
        {
            await context.GetService<IMigrator>().MigrateAsync("20261119171638_InitialCreate");
        }

        SqliteConnection.ClearAllPools();

        var result = await new BackupWriter(new FixedTimeProvider(ExecutedAt), Bogota)
            .CreateAsync(new BackupRequest(old, Destination, BackupKind.PreMigration, "local-user"), CancellationToken.None);

        result.FileName.Should().Be("mailinsights-backup-2026-12-04_14-35-12-premigration.zip");
        result.Manifest.LastMigration.Should().Be("20261119171638_InitialCreate");
        result.Manifest.RowCounts.Keys.Should().BeEquivalentTo("Emails", "Runs");
        (await BackupVerifier.VerifyAsync(result.FilePath, CancellationToken.None)).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task Missing_database_fails_and_writes_nothing()
    {
        var act = () => new BackupWriter(new FixedTimeProvider(ExecutedAt), Bogota).CreateAsync(
            new BackupRequest(Path.Combine(_db.Folder, "missing.db"), Destination, BackupKind.Manual, "local-user"), CancellationToken.None);

        await act.Should().ThrowAsync<BackupException>().WithMessage("Database not found*");
        Directory.Exists(Destination).Should().BeFalse();
    }

    [Fact]
    public async Task A_file_that_is_not_a_mailinsights_database_fails_and_leaves_nothing_behind()
    {
        var other = Path.Combine(_db.Folder, "other.db");
        await using (var connection = new SqliteConnection($"Data Source={other};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE Notes (Id INTEGER PRIMARY KEY);";
            await command.ExecuteNonQueryAsync();
        }

        var act = () => new BackupWriter(new FixedTimeProvider(ExecutedAt), Bogota).CreateAsync(
            new BackupRequest(other, Destination, BackupKind.Manual, "local-user"), CancellationToken.None);

        await act.Should().ThrowAsync<BackupException>().WithMessage("*not a MailInsights database*");
        Directory.GetFileSystemEntries(Destination).Should().BeEmpty();
    }

    [Fact]
    public async Task Destination_that_cannot_be_created_fails_with_a_clear_message()
    {
        await SeedAsync(emails: 1, accounts: 0);
        var blocker = Path.Combine(_db.Folder, "blocker");
        await File.WriteAllTextAsync(blocker, "a file, not a folder");

        var act = () => new BackupWriter(new FixedTimeProvider(ExecutedAt), Bogota).CreateAsync(
            new BackupRequest(_db.Path, Path.Combine(blocker, "backups"), BackupKind.Manual, "local-user"), CancellationToken.None);

        await act.Should().ThrowAsync<BackupException>().WithMessage("Backup folder * cannot be created or is not writable.");
    }

    [Fact]
    public async Task Modified_database_fails_the_checksum()
    {
        await SeedAsync(emails: 2, accounts: 0);
        var result = await CreateAsync();

        using (var zip = ZipFile.Open(result.FilePath, ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry(BackupManifest.DatabaseEntry)!;
            byte[] bytes;
            await using (var stream = entry.Open())
            using (var buffer = new MemoryStream())
            {
                await stream.CopyToAsync(buffer);
                bytes = buffer.ToArray();
            }

            bytes[^1] ^= 0xFF;
            entry.Delete();
            await using var target = zip.CreateEntry(BackupManifest.DatabaseEntry).Open();
            await target.WriteAsync(bytes);
        }

        var verification = await BackupVerifier.VerifyAsync(result.FilePath, CancellationToken.None);

        verification.IsValid.Should().BeFalse();
        verification.Errors.Should().ContainSingle().Which.Should().Contain("checksum");
    }

    [Fact]
    public async Task Row_counts_that_differ_from_the_manifest_are_reported()
    {
        await SeedAsync(emails: 2, accounts: 0);
        var result = await CreateAsync();
        await EditManifestAsync(result.FilePath, m => m["rowCounts"]!["Emails"] = 5);

        var verification = await BackupVerifier.VerifyAsync(result.FilePath, CancellationToken.None);

        verification.IsValid.Should().BeFalse();
        verification.Errors.Should().ContainSingle().Which.Should().Be("Row count for Emails is 2, the manifest says 5.");
    }

    [Fact]
    public async Task Newer_backup_format_is_refused()
    {
        await SeedAsync(emails: 1, accounts: 0);
        var result = await CreateAsync();
        await EditManifestAsync(result.FilePath, m => m["formatVersion"] = BackupManifest.CurrentFormatVersion + 1);

        var verification = await BackupVerifier.VerifyAsync(result.FilePath, CancellationToken.None);

        verification.IsValid.Should().BeFalse();
        verification.Errors.Should().ContainSingle().Which.Should().Contain("not supported");
    }

    [Fact]
    public async Task Missing_or_broken_manifest_is_refused()
    {
        await SeedAsync(emails: 1, accounts: 0);
        var result = await CreateAsync();
        using (var zip = ZipFile.Open(result.FilePath, ZipArchiveMode.Update))
        {
            zip.GetEntry(BackupManifest.ManifestEntry)!.Delete();
        }

        (await BackupVerifier.VerifyAsync(result.FilePath, CancellationToken.None)).Errors.Should().ContainSingle()
            .Which.Should().Contain("has no manifest.json");

        using (var zip = ZipFile.Open(result.FilePath, ZipArchiveMode.Update))
        {
            await using var stream = zip.CreateEntry(BackupManifest.ManifestEntry).Open();
            await stream.WriteAsync(Encoding.UTF8.GetBytes("{ not json"));
        }

        (await BackupVerifier.VerifyAsync(result.FilePath, CancellationToken.None)).Errors.Should().ContainSingle()
            .Which.Should().Contain("not a valid backup manifest");
    }

    [Fact]
    public async Task Files_that_are_not_backups_are_refused()
    {
        var notZip = Path.Combine(_db.Folder, "fake.zip");
        await File.WriteAllTextAsync(notZip, "hello");

        (await BackupVerifier.VerifyAsync(notZip, CancellationToken.None)).Errors.Should().ContainSingle()
            .Which.Should().Contain("not a readable zip");
        (await BackupVerifier.VerifyAsync(Path.Combine(_db.Folder, "missing.zip"), CancellationToken.None)).Errors.Should().ContainSingle()
            .Which.Should().StartWith("Backup file not found");
    }

    private Task<BackupResult> CreateAsync(BackupKind kind = BackupKind.Manual, string? appCommit = null)
    {
        SqliteConnection.ClearAllPools();
        return new BackupWriter(new FixedTimeProvider(ExecutedAt), Bogota)
            .CreateAsync(new BackupRequest(_db.Path, Destination, kind, "local-user", appCommit, Path.Combine(_db.Folder, "keys")), CancellationToken.None);
    }

    private async Task SeedAsync(int emails, int accounts)
    {
        await using var db = _db.CreateContext();
        for (var i = 0; i < emails; i++)
        {
            SeedData.Email(db, $"e{i}", DemoCategories.OtherId, ExecutedAt.AddDays(-i));
        }

        for (var i = 0; i < accounts; i++)
        {
            db.MailAccounts.Add(new MailAccount { Id = Guid.NewGuid(), Provider = "gmail", DisplayName = "u***@gmail.example", EncryptedAddress = "encrypted", EncryptedRefreshToken = "encrypted", CreatedAt = ExecutedAt.UtcDateTime });
        }

        await db.SaveChangesAsync();
    }

    private string LatestMigration()
    {
        using var db = _db.CreateContext();
        return db.Database.GetMigrations().Last();
    }

    private async Task<string> ExtractDatabaseAsync(string archive)
    {
        var target = Path.Combine(_db.Folder, "extracted-" + Guid.NewGuid().ToString("N") + ".db");
        using var zip = ZipFile.OpenRead(archive);
        zip.GetEntry(BackupManifest.DatabaseEntry)!.ExtractToFile(target);
        return target;
    }

    private static async Task<string> ReadEntryAsync(ZipArchive zip, string name)
    {
        await using var stream = zip.GetEntry(name)!.Open();
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    private static async Task EditManifestAsync(string archive, Action<JsonNode> edit)
    {
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        var entry = zip.GetEntry(BackupManifest.ManifestEntry)!;
        var node = JsonNode.Parse(await ReadEntryAsync(zip, BackupManifest.ManifestEntry))!;
        edit(node);
        entry.Delete();
        await using var stream = zip.CreateEntry(BackupManifest.ManifestEntry).Open();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(node.ToJsonString()));
    }
}
