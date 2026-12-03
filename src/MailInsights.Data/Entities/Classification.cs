namespace MailInsights.Data.Entities;

public enum ReviewStatus
{
    /// <summary>Accepted by validation; never needed review.</summary>
    NotRequired,
    Pending,
    Approved,
    Corrected,
    Rejected,
}

/// <summary>The pipeline's decision for one email, plus the human review state.</summary>
public sealed class Classification
{
    public required string EmailId { get; set; }

    public Email? Email { get; set; }

    public int CategoryId { get; set; }

    public Category? Category { get; set; }

    /// <summary>The pipeline's category when a reviewer corrected it; null otherwise.</summary>
    public int? OriginalCategoryId { get; set; }

    public Category? OriginalCategory { get; set; }

    /// <summary>"Rules" or "Llm".</summary>
    public string Source { get; set; } = string.Empty;

    public double Confidence { get; set; }

    public List<string> MatchedRules { get; set; } = [];

    public List<string> ReviewReasons { get; set; } = [];

    public bool NeedsReview { get; set; }

    public ReviewStatus ReviewStatus { get; set; }

    /// <summary>UTC.</summary>
    public DateTime ClassifiedAt { get; set; }

    /// <summary>Short hash of the agents' instructions when a model was used; null for rules only.</summary>
    public string? PromptVersion { get; set; }

    /// <summary>Model or deployment names used for this email ("classifier+extractor"); null when no model ran.</summary>
    public string? ModelName { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? ReviewedAt { get; set; }

    /// <summary>
    /// Bumped on every write (pipeline or review). A concurrency token: an update based on an older version fails,
    /// and the review API refuses a decision made on values the reviewer did not see.
    /// </summary>
    public int Version { get; set; } = 1;

    /// <summary>True when this result counts in totals: accepted by validation or approved/corrected by a person.</summary>
    public static bool IsTrustedStatus(ReviewStatus status) =>
        status is ReviewStatus.NotRequired or ReviewStatus.Approved or ReviewStatus.Corrected;
}
