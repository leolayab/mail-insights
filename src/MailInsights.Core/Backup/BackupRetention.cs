namespace MailInsights.Core.Backup;

/// <summary>
/// Retention: keep every backup from the last N days (7 by default), delete older ones. Safety rules: the newest
/// backup is always kept, even when it is older than N days (a week without backups still leaves one); only names
/// that parse as backups are ever candidates (callers pass parsed <see cref="BackupFileInfo"/> only), so .tmp files,
/// pre-restore copies and anything else in the folder are never touched.
/// </summary>
public static class BackupRetention
{
    public const int DefaultDays = 7;

    /// <summary>The backups to delete, oldest first. Times are local to the app time zone, like the file names.</summary>
    public static IReadOnlyList<BackupFileInfo> SelectForDeletion(IEnumerable<BackupFileInfo> backups, DateTime nowLocal, int days = DefaultDays)
    {
        ArgumentNullException.ThrowIfNull(backups);
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);

        var ordered = backups.OrderBy(b => b.LocalTime).ThenBy(b => b.Sequence).ToList();
        if (ordered.Count <= 1)
        {
            return [];
        }

        var cutoff = nowLocal.AddDays(-days);
        var newest = ordered[^1];
        return ordered.Where(b => b.LocalTime < cutoff && !ReferenceEquals(b, newest)).ToList();
    }
}
