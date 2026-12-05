namespace MailInsights.Core.Backup;

/// <summary>
/// <c>manifest.json</c> inside every backup. Facts about the snapshot only: no email content, no addresses.
/// </summary>
/// <param name="FormatVersion">Backup format; a build refuses backups with a newer format.</param>
/// <param name="CreatedAtUtc">The moment the backup was executed.</param>
/// <param name="CreatedAtLocal">The same moment in <paramref name="TimeZone"/> (the time in the file name).</param>
/// <param name="TimeZone">App time zone id (<c>App:TimeZone</c>).</param>
/// <param name="Kind">Manual or pre-migration.</param>
/// <param name="TriggeredBy">Pseudonymous local user id (<c>App:LocalUserName</c>), never an email address.</param>
/// <param name="AppCommit">Git commit of the build that made the backup, when known.</param>
/// <param name="LastMigration">Last EF migration applied to the snapshot; null for a database with none.</param>
/// <param name="DatabaseSha256">SHA-256 (lowercase hex) of <c>mailinsights.db</c> in the archive.</param>
/// <param name="DatabaseBytes">Size of <c>mailinsights.db</c>.</param>
/// <param name="RowCounts">Rows per main table present in the snapshot (older schemas may lack some tables).</param>
/// <param name="IntegrityCheck">Result of <c>PRAGMA integrity_check</c> on the snapshot (<c>ok</c>).</param>
/// <param name="TokensRemoved">
/// True when every mailbox token was removed from the snapshot (format 2 and later): restored mailboxes are
/// disconnected and are reconnected in Settings. Format 1 backups may still hold encrypted tokens.
/// </param>
/// <param name="Keys">
/// Data Protection key files in <c>keys/</c> (format 2 and later), so the encrypted mailbox addresses can be read after
/// a restore and a reconnect updates the same account. Null in format 1 backups (no keys).
/// </param>
public sealed record BackupManifest(
    int FormatVersion,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset CreatedAtLocal,
    string TimeZone,
    BackupKind Kind,
    string TriggeredBy,
    string? AppCommit,
    string? LastMigration,
    string DatabaseSha256,
    long DatabaseBytes,
    IReadOnlyDictionary<string, long> RowCounts,
    string IntegrityCheck,
    bool TokensRemoved = false,
    IReadOnlyList<BackupKeyFile>? Keys = null)
{
    /// <summary>2: tokens removed and keys included. 1 (Phase 7a-7c): database only, tokens may be present.</summary>
    public const int CurrentFormatVersion = 2;

    /// <summary>Folder of the key files inside the archive.</summary>
    public const string KeysFolder = "keys/";

    /// <summary>File name of the database inside the archive.</summary>
    public const string DatabaseEntry = "mailinsights.db";

    /// <summary>File name of the manifest inside the archive.</summary>
    public const string ManifestEntry = "manifest.json";
}

/// <summary>One Data Protection key file in a backup: its file name (no folders) and SHA-256 (lowercase hex).</summary>
public sealed record BackupKeyFile(string Name, string Sha256)
{
    /// <summary>A plain file name like <c>key-0f3c….xml</c>: no folders, no "..", so it can never escape the keys folder.</summary>
    public static bool IsSafeName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= 128
        && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
        && name.IndexOfAny(['/', '\\', ':']) < 0
        && !name.Contains("..", StringComparison.Ordinal)
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
