using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace MailInsights.Data.Backup;

/// <summary>What a database file contains, as far as backups care.</summary>
internal sealed record SnapshotInspection(string IntegrityCheck, string? LastMigration, IReadOnlyDictionary<string, long> RowCounts);

/// <summary>Low-level SQLite work for backups. Connections are never pooled, so files can be moved or deleted at once.</summary>
internal static class SqliteSnapshot
{
    /// <summary>Main tables counted in the manifest; older schemas may lack some of them.</summary>
    internal static readonly string[] CountedTables = ["Emails", "Runs", "MailAccounts"];

    private const string MigrationsTable = "__EFMigrationsHistory";

    /// <summary>
    /// <c>VACUUM INTO</c>: one transactionally consistent, compact file (no -wal/-shm), safe while the API reads and
    /// writes. Unlike a file copy it never captures a half-written state.
    /// </summary>
    public static async Task VacuumIntoAsync(string databasePath, string snapshotPath, CancellationToken ct)
    {
        await using var connection = Open(databasePath, SqliteOpenMode.ReadOnly);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "VACUUM INTO $target;";
        command.Parameters.AddWithValue("$target", snapshotPath);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public static async Task<SnapshotInspection> InspectAsync(string path, CancellationToken ct)
    {
        await using var connection = Open(path, SqliteOpenMode.ReadOnly);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        var integrity = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA integrity_check;";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                integrity.Add(reader.GetString(0));
            }
        }

        var tables = new HashSet<string>(StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                tables.Add(reader.GetString(0));
            }
        }

        string? lastMigration = null;
        if (tables.Contains(MigrationsTable))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT MigrationId FROM \"{MigrationsTable}\" ORDER BY MigrationId DESC LIMIT 1;";
            lastMigration = await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }

        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in CountedTables.Where(tables.Contains))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM \"{table}\";";
            counts[table] = Convert.ToInt64(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        }

        return new SnapshotInspection(string.Join("; ", integrity), lastMigration, counts);
    }

    /// <summary>
    /// Puts a file in WAL mode, as the API expects. A <c>VACUUM INTO</c> snapshot is in rollback mode, and EF opens an
    /// existing database read-only first (to check it exists), where switching to WAL is not allowed.
    /// </summary>
    public static async Task UseWalAsync(string path, CancellationToken ct)
    {
        await using var connection = Open(path, SqliteOpenMode.ReadWrite);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL;";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public static async Task<string> Sha256Async(Stream stream, CancellationToken ct) =>
        Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));

    private static SqliteConnection Open(string path, SqliteOpenMode mode) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            Mode = mode,
            Pooling = false,
            DefaultTimeout = SqliteConnectionSetup.BusyTimeoutMilliseconds / 1000,
        }.ToString());
}
