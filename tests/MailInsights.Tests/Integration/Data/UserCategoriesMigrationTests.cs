using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Core.Pipeline;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MailInsights.Tests.Integration.Data;

/// <summary>
/// Upgrading a database with enum categories: only the system category Other is created, and every classification
/// moves to Other and to the review queue with its old category as a hint. Extracted purchase/statement rows stay.
/// </summary>
[Trait("Category", "Integration")]
public sealed class UserCategoriesMigrationTests : IDisposable
{
    private const string PreviousMigration = "20261121212433_MailAccountsBackfill";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mail-insights-mig-" + Guid.NewGuid().ToString("N"));

    public UserCategoriesMigrationTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    /// <summary>A database at the last enum-category migration, with one row per old value and review state.</summary>
    private async Task<AppDbContext> OldDatabaseAsync(string file)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DataSetup.Configure(options, Path.Combine(_folder, file));
        var db = new AppDbContext(options.Options);
        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Emails" ("Id", "FromName", "FromAddress", "FromDomain", "Subject", "ReceivedAt", "AccountId")
            SELECT v.id, '', 'a@b.example', 'b.example', 'S', '2026-08-02 00:00:00', (SELECT "Id" FROM "MailAccounts")
            FROM (SELECT 'ad' AS id UNION ALL SELECT 'edu' UNION ALL SELECT 'buy' UNION ALL SELECT 'fin' UNION ALL SELECT 'other'
                  UNION ALL SELECT 'fixed' UNION ALL SELECT 'rejected') v;
            INSERT INTO "Classifications" ("EmailId", "Category", "OriginalCategory", "Source", "Confidence", "MatchedRules", "ReviewReasons", "NeedsReview", "ReviewStatus", "ClassifiedAt", "ReviewedAt", "Version") VALUES
              ('ad', 'Advertising', NULL, 'Rules', 0.9, '["subject:Advertising:''descuento''+2"]', '[]', 0, 'NotRequired', '2026-08-02 00:00:00', NULL, 1),
              ('edu', 'Education', NULL, 'Llm', 0.9, '[]', '[]', 0, 'Approved', '2026-08-02 00:00:00', '2026-08-03 00:00:00', 2),
              ('buy', 'Purchases', NULL, 'Rules', 0.9, '[]', '["ValidationFailed:EvidenceNotFound"]', 1, 'Pending', '2026-08-02 00:00:00', NULL, 1),
              ('fin', 'Financial', NULL, 'Rules', 0.9, '[]', '[]', 0, 'NotRequired', '2026-08-02 00:00:00', NULL, 1),
              ('other', 'Other', NULL, 'Llm', 0.5, '[]', '["LowConfidence"]', 1, 'Pending', '2026-08-02 00:00:00', NULL, 1),
              ('fixed', 'Purchases', 'Other', 'Llm', 0.6, '[]', '[]', 0, 'Corrected', '2026-08-02 00:00:00', '2026-08-03 00:00:00', 3),
              ('rejected', 'Other', NULL, 'Llm', 0.4, '[]', '[]', 0, 'Rejected', '2026-08-02 00:00:00', '2026-08-03 00:00:00', 2);
            INSERT INTO "Purchases" ("EmailId", "Merchant", "AmountMinor", "Currency", "Date", "OrderId", "IsDuplicate")
              VALUES ('buy', 'TiendaMax', 125000000, 'COP', '2026-08-01', 'TM-1', 0);
            INSERT INTO "Statements" ("EmailId", "Institution", "Type", "Period", "AmountMinor", "Currency")
              VALUES ('fin', 'Banco Andino', 'statement', '2026-07', 250000000, 'COP');
            """);
        return db;
    }

    [Fact]
    public async Task Only_other_is_created_and_every_classification_is_reset_to_other_in_review()
    {
        await using var db = await OldDatabaseAsync("old.db");

        await db.Database.MigrateAsync();

        var category = await db.Categories.SingleAsync();
        category.Id.Should().Be(CategoryDefinition.OtherId);
        category.Name.Should().Be(CategoryDefinition.OtherName);
        category.IsSystem.Should().BeTrue();
        category.IsActive.Should().BeTrue();
        category.ExtractionType.Should().Be(ExtractionType.None);
        (await db.AppStates.SingleAsync()).CategorySetupChoice.Should().BeNull("the first-start choice is still the user's");

        var rows = await db.Classifications.AsNoTracking().ToDictionaryAsync(c => c.EmailId);
        rows.Should().HaveCount(7);
        rows.Values.Should().OnlyContain(c =>
            c.CategoryId == CategoryDefinition.OtherId
            && c.OriginalCategoryId == null
            && c.NeedsReview
            && c.ReviewStatus == ReviewStatus.Pending
            && c.ReviewedAt == null
            && c.ReviewReasons.Contains(ReviewReasons.CategoryReset));

        string Hint(string id) => rows[id].ReviewReasons.Single(r => r.StartsWith(ReviewReasons.CategoryResetPrefix, StringComparison.Ordinal));
        Hint("ad").Should().Be("CategoryReset:Advertising");
        Hint("edu").Should().Be("CategoryReset:Education");
        Hint("buy").Should().Be("CategoryReset:Purchases");
        Hint("fin").Should().Be("CategoryReset:Financial");
        Hint("other").Should().Be("CategoryReset:Other");
        Hint("fixed").Should().Be("CategoryReset:Purchases", "the hint is the category the row had, after any correction");
        Hint("rejected").Should().Be("CategoryReset:Other");

        rows["buy"].ReviewReasons.Should().Equal("ValidationFailed:EvidenceNotFound", "CategoryReset", "CategoryReset:Purchases");
        rows["ad"].MatchedRules.Should().ContainSingle("matched rules are kept as they were");
        rows["edu"].Version.Should().Be(3, "the reset is a write: a review based on the old values is refused");
    }

    [Fact]
    public async Task Extracted_purchase_and_statement_rows_are_kept()
    {
        await using var db = await OldDatabaseAsync("old.db");

        await db.Database.MigrateAsync();

        var purchase = await db.Purchases.SingleAsync();
        purchase.EmailId.Should().Be("buy");
        purchase.AmountMinor.Should().Be(125_000_000);
        var statement = await db.Statements.SingleAsync();
        statement.EmailId.Should().Be("fin");
        statement.Institution.Should().Be("Banco Andino");
    }

    [Fact]
    public async Task Down_maps_every_row_back_to_the_old_other()
    {
        await using var db = await OldDatabaseAsync("old.db");
        await db.Database.MigrateAsync();

        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);

        var categories = await db.Database.SqlQueryRaw<string>("""SELECT "Category" AS "Value" FROM "Classifications" """).ToListAsync();
        categories.Should().HaveCount(7).And.OnlyContain(c => c == "Other");
    }

    [Fact]
    public async Task A_reset_purchase_corrected_to_a_purchase_category_keeps_its_values()
    {
        // A row as the migration leaves it, behind the API: create a Purchase category, then correct the row into it.
        using var factory = new ApiFactory { SeedDemoCategories = false };
        using var client = factory.CreateClient();
        await factory.WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "Emails" ("Id", "FromName", "FromAddress", "FromDomain", "Subject", "ReceivedAt") VALUES ('buy', '', 'a@b.example', 'b.example', 'S', '2026-08-02 00:00:00');
                INSERT INTO "Classifications" ("EmailId", "CategoryId", "Source", "Confidence", "MatchedRules", "ReviewReasons", "NeedsReview", "ReviewStatus", "ClassifiedAt", "Version")
                  VALUES ('buy', 1, 'Rules', 0.9, '[]', '["CategoryReset","CategoryReset:Purchases"]', 1, 'Pending', '2026-08-02 00:00:00', 2);
                INSERT INTO "Purchases" ("EmailId", "Merchant", "AmountMinor", "Currency", "Date", "OrderId", "IsDuplicate")
                  VALUES ('buy', 'TiendaMax', 125000000, 'COP', '2026-08-01', 'TM-1', 0);
                """);
        });
        var created = await client.PostAsJsonAsync(
            new Uri("/api/categories", UriKind.Relative),
            new { name = "Compras", description = "Receipts and order confirmations for things I bought.", extractionType = "Purchase" },
            ApiFactory.Json);
        var category = (await created.Content.ReadFromJsonAsync<MailInsights.Api.Categories.CategoryDto>(ApiFactory.Json))!;

        var response = await client.PatchAsJsonAsync(new Uri("/api/review-queue/buy", UriKind.Relative), new { action = "Correct", categoryId = category.Id }, ApiFactory.Json);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var purchase = await factory.WithDbAsync(db => db.Purchases.SingleAsync(p => p.EmailId == "buy"));
        purchase.AmountMinor.Should().Be(125_000_000);
        purchase.Merchant.Should().Be("TiendaMax");
        var classification = await factory.WithDbAsync(db => db.Classifications.SingleAsync(c => c.EmailId == "buy"));
        classification.CategoryId.Should().Be(category.Id);
        classification.OriginalCategoryId.Should().Be(CategoryDefinition.OtherId);
        classification.ReviewStatus.Should().Be(ReviewStatus.Corrected);
    }
}
