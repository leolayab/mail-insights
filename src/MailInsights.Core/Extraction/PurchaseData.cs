namespace MailInsights.Core.Extraction;

/// <summary>
/// Purchase fields extracted from an email. Every field is nullable so a model can say "not in the email";
/// Merchant, Amount, Currency and Date are required by validation (a null one is a MissingField issue).
/// </summary>
public sealed record PurchaseData(
    Evidenced<string>? Merchant,
    Evidenced<decimal>? Amount,
    Evidenced<string>? Currency,
    Evidenced<DateOnly>? Date,
    Evidenced<string>? OrderId);
