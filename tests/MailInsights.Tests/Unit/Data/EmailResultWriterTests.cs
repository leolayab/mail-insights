using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Core;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Validation;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Tests.Unit.Data;

public sealed class EmailResultWriterTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly SaveContext Context = new(Now, "abc123", new Dictionary<string, string>
    {
        ["classifier"] = "small",
        ["purchase-extractor"] = "medium",
        ["statement-extractor"] = "medium",
    });

    private readonly TempDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private static EmailMessage Message(string id, string from = "Tienda <Ventas@Tienda.Example>") => new(
        id, from, "Tu pedido", "SECRET BODY TEXT", new DateTimeOffset(2026, 9, 1, 10, 0, 0, TimeSpan.FromHours(-5)))
    {
        Sender = new EmailAddress("Tienda", "Ventas@Tienda.Example"),
    };

    private static PurchaseData Purchase(string merchant = "TiendaMax", string? orderId = "TM-1", decimal amount = 1_250_000m) => new(
        new(merchant, merchant),
        new(amount, "Total: $1.250.000 COP"),
        new("COP", "COP"),
        new(new DateOnly(2026, 9, 1), "01/09/2026"),
        orderId is null ? null : new(orderId, "Pedido " + orderId));

    private static PipelineResult Result(
        string id,
        int category = DemoCategories.PurchasesId,
        object? extraction = null,
        ValidationResult? validation = null,
        IReadOnlyList<string>? reasons = null,
        IReadOnlyList<AgentCall>? calls = null) => new(
        id,
        category,
        PipelineSources.Rules,
        0.95,
        ["sender:tienda"],
        extraction,
        validation ?? ValidationResult.From([]),
        reasons is { Count: > 0 },
        reasons ?? [],
        null,
        AgentCalls: calls ?? [new AgentCall("purchase-extractor", TimeSpan.FromSeconds(1), new TokenUsage(10, 5, 15), true)]);

    private async Task<SaveOutcome> Save(EmailMessage message, PipelineResult result)
    {
        await using var db = _db.CreateContext();
        return await new EmailResultWriter(db).SaveAsync(message, result, Context, CancellationToken.None);
    }

    [Fact]
    public async Task Saves_metadata_classification_and_purchase_in_minor_units()
    {
        var outcome = await Save(Message("m1"), Result("m1", extraction: Purchase()));

        outcome.NeedsReview.Should().BeFalse();
        await using var db = _db.CreateContext();
        var email = await db.Emails.Include(e => e.Classification).Include(e => e.Purchase).SingleAsync();
        email.FromAddress.Should().Be("ventas@tienda.example");
        email.FromDomain.Should().Be("tienda.example");
        email.ReceivedAt.Should().Be(new DateTime(2026, 9, 1, 15, 0, 0, DateTimeKind.Utc));
        email.Classification!.ReviewStatus.Should().Be(ReviewStatus.NotRequired);
        email.Classification.PromptVersion.Should().Be("abc123");
        email.Classification.ModelName.Should().Be("medium");
        email.Classification.MatchedRules.Should().Equal("sender:tienda");
        email.Purchase!.AmountMinor.Should().Be(125_000_000L);
        email.Purchase.Currency.Should().Be("COP");
        email.Purchase.OrderId.Should().Be("TM-1");
    }

    [Fact]
    public async Task Never_stores_the_body()
    {
        await Save(Message("m1"), Result("m1", extraction: Purchase()));

        var bytes = await File.ReadAllBytesAsync(_db.Path);
        var walPath = _db.Path + "-wal";
        if (File.Exists(walPath))
        {
            using var wal = new FileStream(walPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var memory = new MemoryStream();
            await wal.CopyToAsync(memory);
            bytes = [.. bytes, .. memory.ToArray()];
        }

        System.Text.Encoding.UTF8.GetString(bytes).Should().NotContain("SECRET BODY TEXT");
    }

    [Fact]
    public async Task Reprocessing_updates_rows_instead_of_duplicating_them()
    {
        await Save(Message("m1"), Result("m1", extraction: Purchase(amount: 100m)));
        await Save(Message("m1"), Result("m1", extraction: Purchase(amount: 200m)));

        await using var db = _db.CreateContext();
        (await db.Emails.CountAsync()).Should().Be(1);
        (await db.Classifications.CountAsync()).Should().Be(1);
        (await db.Purchases.SingleAsync()).AmountMinor.Should().Be(20_000L);
    }

    [Fact]
    public async Task Reprocessing_never_overwrites_a_human_decision()
    {
        await Save(Message("m1"), Result("m1", extraction: Purchase(), reasons: [ReviewReasons.LowConfidence]));
        await using (var db = _db.CreateContext())
        {
            var c = await db.Classifications.SingleAsync();
            c.ReviewStatus = ReviewStatus.Approved;
            await db.SaveChangesAsync();
        }

        var outcome = await Save(Message("m1"), Result("m1", DemoCategories.AdvertisingId));

        outcome.KeptReview.Should().BeTrue();
        await using var check = _db.CreateContext();
        var saved = await check.Classifications.SingleAsync();
        saved.CategoryId.Should().Be(DemoCategories.PurchasesId);
        saved.ReviewStatus.Should().Be(ReviewStatus.Approved);
        (await check.Purchases.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Same_order_from_another_email_is_a_duplicate_sent_to_review()
    {
        await Save(Message("m1"), Result("m1", extraction: Purchase("TiendaMax")));
        var outcome = await Save(Message("m2"), Result("m2", extraction: Purchase("tiendamax")));

        outcome.NeedsReview.Should().BeTrue();
        await using var db = _db.CreateContext();
        var second = await db.Emails.Include(e => e.Classification).Include(e => e.Purchase).SingleAsync(e => e.Id == "m2");
        second.Purchase!.IsDuplicate.Should().BeTrue();
        second.Classification!.ReviewStatus.Should().Be(ReviewStatus.Pending);
        second.Classification.ReviewReasons.Should().Contain(ReviewReasons.DuplicateOrder);
    }

    [Fact]
    public async Task Order_id_that_failed_validation_is_not_stored()
    {
        var validation = ValidationResult.From([new ValidationIssue(ValidationCodes.EvidenceNotFound, "OrderId", IssueSeverity.Error)]);

        await Save(Message("m1"), Result("m1", extraction: Purchase(), validation: validation, reasons: [ReviewReasons.ValidationFailed(ValidationCodes.EvidenceNotFound)]));

        await using var db = _db.CreateContext();
        (await db.Purchases.SingleAsync()).OrderId.Should().BeNull();
    }

    [Fact]
    public async Task Statement_currency_is_read_from_the_amount_evidence()
    {
        var statement = new StatementData(
            new("Banco Andino", "Banco Andino"),
            new("statement", "Extracto"),
            new("2026-08", "agosto 2026"),
            new(2_500_000m, "Pago total: $2.500.000 COP"));

        await Save(Message("m1"), Result("m1", DemoCategories.FinancialId, statement, calls: []));

        await using var db = _db.CreateContext();
        var saved = await db.Statements.SingleAsync();
        saved.Currency.Should().Be("COP");
        saved.AmountMinor.Should().Be(250_000_000L);
        (await db.Classifications.SingleAsync()).ModelName.Should().BeNull();
    }

    [Fact]
    public async Task Changing_category_on_reprocess_removes_the_old_extraction()
    {
        await Save(Message("m1"), Result("m1", extraction: Purchase()));
        await Save(Message("m1"), Result("m1", DemoCategories.AdvertisingId, calls: []));

        await using var db = _db.CreateContext();
        (await db.Purchases.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Order_ids_that_differ_only_in_case_are_the_same_order_across_runs()
    {
        await Save(Message("m1"), Result("m1", extraction: Purchase("TiendaMax", "TM-1")));
        var outcome = await Save(Message("m2"), Result("m2", extraction: Purchase("TiendaMax", "tm-1")));

        outcome.NeedsReview.Should().BeTrue();
        await using var db = _db.CreateContext();
        (await db.Purchases.SingleAsync(p => p.EmailId == "m2")).IsDuplicate.Should().BeTrue();
    }

    [Fact]
    public async Task Order_ids_that_differ_only_in_case_cannot_both_be_unique_rows()
    {
        await Save(Message("m1"), Result("m1", extraction: Purchase("TiendaMax", "TM-1")));
        await using var db = _db.CreateContext();
        db.Emails.Add(new Email { Id = "x", Subject = "s" });
        db.Purchases.Add(new MailInsights.Data.Entities.Purchase { EmailId = "x", Merchant = "TiendaMax", OrderId = "tm-1" });

        var act = () => db.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task Statement_currency_comes_from_the_same_amount_the_validator_reads()
    {
        var statement = new StatementData(
            new("Banco Andino", "Banco Andino"),
            new("statement", "Extracto"),
            new("2026-08", "agosto 2026"),
            new(100_000m, "USD 50.00; total COP 100.000"));

        await Save(Message("m1"), Result("m1", DemoCategories.FinancialId, statement, calls: []));

        await using var db = _db.CreateContext();
        var saved = await db.Statements.SingleAsync();
        saved.Currency.Should().Be("COP");
        saved.AmountMinor.Should().Be(10_000_000L);
    }

    [Fact]
    public async Task Statement_amount_that_does_not_match_its_evidence_is_not_stored()
    {
        var statement = new StatementData(
            new("Banco Andino", "Banco Andino"),
            new("statement", "Extracto"),
            new("2026-08", "agosto 2026"),
            new(999m, "Pago total: $2.500.000 COP"));

        await Save(Message("m1"), Result("m1", DemoCategories.FinancialId, statement, calls: []));

        await using var db = _db.CreateContext();
        var saved = await db.Statements.SingleAsync();
        saved.AmountMinor.Should().BeNull();
        saved.Currency.Should().BeNull();
    }

    [Fact]
    public async Task Every_save_changes_the_classification_version()
    {
        await Save(Message("m1"), Result("m1", extraction: Purchase(), reasons: [ReviewReasons.LowConfidence]));
        await using (var db = _db.CreateContext())
        {
            (await db.Classifications.SingleAsync()).Version.Should().Be(1);
        }

        await Save(Message("m1"), Result("m1", extraction: Purchase(), reasons: [ReviewReasons.LowConfidence]));

        await using var check = _db.CreateContext();
        (await check.Classifications.SingleAsync()).Version.Should().Be(2);
    }

    [Theory]
    [InlineData("archived")]
    [InlineData("deleted")]
    public async Task A_category_archived_or_deleted_during_the_run_is_saved_as_other_for_review(string change)
    {
        await using (var db = _db.CreateContext())
        {
            var purchases = await db.Categories.SingleAsync(c => c.Id == DemoCategories.PurchasesId);
            purchases.IsActive = false;
            if (change == "deleted")
            {
                purchases.DeletedAt = Now;
            }

            await db.SaveChangesAsync();
        }

        var outcome = await Save(Message("m1"), Result("m1", extraction: Purchase()));

        outcome.NeedsReview.Should().BeTrue();
        outcome.ReviewReasons.Should().Contain(ReviewReasons.UnknownCategory);
        await using var check = _db.CreateContext();
        var email = await check.Emails.Include(e => e.Classification).Include(e => e.Purchase).SingleAsync();
        email.Classification!.CategoryId.Should().Be(DemoCategories.OtherId);
        email.Classification.ReviewStatus.Should().Be(ReviewStatus.Pending);
        email.Purchase.Should().BeNull("values extracted for an unavailable category are not kept");
    }

    [Fact]
    public async Task An_active_category_is_saved_as_decided()
    {
        await Save(Message("m1"), Result("m1", extraction: Purchase()));

        await using var db = _db.CreateContext();
        (await db.Classifications.SingleAsync()).CategoryId.Should().Be(DemoCategories.PurchasesId);
    }
}
