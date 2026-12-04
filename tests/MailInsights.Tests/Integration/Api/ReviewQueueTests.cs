using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Api.Review;
using MailInsights.Api.Stats;
using MailInsights.Core;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Tests.Integration.Api;

[Trait("Category", "Integration")]
public sealed class ReviewQueueTests : IAsyncLifetime, IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 9, 5, 10, 0, 0, TimeSpan.FromHours(-5));
    private readonly ApiFactory _factory = new();
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _client = _factory.CreateClient();
        await _factory.WithDbAsync(async db =>
        {
            SeedData.Purchase(db, "ok", Day, "TiendaMax", 1_000_000, "COP", orderId: "A-1");
            SeedData.Purchase(db, "low", Day, "TiendaMax", 2_000_000, "COP", ReviewStatus.Pending);
            SeedData.Purchase(db, "dup", Day, "tiendamax", 1_000_000, "COP", ReviewStatus.Pending, orderId: "A-1", duplicate: true);
            var incomplete = SeedData.Purchase(db, "incomplete", Day, "Shop", 0, "USD", ReviewStatus.Pending);
            incomplete.Purchase!.AmountMinor = null;
            SeedData.Email(db, "other", DemoCategories.OtherId, Day, status: ReviewStatus.Pending);
            await db.SaveChangesAsync();
        });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private Task<HttpResponseMessage> Patch(string id, object body) =>
        _client.PatchAsync(new Uri($"/api/review-queue/{id}", UriKind.Relative), JsonContent.Create(body, options: ApiFactory.Json));

    private async Task<SummaryDto> Summary() =>
        (await _client.GetFromJsonAsync<SummaryDto>(new Uri("/api/stats/summary", UriKind.Relative), ApiFactory.Json))!;

    private static long Cop(SummaryDto s) => s.Totals.SingleOrDefault(t => t.Currency == "COP")?.AmountMinor ?? 0;

    [Fact]
    public async Task Queue_lists_pending_items_with_extracted_values_and_no_body()
    {
        var page = await _client.GetFromJsonAsync<ReviewPage>(new Uri("/api/review-queue?pageSize=10", UriKind.Relative), ApiFactory.Json);
        var raw = await _client.GetStringAsync(new Uri("/api/review-queue", UriKind.Relative));

        page!.Total.Should().Be(4);
        page.Items.Select(i => i.EmailId).Should().BeEquivalentTo("low", "dup", "incomplete", "other");
        var dup = page.Items.Single(i => i.EmailId == "dup");
        dup.Purchase!.IsDuplicate.Should().BeTrue();
        dup.ReviewReasons.Should().NotBeEmpty();
        raw.Should().NotContainAny("body", "evidence");
    }

    [Fact]
    public async Task Approving_an_item_adds_it_to_the_totals()
    {
        var before = Cop(await Summary());

        var response = await Patch("low", new { action = "Approve" });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        Cop(await Summary()).Should().Be(before + 2_000_000);
        var status = await _factory.WithDbAsync(db => db.Classifications.Where(c => c.EmailId == "low").Select(c => c.ReviewStatus).SingleAsync());
        status.Should().Be(ReviewStatus.Approved);
    }

    [Fact]
    public async Task Rejected_items_never_enter_the_totals()
    {
        var before = await Summary();

        (await Patch("low", new { action = "Reject" })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var after = await Summary();
        Cop(after).Should().Be(Cop(before));
        after.Rejected.Should().Be(before.Rejected + 1);
        after.InReview.Should().Be(before.InReview - 1);
    }

    [Fact]
    public async Task Correcting_fields_counts_the_corrected_values()
    {
        var before = Cop(await Summary());

        var response = await Patch("incomplete", new { action = "Correct", purchase = new { amount = 45.99m, currency = "usd" } });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var after = await Summary();
        Cop(after).Should().Be(before);
        after.Totals.Single(t => t.Currency == "USD").AmountMinor.Should().Be(4_599);
    }

    [Fact]
    public async Task Correcting_the_category_keeps_the_original_and_removes_old_values()
    {
        var response = await Patch("low", new { action = "Correct", categoryId = DemoCategories.AdvertisingId });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await _factory.WithDbAsync(async db =>
        {
            var c = await db.Classifications.SingleAsync(x => x.EmailId == "low");
            c.CategoryId.Should().Be(DemoCategories.AdvertisingId);
            c.OriginalCategoryId.Should().Be(DemoCategories.PurchasesId);
            c.ReviewStatus.Should().Be(ReviewStatus.Corrected);
            (await db.Purchases.AnyAsync(p => p.EmailId == "low")).Should().BeFalse();
        });
    }

    [Fact]
    public async Task Approving_an_incomplete_purchase_is_rejected_with_problem_details()
    {
        var response = await Patch("incomplete", new { action = "Approve" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
    }

    [Fact]
    public async Task Approving_a_duplicate_order_is_a_conflict()
    {
        var response = await Patch("dup", new { action = "Approve" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("ok");
    }

    [Fact]
    public async Task Correcting_a_duplicate_order_id_accepts_it()
    {
        var response = await Patch("dup", new { action = "Correct", purchase = new { orderId = "A-2" } });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Summary()).Totals.Single(t => t.Currency == "COP").Count.Should().Be(2);
    }

    [Theory]
    [InlineData("""{"action":"Correct"}""")]
    [InlineData("""{"action":"Correct","purchase":{"amount":-5}}""")]
    [InlineData("""{"action":"Correct","purchase":{"amount":1.001}}""")]
    [InlineData("""{"action":"Correct","purchase":{"currency":"EUR"}}""")]
    [InlineData("""{"action":"Correct","categoryId":2,"purchase":{"amount":5}}""")]
    [InlineData("""{"action":"Approve","categoryId":1}""")]
    public async Task Invalid_corrections_return_400(string body)
    {
        var response = await _client.PatchAsync(
            new Uri("/api/review-queue/low", UriKind.Relative),
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Reviewing_twice_or_an_unknown_email_fails()
    {
        await Patch("low", new { action = "Approve" });

        (await Patch("low", new { action = "Approve" })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Patch("ok", new { action = "Approve" })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Patch("missing", new { action = "Approve" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Rejected_items_leave_the_queue_and_are_listed_in_the_rejected_view()
    {
        await Patch("other", new { action = "Reject" });

        var pending = await _client.GetFromJsonAsync<ReviewPage>(new Uri("/api/review-queue", UriKind.Relative), ApiFactory.Json);
        var rejected = await _client.GetFromJsonAsync<ReviewPage>(new Uri("/api/review-queue?status=Rejected", UriKind.Relative), ApiFactory.Json);

        pending!.Items.Select(i => i.EmailId).Should().NotContain("other");
        pending.Items.Should().OnlyContain(i => i.ReviewStatus == ReviewStatus.Pending);
        rejected!.Items.Should().ContainSingle().Which.Should().Match<ReviewItem>(i => i.EmailId == "other" && i.ReviewStatus == ReviewStatus.Rejected);
    }

    [Fact]
    public async Task A_rejected_item_can_be_assigned_the_right_category_and_then_counts()
    {
        await Patch("other", new { action = "Reject" });
        var before = await Summary();

        var response = await Patch("other", new { action = "Correct", categoryId = DemoCategories.EducationId });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var after = await Summary();
        after.Rejected.Should().Be(before.Rejected - 1);
        after.Categories.Single(c => c.CategoryId == DemoCategories.EducationId).Count.Should().Be(1);
        await _factory.WithDbAsync(async db =>
        {
            var c = await db.Classifications.SingleAsync(x => x.EmailId == "other");
            c.ReviewStatus.Should().Be(ReviewStatus.Corrected);
            c.CategoryId.Should().Be(DemoCategories.EducationId);
            c.OriginalCategoryId.Should().Be(DemoCategories.OtherId);
        });
        var rejected = await _client.GetFromJsonAsync<ReviewPage>(new Uri("/api/review-queue?status=Rejected", UriKind.Relative), ApiFactory.Json);
        rejected!.Total.Should().Be(0);
    }

    [Fact]
    public async Task A_rejected_purchase_can_be_corrected_with_its_values()
    {
        await Patch("low", new { action = "Reject" });
        var before = Cop(await Summary());

        var response = await Patch("low", new { action = "Correct", categoryId = DemoCategories.PurchasesId, purchase = new { amount = 30_000m, currency = "COP" } });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        Cop(await Summary()).Should().Be(before + 3_000_000);
    }

    [Theory]
    [InlineData("Approve")]
    [InlineData("Reject")]
    public async Task A_rejected_item_can_only_be_corrected(string action)
    {
        await Patch("other", new { action = "Reject" });

        var response = await Patch("other", new { action });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData("Approved")]
    [InlineData("Maybe")]
    public async Task Queue_status_must_be_pending_or_rejected(string status)
    {
        var response = await _client.GetAsync(new Uri($"/api/review-queue?status={status}", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Statement_correction_validates_type_and_period()
    {
        await _factory.WithDbAsync(async db =>
        {
            SeedData.Email(db, "fin", DemoCategories.FinancialId, Day, status: ReviewStatus.Pending);
            await db.SaveChangesAsync();
        });

        var bad = await Patch("fin", new { action = "Correct", statement = new { type = "invoice", period = "2026-13" } });
        var good = await Patch("fin", new { action = "Correct", statement = new { institution = "Banco", type = "Alert", period = "2026-q3", amount = 1000m, currency = "COP" } });

        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        good.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var statements = await _client.GetFromJsonAsync<List<StatementItem>>(new Uri("/api/stats/statements", UriKind.Relative), ApiFactory.Json);
        statements!.Should().ContainSingle().Which.Should().Match<StatementItem>(s => s.Type == "alert" && s.Period == "2026-Q3" && s.AmountMinor == 100_000);
    }

    [Fact]
    public async Task Queue_can_be_filtered_by_reason_to_work_through_reset_categories()
    {
        await _factory.WithDbAsync(async db =>
        {
            SeedData.Email(db, "reset-buy", DemoCategories.OtherId, Day, status: ReviewStatus.Pending, reasons: ["CategoryReset", "CategoryReset:Purchases"]);
            SeedData.Email(db, "reset-ad", DemoCategories.OtherId, Day, status: ReviewStatus.Pending, reasons: ["CategoryReset", "CategoryReset:Advertising"]);
            await db.SaveChangesAsync();
        });

        var page = await _client.GetFromJsonAsync<ReviewPage>(new Uri("/api/review-queue?reason=CategoryReset:Purchases", UriKind.Relative), ApiFactory.Json);
        var reasons = await _client.GetFromJsonAsync<List<ReviewReasonCount>>(new Uri("/api/review-queue/reasons", UriKind.Relative), ApiFactory.Json);

        page!.Items.Should().ContainSingle().Which.EmailId.Should().Be("reset-buy");
        reasons.Should().ContainEquivalentOf(new ReviewReasonCount("CategoryReset", 2));
        reasons.Should().ContainEquivalentOf(new ReviewReasonCount("CategoryReset:Purchases", 1));
        reasons![0].Reason.Should().Be("LowConfidence", "most frequent first");
    }
}
