namespace MailInsights.Data.Entities;

/// <summary>
/// What one run did for one account. The watermark is per account: the next run continues from the last Completed
/// row of the same account, so mailboxes never mix their watermarks and one failing account never blocks another.
/// </summary>
public sealed class PipelineRunAccount
{
    public Guid Id { get; set; }

    public Guid RunId { get; set; }

    public PipelineRun? Run { get; set; }

    public Guid AccountId { get; set; }

    public MailAccount? Account { get; set; }

    /// <summary>Provider key at the time of the run.</summary>
    public required string Provider { get; set; }

    public RunStatus Status { get; set; }

    /// <summary>UTC lower bound used for this account.</summary>
    public DateTime? ProcessedFrom { get; set; }

    /// <summary>UTC ReceivedAt of the last email saved: this account's watermark.</summary>
    public DateTime? ProcessedTo { get; set; }

    public string? ProcessedToEmailId { get; set; }

    public int EmailsRead { get; set; }

    public int EmailsProcessed { get; set; }

    /// <summary>Type and message only (never email content).</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? FinishedAt { get; set; }
}
