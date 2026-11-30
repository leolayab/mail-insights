using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Mcp;

/// <summary>
/// Reads the MailAccounts rows of the API's database, read-only, fresh on every call (so a reconnect or a disable in
/// Settings is seen at once). The connection is opened with Mode=ReadOnly: any write fails inside SQLite itself. No
/// migrations, no PRAGMAs (journal_mode=WAL would be a write).
/// <para>
/// The data volume is mounted read-only in the mcp container. SQLite can read a WAL database there only while the API
/// keeps the -wal/-shm files (it is running). When the API is stopped those files are gone and nobody writes, so the
/// file is opened as immutable instead.
/// </para>
/// </summary>
public sealed class ReadOnlyAccountStore(string databasePath)
{
    private readonly string _path = Path.GetFullPath(databasePath);

    public string DatabasePath => _path;

    public async Task<IReadOnlyList<MailAccount>> ListAsync(CancellationToken ct)
    {
        if (!File.Exists(_path))
        {
            throw new FileNotFoundException("The MailInsights database was not found; start the API once and connect a mailbox from Settings.");
        }

        var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            var db = new AppDbContext(options);
            await using (db.ConfigureAwait(false))
            {
                return await db.MailAccounts.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The connection string used for normal reads (exposed for tests: it must be read-only).</summary>
    public string ReadOnlyConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = _path,
        Mode = SqliteOpenMode.ReadOnly,
        Pooling = false,
    }.ToString();

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(ReadOnlyConnectionString);
        try
        {
            // Opening is lazy: the WAL index is only touched by the first read, so probe with one.
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await ProbeAsync(connection, ct).ConfigureAwait(false);
            return connection;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 14 && !File.Exists(_path + "-wal"))
        {
            // SQLITE_CANTOPEN on a read-only mount with no -wal file: the API is not running, so nothing can change
            // under us. Read the file as immutable (still read-only).
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        var immutable = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = new Uri(_path).AbsoluteUri + "?immutable=1",
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        await immutable.OpenAsync(ct).ConfigureAwait(false);
        return immutable;
    }

    private static async Task ProbeAsync(SqliteConnection connection, CancellationToken ct)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = "SELECT count(*) FROM sqlite_master";
            await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        }
    }
}
