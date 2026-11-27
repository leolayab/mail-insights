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

/// <summary>Who or what asked for a run.</summary>
public enum TriggerSource
{
    /// <summary>The dashboard (it sends X-MailInsights-Client: dashboard).</summary>
    Dashboard,

    /// <summary>Any other caller of the API.</summary>
    Api,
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

    /// <summary>UTC lower bound used for this run (earliest of its accounts'); null means "from the start". Per-account values are in <see cref="Accounts"/>.</summary>
    public DateTime? ProcessedFrom { get; set; }

    /// <summary>UTC ReceivedAt of the latest email this run saved (any account). Watermarks are per account, in <see cref="Accounts"/>.</summary>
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

    /// <summary>W3C trace id (32 hex chars) of the run's pipeline.run span; search it in the Aspire dashboard.</summary>
    public string? TraceId { get; set; }

    /// <summary>Null for runs saved before Phase 6a.</summary>
    public TriggerSource? TriggerSource { get; set; }

    /// <summary>
    /// Pseudonymous id of who started the run (App:LocalUserName until authentication exists), never an email
    /// address. Null for runs saved before Phase 6a.
    /// </summary>
    public string? TriggeredBy { get; set; }

    /// <summary>One row per account the run read (NewEmails runs).</summary>
    public List<PipelineRunAccount> Accounts { get; set; } = [];
}
