namespace MailInsights.Data.Entities;

/// <summary>
/// Extracted purchase values (no evidence text). Fields are nullable so an incomplete extraction can still be shown
/// in the review queue; totals only use complete, trusted, non-duplicate rows.
/// </summary>
public sealed class Purchase
{
    public int Id { get; set; }

    public required string EmailId { get; set; }

    public Email? Email { get; set; }

    public string? Merchant { get; set; }

    /// <summary>Amount in minor units (ISO 4217 exponent 2 for COP and USD).</summary>
    public long? AmountMinor { get; set; }

    /// <summary>"COP" or "USD".</summary>
    public string? Currency { get; set; }

    public DateOnly? Date { get; set; }

    public string? OrderId { get; set; }

    /// <summary>Another email already holds this (Merchant, OrderId); never counted.</summary>
    public bool IsDuplicate { get; set; }
}
