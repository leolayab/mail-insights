namespace MailInsights.Core.Backup;

/// <summary>Why a backup was taken.</summary>
public enum BackupKind
{
    /// <summary>Back up now, on the Runs page.</summary>
    Manual,

    /// <summary>Automatic, at startup, right before pending database migrations are applied.</summary>
    PreMigration,
}
