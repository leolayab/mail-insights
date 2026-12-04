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
    string IntegrityCheck)
{
    public const int CurrentFormatVersion = 1;

    /// <summary>File name of the database inside the archive.</summary>
    public const string DatabaseEntry = "mailinsights.db";

    /// <summary>File name of the manifest inside the archive.</summary>
    public const string ManifestEntry = "manifest.json";
}
