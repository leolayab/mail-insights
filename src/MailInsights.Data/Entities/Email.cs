namespace MailInsights.Data.Entities;

/// <summary>Email metadata only. The body is never stored.</summary>
public sealed class Email
{
    /// <summary>Unique id from the mail source.</summary>
    public required string Id { get; set; }

    /// <summary>The mailbox it came from (null only for rows saved before Phase 6b, which are the demo mailbox).</summary>
    public Guid? AccountId { get; set; }

    public string FromName { get; set; } = string.Empty;

    /// <summary>Lower-case sender address.</summary>
    public string FromAddress { get; set; } = string.Empty;

    /// <summary>Lower-case domain of <see cref="FromAddress"/>, for the sender filter.</summary>
    public string FromDomain { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    /// <summary>UTC.</summary>
    public DateTime ReceivedAt { get; set; }

    public Classification? Classification { get; set; }

    public Purchase? Purchase { get; set; }

    public Statement? Statement { get; set; }
}
