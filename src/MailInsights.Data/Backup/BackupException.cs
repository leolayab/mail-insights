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

    public BackupException(string message, bool destinationUnavailable, Exception? innerException = null)
        : base(message, innerException)
    {
        DestinationUnavailable = destinationUnavailable;
    }

    /// <summary>The backup folder is missing, cannot be created or is not writable (the API answers 503).</summary>
    public bool DestinationUnavailable { get; }
}
