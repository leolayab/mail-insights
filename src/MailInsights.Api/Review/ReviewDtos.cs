using MailInsights.Data.Entities;

namespace MailInsights.Api.Review;

public sealed record PurchaseValues(string? Merchant, long? AmountMinor, string? Currency, DateOnly? Date, string? OrderId, bool IsDuplicate);

public sealed record StatementValues(string? Institution, string? Type, string? Period, long? AmountMinor, string? Currency);

/// <summary>
/// An email in the review queue (Pending) or the rejected view (Rejected): metadata, decision and extracted values.
/// No body and no evidence text.
/// </summary>
public sealed record ReviewItem(
    string EmailId,
    DateTimeOffset ReceivedAt,
    string FromName,
    string FromAddress,
    string Subject,
    int CategoryId,
    string Source,
    double Confidence,
    IReadOnlyList<string> ReviewReasons,
    PurchaseValues? Purchase,
    StatementValues? Statement,
    ReviewStatus ReviewStatus,
    int Version);

public sealed record ReviewPage(IReadOnlyList<ReviewItem> Items, int Page, int PageSize, int Total);

public enum ReviewAction
{
    Approve,
    Correct,
    Reject,
}

/// <summary>Corrected purchase fields; omitted fields keep their extracted value. Amount is in major units (e.g. 1250000 or 45.99).</summary>
public sealed record PurchaseCorrection(string? Merchant, decimal? Amount, string? Currency, DateOnly? Date, string? OrderId);

/// <summary>Corrected statement fields; omitted fields keep their extracted value. Amount needs a currency.</summary>
public sealed record StatementCorrection(string? Institution, string? Type, string? Period, decimal? Amount, string? Currency);

/// <summary>
/// approve: accept as extracted. correct: new category and/or corrected fields (then accepted). reject: never counted.
/// A rejected item can later be corrected (assigned the right category), which makes it count; nothing else.
/// </summary>
/// <param name="CategoryId">Correct only: an ACTIVE category id (archived categories receive no new classifications).</param>
/// <param name="Version">The item's version as the reviewer saw it; a different current version is a 409 (reload).</param>
public sealed record ReviewRequest(ReviewAction Action, int? CategoryId, PurchaseCorrection? Purchase, StatementCorrection? Statement, int? Version = null);

/// <summary>A review reason and how many items in the queue (or the rejected view) carry it.</summary>
public sealed record ReviewReasonCount(string Reason, int Count);
