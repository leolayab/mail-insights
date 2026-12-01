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
/// The data volume is mounted read-only in the mcp container. SQLite can read the WAL database there only while the
/// API is running (it keeps the -wal/-shm files). When the API is stopped the read fails and MCP refuses with
/// <see cref="MailDatabaseUnavailableException"/> ("start the API first") instead of guessing that nobody writes.
/// </para>
/// </summary>
public sealed class ReadOnlyAccountStore(string databasePath)
{
    /// <summary>SQLITE_CANTOPEN.</summary>
    private const int CantOpen = 14;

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

    /// <summary>The connection string used for every read (exposed for tests: it must be read-only).</summary>
    public string ReadOnlyConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = _path,
        Mode = SqliteOpenMode.ReadOnly,
        Pooling = false,
    }.ToString();

    /// <summary>
    /// Opens and probes the connection (opening is lazy: the WAL index is only touched by the first read). On ANY
    /// failure, cancellation included, the connection is disposed before the error leaves.
    /// </summary>
    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(ReadOnlyConnectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            var command = connection.CreateCommand();
            await using (command.ConfigureAwait(false))
            {
                command.CommandText = "SELECT count(*) FROM sqlite_master";
                await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            }

            return connection;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == CantOpen)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw new MailDatabaseUnavailableException(ex);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

/// <summary>
/// The database exists but cannot be opened read-only: in Docker, the API is not running (on the read-only mount
/// SQLite needs the API's -wal/-shm files), or the data volume is not readable.
/// </summary>
public sealed class MailDatabaseUnavailableException : Exception
{
    public const string ClientMessage =
        "The MailInsights API is not running: start it (docker compose up -d api) and try again. " +
        "The MCP server reads mailboxes only while the API is running.";

    public MailDatabaseUnavailableException()
        : base(ClientMessage)
    {
    }

    public MailDatabaseUnavailableException(Exception innerException)
        : base(ClientMessage, innerException)
    {
    }

    public MailDatabaseUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
