namespace MailInsights.Data.Entities;

/// <summary>Extracted statement or account-alert values (no evidence text).</summary>
public sealed class Statement
{
    public int Id { get; set; }

    public required string EmailId { get; set; }

    public Email? Email { get; set; }

    public string? Institution { get; set; }

    /// <summary>"statement" or "alert".</summary>
    public string? Type { get; set; }

    /// <summary>"yyyy-MM" or "yyyy-Qn".</summary>
    public string? Period { get; set; }

    public long? AmountMinor { get; set; }

    /// <summary>Currency read deterministically from the amount's evidence; null when it does not say.</summary>
    public string? Currency { get; set; }
}
