using MailInsights.Core.Categories;
using MailInsights.Core;
using MailInsights.Data;
using MailInsights.Data.Entities;

namespace MailInsights.Tests.Support;

/// <summary>Builds rows for stats and review tests directly in the database.</summary>
internal static class SeedData
{
    public static Email Email(
        AppDbContext db,
        string id,
        int category,
        DateTimeOffset receivedAt,
        string from = "shop@tienda.example",
        ReviewStatus status = ReviewStatus.NotRequired,
        string source = "Rules",
        IEnumerable<string>? reasons = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var email = new Email
        {
            Id = id,
            FromName = "Name " + from,
            FromAddress = from,
            FromDomain = EmailResultWriter.DomainOf(from),
            Subject = "Subject " + id,
            ReceivedAt = receivedAt.UtcDateTime,
            Classification = new Classification
            {
                EmailId = id,
                CategoryId = category,
                Source = source,
                Confidence = 0.9,
                NeedsReview = status != ReviewStatus.NotRequired,
                ReviewStatus = status,
                ReviewReasons = reasons?.ToList() ?? (status == ReviewStatus.NotRequired ? [] : ["LowConfidence"]),
                ClassifiedAt = receivedAt.UtcDateTime,
            },
        };
        db.Emails.Add(email);
        return email;
    }

    public static Email Purchase(
        AppDbContext db,
        string id,
        DateTimeOffset receivedAt,
        string merchant,
        long amountMinor,
        string currency,
        ReviewStatus status = ReviewStatus.NotRequired,
        string? orderId = null,
        bool duplicate = false,
        string from = "shop@tienda.example")
    {
        var email = Email(db, id, DemoCategories.PurchasesId, receivedAt, from, status);
        email.Purchase = new Purchase
        {
            EmailId = id,
            Merchant = merchant,
            AmountMinor = amountMinor,
            Currency = currency,
            Date = DateOnly.FromDateTime(receivedAt.Date),
            OrderId = orderId,
            IsDuplicate = duplicate,
        };
        return email;
    }
}
