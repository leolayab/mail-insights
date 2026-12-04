namespace MailInsights.Core.Categories;

/// <summary>
/// The FICTIONAL demo set: the five generic categories used by tests, evals and the "Start from template" option.
/// It is never seeded into a real database automatically. Ids are fixed so tests and evals that seed a fresh
/// database get the same ids as <see cref="Set"/>.
/// </summary>
public static class DemoCategories
{
    public const int OtherId = CategoryDefinition.OtherId;
    public const int AdvertisingId = 2;
    public const int EducationId = 3;
    public const int PurchasesId = 4;
    public const int FinancialId = 5;

    /// <summary>The template categories (all but Other), with generic descriptions and no rules.</summary>
    public static IReadOnlyList<DemoCategory> Template { get; } =
    [
        new(AdvertisingId, "Advertising", "#d97706", ExtractionType.None,
            "Marketing, promotions, newsletters, offers, coupons, discounts and invitations to buy or enroll. " +
            "Bank promotions (card, loan or insurance offers) and course advertisements belong here, not in Financial or Education."),
        new(EducationId, "Education", "#2563eb", ExtractionType.None,
            "Real course activity for the recipient: enrollment confirmations, classes, deadlines, grades and certificates. " +
            "An advertisement for a course is Advertising, not Education."),
        new(PurchasesId, "Purchases", "#16a34a", ExtractionType.Purchase,
            "A real purchase the recipient made: order confirmations, receipts, invoices, refunds and paid bookings. " +
            "A store newsletter with prices is Advertising, not Purchases."),
        new(FinancialId, "Financial", "#7c3aed", ExtractionType.Statement,
            "Only account statements and real account alerts from a financial institution: transactions, payments due, " +
            "balance or security notices about the recipient's own account. Bank promotions are Advertising."),
    ];

    public const string OtherColor = "#6b7280";

    /// <summary>The demo set as the pipeline sees it (Other plus the template, all active).</summary>
    public static CategorySet Set { get; } = new(
        new[] { new CategoryDefinition(OtherId, CategoryDefinition.OtherName, CategoryDefinition.OtherDescription, ExtractionType.None, IsSystem: true, SortOrder: Template.Count) }
            .Concat(Template.Select((c, i) => new CategoryDefinition(c.Id, c.Name, c.Description, c.ExtractionType, SortOrder: i))));
}

/// <summary>One demo/template category.</summary>
public sealed record DemoCategory(int Id, string Name, string Color, ExtractionType ExtractionType, string Description);
