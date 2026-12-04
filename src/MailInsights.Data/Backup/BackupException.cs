namespace MailInsights.Data.Backup;

/// <summary>A backup could not be created. The message is safe to show and log (paths and counts only).</summary>
public sealed class BackupException : Exception
{
    public BackupException()
    {
    }

    public BackupException(string message)
        : base(message)
    {
    }

    public BackupException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
