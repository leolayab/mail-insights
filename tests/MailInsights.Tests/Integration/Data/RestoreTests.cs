using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using MailInsights.Core.Backup;
using MailInsights.Core.Categories;
using MailInsights.Data.Backup;
using MailInsights.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Tests.Integration.Data;

/// <summary>Restore: verified, refuses unknown migrations, keeps the replaced database aside, never half-done.</summary>
[Trait("Category", "Integration")]
public sealed class RestoreTests : IDisposable
{
    private static readonly DateTimeOffset BackedUpAt = new(2026, 12, 4, 19, 35, 12, TimeSpan.Zero);

    private static readonly DateTimeOffset RestoredAt = new(2026, 12, 6, 15, 0, 0, TimeSpan.Zero);

    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    private readonly TempDatabase _db = new();

    private string Backups => Path.Combine(_db.Folder, "backups");

    private string Keys => Path.Combine(_db.Folder, "keys");

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Round_trip_restores_the_backed_up_data_and_keeps_the_replaced_database()
    {
        await SeedAsync("a", "b", "c");
        var backup = await BackUpAsync();
        await SeedAsync("d", "e");
        (await EmailIdsAsync(_db.Path)).Should().HaveCount(5);
        SqliteConnection.ClearAllPools();

        var result = await RestoreAsync(backup.FilePath);

        (await EmailIdsAsync(_db.Path)).Should().Equal("a", "b", "c");
        result.Manifest.RowCounts["Emails"].Should().Be(3);
        result.SafetyCopyFolder.Should().EndWith("pre-restore-2026-12-06_15-00-00Z");
        (await EmailIdsAsync(Path.Combine(result.SafetyCopyFolder!, Path.GetFileName(_db.Path)))).Should().HaveCount(5, "the replaced database is kept, so the restore can be undone");
        Directory.GetFiles(_db.Folder).Select(Path.GetFileName).Should().NotContain(n => n!.Contains(".restore-", StringComparison.Ordinal));

        // What the API does at startup: EF checks the file with a read-only connection, and every connection sets WAL.
        await using var context = _db.CreateContext();
        (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        await context.Database.MigrateAsync();
        (await context.Emails.CountAsync()).Should().Be(3);
    }

    [Fact]
    public async Task Live_wal_and_shm_files_move_aside_with_the_database()
    {
        await SeedAsync("a");
        var backup = await BackUpAsync();
        SqliteConnection.ClearAllPools();
        await File.WriteAllTextAsync(_db.Path + "-wal", "stale wal");
        await File.WriteAllTextAsync(_db.Path + "-shm", "stale shm");

        var result = await RestoreAsync(backup.FilePath);

        File.Exists(_db.Path + "-wal").Should().BeFalse();
        File.Exists(_db.Path + "-shm").Should().BeFalse();
        Directory.GetFiles(result.SafetyCopyFolder!).Select(Path.GetFileName).Should().BeEquivalentTo("test.db", "test.db-wal", "test.db-shm");
        (await EmailIdsAsync(_db.Path)).Should().Equal("a");
    }

    [Fact]
    public async Task Restore_into_an_empty_volume_needs_no_safety_copy()
    {
        await SeedAsync("a", "b");
        var backup = await BackUpAsync();
        var target = Path.Combine(_db.Folder, "new-volume", "mailinsights.db");

        var result = await BackupRestorer.RestoreAsync(backup.FilePath, target, Path.Combine(Path.GetDirectoryName(target)!, "keys"), KnownMigrations(), new FixedTimeProvider(RestoredAt), CancellationToken.None);

        result.SafetyCopyFolder.Should().BeNull();
        Directory.GetFiles(Path.GetDirectoryName(target)!).Should().ContainSingle("only the database, no staging or WAL files");
        (await EmailIdsAsync(target)).Should().Equal("a", "b");
    }

    [Fact]
    public async Task Two_restores_in_the_same_second_keep_both_safety_copies()
    {
        await SeedAsync("a");
        var backup = await BackUpAsync();
        SqliteConnection.ClearAllPools();

        var first = await RestoreAsync(backup.FilePath);
        var second = await RestoreAsync(backup.FilePath);

        second.SafetyCopyFolder.Should().Be(first.SafetyCopyFolder + "-2");
    }

    [Fact]
    public async Task A_backup_from_a_newer_version_is_refused_and_nothing_changes()
    {
        await SeedAsync("a");
        var backup = await BackUpAsync();
        await SeedAsync("b");
        SqliteConnection.ClearAllPools();
        var before = await File.ReadAllBytesAsync(_db.Path);
        var olderBuild = KnownMigrations().SkipLast(1).ToList();

        var act = () => BackupRestorer.RestoreAsync(backup.FilePath, _db.Path, Keys, olderBuild, new FixedTimeProvider(RestoredAt), CancellationToken.None);

        await act.Should().ThrowAsync<RestoreException>().WithMessage("*newer than this version of MailInsights*Update MailInsights first*");
        (await File.ReadAllBytesAsync(_db.Path)).Should().Equal(before);
        Directory.GetDirectories(_db.Folder).Should().NotContain(d => Path.GetFileName(d).StartsWith(BackupRestorer.SafetyCopyPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_damaged_backup_is_refused_and_nothing_changes()
    {
        await SeedAsync("a");
        var backup = await BackUpAsync();
        using (var zip = ZipFile.Open(backup.FilePath, ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry(BackupManifest.ManifestEntry)!;
            JsonNode node;
            await using (var stream = entry.Open())
            {
                node = (await JsonNode.ParseAsync(stream))!;
            }

            node["databaseSha256"] = new string('0', 64);
            entry.Delete();
            await using var target = zip.CreateEntry(BackupManifest.ManifestEntry).Open();
            await target.WriteAsync(Encoding.UTF8.GetBytes(node.ToJsonString()));
        }

        SqliteConnection.ClearAllPools();
        var before = await File.ReadAllBytesAsync(_db.Path);

        var act = () => RestoreAsync(backup.FilePath);

        await act.Should().ThrowAsync<RestoreException>().WithMessage("The backup was not restored: *checksum*");
        (await File.ReadAllBytesAsync(_db.Path)).Should().Equal(before);
    }

    [Fact]
    public async Task Verify_checks_the_migration_too()
    {
        await SeedAsync("a");
        var backup = await BackUpAsync();

        (await BackupRestorer.VerifyAsync(backup.FilePath, KnownMigrations(), CancellationToken.None)).IsValid.Should().BeTrue();
        var older = await BackupRestorer.VerifyAsync(backup.FilePath, KnownMigrations().SkipLast(1).ToList(), CancellationToken.None);
        older.IsValid.Should().BeFalse();
        older.Manifest.Should().NotBeNull("the manifest is still shown");
    }

    private Task<RestoreResult> RestoreAsync(string archive) =>
        BackupRestorer.RestoreAsync(archive, _db.Path, Keys, KnownMigrations(), new FixedTimeProvider(RestoredAt), CancellationToken.None);

    private Task<BackupResult> BackUpAsync()
    {
        SqliteConnection.ClearAllPools();
        return new BackupWriter(new FixedTimeProvider(BackedUpAt), Bogota)
            .CreateAsync(new BackupRequest(_db.Path, Backups, BackupKind.Manual, "local-user"), CancellationToken.None);
    }

    private List<string> KnownMigrations()
    {
        using var db = _db.CreateContext();
        return db.Database.GetMigrations().ToList();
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

    private static async Task<List<string>> EmailIdsAsync(string path)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id FROM Emails ORDER BY Id;";
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }
}
