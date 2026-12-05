using MailInsights.Core.Backup;

namespace MailInsights.Api.Backups;

/// <summary>Section "Backup".</summary>
public sealed class BackupOptions
{
    public const string SectionName = "Backup";

    /// <summary>Default folder on Windows (dotnet run). In Docker the host folder is BACKUP_DIR, also C:\backups by default.</summary>
    public const string WindowsDefaultPath = @"C:\backups";

    /// <summary>Default folder elsewhere (no C: drive), next to the local database; relative to the content root.</summary>
    public const string OtherDefaultPath = "../../.local/backups";

    /// <summary>Folder the API writes backups to. Empty: <see cref="WindowsDefaultPath"/> on Windows, <see cref="OtherDefaultPath"/> otherwise. Docker: /backups.</summary>
    public string? Path { get; set; }

    /// <summary>
    /// The same folder as the user sees it on the host (Docker passes BACKUP_DIR), shown on the Runs page. Display
    /// only: the API never uses it as a path.
    /// </summary>
    public string? HostPath { get; set; }

    /// <summary>Backups from the last N days are kept; older ones are deleted after each new backup (the newest is always kept).</summary>
    public int RetentionDays { get; set; } = BackupRetention.DefaultDays;

    /// <summary>Back up automatically before pending database migrations are applied at startup.</summary>
    public bool PreMigration { get; set; } = true;

    /// <summary>The absolute folder: configured or default, relative paths resolved from <paramref name="contentRoot"/>.</summary>
    public string ResolveFolder(string contentRoot) => System.IO.Path.GetFullPath(
        string.IsNullOrWhiteSpace(Path) ? (OperatingSystem.IsWindows() ? WindowsDefaultPath : OtherDefaultPath) : Path.Trim(),
        contentRoot);
}
