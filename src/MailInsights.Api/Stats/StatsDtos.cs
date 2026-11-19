using MailInsights.Core;
using MailInsights.Data.Entities;

namespace MailInsights.Api.Stats;

/// <summary>
/// Category counts and currency totals use trusted data only (accepted by validation, or approved/corrected in review).
/// The rules/LLM split and the review share are over every classified email in the filter.
/// </summary>
public sealed record SummaryDto(
    int TotalEmails,
    int TrustedEmails,
    int InReview,
    int Rejected,
    double ByRulesPercent,
    double ByLlmPercent,
    double InReviewPercent,
    IReadOnlyList<CategoryCount> Categories,
    IReadOnlyList<CurrencyTotal> Totals);

public sealed record CategoryCount(EmailCategory Category, int Count);

/// <summary>Amounts are in minor units (2 decimals for COP and USD). Never mixed or converted between currencies.</summary>
public sealed record CurrencyTotal(string Currency, long AmountMinor, int Count);

public sealed record DayTotal(DateOnly Date, string Currency, long AmountMinor, int Count);

/// <summary>Month is "yyyy-MM".</summary>
public sealed record MonthTotal(string Month, string Currency, long AmountMinor, int Count);

public sealed record MerchantTotal(string Merchant, string Currency, long AmountMinor, int Count);

public sealed record SenderCount(string Sender, string Name, int Count);

public sealed record EducationMonth(string Month, int Count, IReadOnlyList<SenderCount> Senders);

public sealed record StatementItem(
    string EmailId,
    DateTimeOffset ReceivedAt,
    string? Institution,
    string? Type,
    string? Period,
    long? AmountMinor,
    string? Currency);

public sealed record EmailListItem(
    string Id,
    DateTimeOffset ReceivedAt,
    string FromName,
    string FromAddress,
    string Subject,
    EmailCategory Category,
    string Source,
    long? AmountMinor,
    string? Currency,
    ReviewStatus ReviewStatus,
    DateTimeOffset ClassifiedAt);

public sealed record EmailPage(IReadOnlyList<EmailListItem> Items, int Page, int PageSize, int Total);
