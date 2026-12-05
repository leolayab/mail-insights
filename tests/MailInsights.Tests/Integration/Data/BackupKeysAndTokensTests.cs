using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using MailInsights.Core.Backup;
using MailInsights.Core.Categories;
using MailInsights.Data.Backup;
using MailInsights.Data.Entities;
using MailInsights.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Tests.Integration.Data;

/// <summary>
/// Backups never hold a mailbox connection (refresh token) but do hold the Data Protection keys, so a restored
/// encrypted address stays readable and a reconnect finds the same account. Restore adds missing keys only.
/// </summary>
[Trait("Category", "Integration")]
public sealed class BackupKeysAndTokensTests : IDisposable
{
    private const string Token = "protected-refresh-token-7f3a9c";
    private const string Address = "protected-address-51be02";

    private static readonly DateTimeOffset BackedUpAt = new(2026, 12, 4, 19, 35, 12, TimeSpan.Zero);
    private static readonly DateTimeOffset RestoredAt = new(2026, 12, 6, 15, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    private readonly TempDatabase _db = new();
    private readonly Guid _accountId = Guid.NewGuid();

    private string Backups => Path.Combine(_db.Folder, "backups");

    private string Keys => Path.Combine(_db.Folder, "keys");

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Backup_drops_the_connection_keeps_the_address_and_leaves_the_live_database_alone()
    {
        await SeedConnectedAccountAsync();

        var result = await BackUpAsync();

        result.Manifest.TokensRemoved.Should().BeTrue();
        var extracted = await ExtractAsync(result.FilePath, BackupManifest.DatabaseEntry);
        (await File.ReadAllBytesAsync(extracted)).AsSpan().IndexOf(Encoding.UTF8.GetBytes(Token)).Should().Be(-1, "no trace of the token, not even in free pages");
        var row = await ReadAccountAsync(extracted);
        row.Token.Should().BeNull();
        row.Scopes.Should().BeNull();
        row.ConnectedAt.Should().BeNull();
        row.Enabled.Should().BeFalse();
        row.Address.Should().Be(Address, "the address is kept, so a reconnect finds the same account");

        await using var live = _db.CreateContext();
        var account = await live.MailAccounts.SingleAsync(a => a.Id == _accountId);
        account.EncryptedRefreshToken.Should().Be(Token, "the live database is never changed");
        account.Enabled.Should().BeTrue();
    }

    [Fact]
    public async Task Verification_catches_a_changed_missing_or_extra_key()
    {
        await WriteKeyAsync("key-1.xml", "<key id='1'/>");
        var backup = await BackUpAsync();
        (await BackupVerifier.VerifyAsync(backup.FilePath, CancellationToken.None)).IsValid.Should().BeTrue();

        var changed = Copy(backup.FilePath, "changed");
        await ReplaceEntryAsync(changed, "keys/key-1.xml", "<key id='evil'/>");
        (await ErrorsAsync(changed)).Should().Contain(e => e.Contains("key-1.xml", StringComparison.Ordinal));

        var missing = Copy(backup.FilePath, "missing");
        DeleteEntry(missing, "keys/key-1.xml");
        (await ErrorsAsync(missing)).Should().Contain(e => e.Contains("key-1.xml", StringComparison.Ordinal));

        var extra = Copy(backup.FilePath, "extra");
        await ReplaceEntryAsync(extra, "keys/key-2.xml", "<key id='2'/>");
        (await ErrorsAsync(extra)).Should().NotBeEmpty();

        var unsafeName = Copy(backup.FilePath, "unsafe");
        await EditManifestAsync(unsafeName, m => m["keys"]![0]!["name"] = "../key-1.xml");
        (await ErrorsAsync(unsafeName)).Should().NotBeEmpty();
    }

    [Fact]
    public async Task A_null_key_entry_is_reported_not_a_crash()
    {
        await WriteKeyAsync("key-1.xml", "<key id='1'/>");
        var backup = await BackUpAsync();
        await EditManifestAsync(backup.FilePath, m => m["keys"]![0] = null);

        (await ErrorsAsync(backup.FilePath)).Should().Contain("The manifest lists an invalid key file.");
    }

    [Fact]
    public async Task An_unwritable_key_folder_stops_the_restore_before_the_database_changes()
    {
        await WriteKeyAsync("key-1.xml", "<key id='1'/>");
        await SeedConnectedAccountAsync();
        var backup = await BackUpAsync();
        SqliteConnection.ClearAllPools();
        var before = await File.ReadAllBytesAsync(_db.Path);
        var blocked = Path.Combine(_db.Folder, "not-a-folder");
        await File.WriteAllTextAsync(blocked, "a file where the key folder should be");

        var act = () => BackupRestorer.RestoreAsync(backup.FilePath, _db.Path, blocked, KnownMigrations(), new FixedTimeProvider(RestoredAt), CancellationToken.None);

        await act.Should().ThrowAsync<RestoreException>().WithMessage("*key folder*nothing was changed*");
        (await File.ReadAllBytesAsync(_db.Path)).Should().Equal(before);
        Directory.GetDirectories(_db.Folder).Should().NotContain(d => Path.GetFileName(d).StartsWith(BackupRestorer.SafetyCopyPrefix, StringComparison.Ordinal));
        Directory.GetFiles(_db.Folder).Should().NotContain(f => f.Contains(".restore-", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("key-1.xml", true)]
    [InlineData("key-2a4f_B.xml", true)]
    [InlineData("../key.xml", false)]
    [InlineData("sub/key.xml", false)]
    [InlineData("sub\\key.xml", false)]
    [InlineData("C:key.xml", false)]
    [InlineData("key.txt", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_plain_xml_file_names_are_accepted_as_keys(string? name, bool safe) =>
        BackupKeyFile.IsSafeName(name).Should().Be(safe);

    [Fact]
    public async Task Restore_adds_missing_keys_and_never_replaces_or_deletes_existing_ones()
    {
        await WriteKeyAsync("key-1.xml", "<key id='1'/>");
        await WriteKeyAsync("key-2.xml", "<key id='2'/>");
        var backup = await BackUpAsync();
        File.Delete(Path.Combine(Keys, "key-1.xml"));
        await WriteKeyAsync("key-2.xml", "<key id='2' changed='yes'/>");
        await WriteKeyAsync("key-3.xml", "<key id='3'/>");
        SqliteConnection.ClearAllPools();

        var result = await RestoreAsync(backup.FilePath);

        result.BackupHadKeys.Should().BeTrue();
        result.KeysAdded.Should().Be(1);
        (await File.ReadAllTextAsync(Path.Combine(Keys, "key-1.xml"))).Should().Be("<key id='1'/>");
        (await File.ReadAllTextAsync(Path.Combine(Keys, "key-2.xml"))).Should().Be("<key id='2' changed='yes'/>", "an existing key is never overwritten");
        File.Exists(Path.Combine(Keys, "key-3.xml")).Should().BeTrue("restore never deletes a key");
        Directory.GetFiles(Keys).Should().HaveCount(3, "no temp files left behind");
    }

    [Fact]
    public async Task Restore_into_a_new_volume_creates_the_key_folder()
    {
        await WriteKeyAsync("key-1.xml", "<key id='1'/>");
        var backup = await BackUpAsync();
        var target = Path.Combine(_db.Folder, "new-volume", "mailinsights.db");
        var keys = Path.Combine(_db.Folder, "new-volume", "keys");

        var result = await BackupRestorer.RestoreAsync(backup.FilePath, target, keys, KnownMigrations(), new FixedTimeProvider(RestoredAt), CancellationToken.None);

        result.KeysAdded.Should().Be(1);
        (await File.ReadAllTextAsync(Path.Combine(keys, "key-1.xml"))).Should().Be("<key id='1'/>");
    }

    [Fact]
    public async Task An_older_backup_with_a_token_and_no_keys_restores_with_the_mailbox_disconnected()
    {
        await SeedConnectedAccountAsync();
        var backup = await FormatOneBackupAsync();
        (await BackupVerifier.VerifyAsync(backup, CancellationToken.None)).IsValid.Should().BeTrue("format 1 backups still verify");
        SqliteConnection.ClearAllPools();

        var result = await RestoreAsync(backup);

        result.TokensRemoved.Should().Be(1);
        result.BackupHadKeys.Should().BeFalse();
        result.KeysAdded.Should().Be(0);
        var row = await ReadAccountAsync(_db.Path);
        row.Token.Should().BeNull();
        row.Enabled.Should().BeFalse();
        row.Address.Should().Be(Address);
        (await File.ReadAllBytesAsync(_db.Path)).AsSpan().IndexOf(Encoding.UTF8.GetBytes(Token)).Should().Be(-1);
    }

    private async Task SeedConnectedAccountAsync()
    {
        await using var db = _db.CreateContext();
        SeedData.Email(db, "a", DemoCategories.OtherId, BackedUpAt);
        db.MailAccounts.Add(new MailAccount
        {
            Id = _accountId,
            Provider = "gmail",
            DisplayName = "u***@gmail.example",
            EncryptedAddress = Address,
            EncryptedRefreshToken = Token,
            Scopes = "gmail.readonly",
            CreatedAt = BackedUpAt.UtcDateTime,
            ConnectedAt = BackedUpAt.UtcDateTime,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>What a backup looked like before keys were included: the db as is (token included), format 1.</summary>
    private async Task<string> FormatOneBackupAsync()
    {
        var current = await BackUpAsync();
        var snapshot = Path.Combine(_db.Folder, "format1-" + Guid.NewGuid().ToString("N") + ".db");
        SqliteConnection.ClearAllPools();
        await using (var connection = new SqliteConnection($"Data Source={_db.Path};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "VACUUM INTO $target;";
            command.Parameters.AddWithValue("$target", snapshot);
            await command.ExecuteNonQueryAsync();
        }

        var bytes = await File.ReadAllBytesAsync(snapshot);
        var archive = Copy(current.FilePath, "format1");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        {
            zip.GetEntry(BackupManifest.DatabaseEntry)!.Delete();
            await using var stream = zip.CreateEntry(BackupManifest.DatabaseEntry).Open();
            await stream.WriteAsync(bytes);
        }

        await EditManifestAsync(archive, m =>
        {
            var o = m.AsObject();
            o["formatVersion"] = 1;
            o["databaseSha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes));
            o["databaseBytes"] = bytes.LongLength;
            o.Remove("tokensRemoved");
            o.Remove("keys");
        });
        return archive;
    }

    private Task<BackupResult> BackUpAsync()
    {
        SqliteConnection.ClearAllPools();
        return new BackupWriter(new FixedTimeProvider(BackedUpAt), Bogota)
            .CreateAsync(new BackupRequest(_db.Path, Backups, BackupKind.Manual, "local-user", KeysFolder: Keys), CancellationToken.None);
    }

    private Task<RestoreResult> RestoreAsync(string archive) =>
        BackupRestorer.RestoreAsync(archive, _db.Path, Keys, KnownMigrations(), new FixedTimeProvider(RestoredAt), CancellationToken.None);

    private List<string> KnownMigrations()
    {
        using var db = _db.CreateContext();
        return db.Database.GetMigrations().ToList();
    }

    private async Task WriteKeyAsync(string name, string content)
    {
        Directory.CreateDirectory(Keys);
        await File.WriteAllTextAsync(Path.Combine(Keys, name), content);
    }

    private string Copy(string archive, string label)
    {
        var copy = Path.Combine(_db.Folder, $"{label}-{Guid.NewGuid():N}.zip");
        File.Copy(archive, copy);
        return copy;
    }

    private static async Task<IReadOnlyList<string>> ErrorsAsync(string archive)
    {
        var verification = await BackupVerifier.VerifyAsync(archive, CancellationToken.None);
        verification.IsValid.Should().Be(verification.Errors.Count == 0);
        return verification.Errors;
    }

    private static async Task ReplaceEntryAsync(string archive, string name, string content)
    {
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        zip.GetEntry(name)?.Delete();
        await using var stream = zip.CreateEntry(name).Open();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(content));
    }

    private static void DeleteEntry(string archive, string name)
    {
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        zip.GetEntry(name)!.Delete();
    }

    private static async Task EditManifestAsync(string archive, Action<JsonNode> edit)
    {
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        var entry = zip.GetEntry(BackupManifest.ManifestEntry)!;
        JsonNode node;
        await using (var read = entry.Open())
        {
            node = (await JsonNode.ParseAsync(read))!;
        }

        edit(node);
        entry.Delete();
        await using var stream = zip.CreateEntry(BackupManifest.ManifestEntry).Open();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(node.ToJsonString()));
    }

    private async Task<string> ExtractAsync(string archive, string entry)
    {
        var target = Path.Combine(_db.Folder, "extracted-" + Guid.NewGuid().ToString("N"));
        using var zip = ZipFile.OpenRead(archive);
        zip.GetEntry(entry)!.ExtractToFile(target);
        return target;
    }

    private async Task<(string? Token, string? Scopes, string? ConnectedAt, bool Enabled, string? Address)> ReadAccountAsync(string path)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EncryptedRefreshToken, Scopes, ConnectedAt, Enabled, EncryptedAddress FROM MailAccounts WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", _accountId.ToString().ToUpperInvariant());
        await using var reader = await command.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("the account row is in the backup");
        string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        return (Text(0), Text(1), Text(2), reader.GetInt64(3) != 0, Text(4));
    }
}
