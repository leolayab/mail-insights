namespace MailInsights.Data.Entities;

public enum RunStatus
{
    Queued,
    Running,
    Completed,
    Failed,
}

public enum RunKind
{
    /// <summary>Reads the emails received after the watermark (Run now).</summary>
    NewEmails,

    /// <summary>Sends the emails still waiting for review back through the pipeline; never moves the watermark.</summary>
    ReprocessReview,
}

/// <summary>One manual run: what it read, how it decided, what it cost. Holds no email content.</summary>
public sealed class PipelineRun
{
    public Guid Id { get; set; }

    /// <summary>UTC; set when the run is requested.</summary>
    public DateTime StartedAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? FinishedAt { get; set; }

    public RunStatus Status { get; set; }

    public RunKind Kind { get; set; } = RunKind.NewEmails;

    /// <summary>UTC lower bound used for this run (the previous watermark or Runs:InitialSince); null means "from the start".</summary>
    public DateTime? ProcessedFrom { get; set; }

    /// <summary>UTC ReceivedAt of the last email this run saved: the watermark for the next run.</summary>
    public DateTime? ProcessedTo { get; set; }

    /// <summary>Id of the last email saved, so emails that share <see cref="ProcessedTo"/> are never skipped.</summary>
    public string? ProcessedToEmailId { get; set; }

    public int EmailsRead { get; set; }

    public int EmailsProcessed { get; set; }

    public int ByRules { get; set; }

    public int ByLlm { get; set; }

    public int InReview { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public decimal? EstimatedCost { get; set; }

    public string? ErrorMessage { get; set; }
}
