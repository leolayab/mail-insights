using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Api.Stats;
using MailInsights.Core;
using MailInsights.Data.Entities;
using Microsoft.AspNetCore.Mvc;

namespace MailInsights.Tests.Integration.Api;

[Trait("Category", "Integration")]
public sealed class StatsEndpointTests : IAsyncLifetime, IDisposable
{
    private static readonly TimeSpan Bogota = TimeSpan.FromHours(-5);
    private static readonly DateTimeOffset Aug10 = new(2026, 8, 10, 10, 0, 0, Bogota);
    private static readonly DateTimeOffset Sep05 = new(2026, 9, 5, 10, 0, 0, Bogota);

    private readonly ApiFactory _factory = new();
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _client = _factory.CreateClient();
        await _factory.WithDbAsync(async db =>
        {
            SeedData.Purchase(db, "p1", Aug10, "TiendaMax", 125_000_000, "COP", orderId: "TM-1");
            SeedData.Purchase(db, "p2", Aug10, "TiendaMax", 5_000_000, "COP");
            SeedData.Purchase(db, "p3", Sep05, "ElectroCumbre", 125_000, "USD", from: "orders@electro.example");
            SeedData.Purchase(db, "p4", Sep05, "TiendaMax", 99_900, "USD");
            SeedData.Purchase(db, "pending", Sep05, "TiendaMax", 777_700, "COP", ReviewStatus.Pending);
            SeedData.Purchase(db, "rejected", Sep05, "TiendaMax", 888_800, "COP", ReviewStatus.Rejected);
            SeedData.Purchase(db, "approved", Sep05, "Libros", 1_000_000, "COP", ReviewStatus.Approved, from: "ventas@libros.example");
            SeedData.Purchase(db, "dup", Aug10, "TiendaMax", 125_000_000, "COP", ReviewStatus.Approved, orderId: "TM-1", duplicate: true);
            SeedData.Email(db, "ad1", DemoCategories.AdvertisingId, Aug10, "news@promo.example");
            SeedData.Email(db, "ad2", DemoCategories.AdvertisingId, Sep05, "news@promo.example");
            SeedData.Email(db, "ad3", DemoCategories.AdvertisingId, Sep05, "deals@mail.otra.example", source: "Llm");
            SeedData.Email(db, "ad-review", DemoCategories.AdvertisingId, Sep05, "news@promo.example", ReviewStatus.Pending, "Llm");
            SeedData.Email(db, "ed1", DemoCategories.EducationId, Aug10, "cursos@academia.example");
            SeedData.Email(db, "ed2", DemoCategories.EducationId, Sep05, "cursos@academia.example");
            SeedData.Email(db, "ed3", DemoCategories.EducationId, Sep05, "info@uni.example");
            var fin = SeedData.Email(db, "fin1", DemoCategories.FinancialId, Sep05, "extractos@banco.example");
            fin.Statement = new Statement { EmailId = "fin1", Institution = "Banco Andino", Type = "statement", Period = "2026-08", AmountMinor = 250_000_000, Currency = "COP" };
            var finPending = SeedData.Email(db, "fin-pending", DemoCategories.FinancialId, Sep05, "extractos@banco.example", ReviewStatus.Pending);
            finPending.Statement = new Statement { EmailId = "fin-pending", Institution = "Banco Falso", Type = "statement", Period = "2026-08" };
            await db.SaveChangesAsync();
        });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private async Task<T> Get<T>(string url)
    {
        var response = await _client.GetAsync(new Uri(url, UriKind.Relative));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>(ApiFactory.Json))!;
    }

    [Fact]
    public async Task Summary_counts_trusted_data_only_and_keeps_currencies_apart()
    {
        var summary = await Get<SummaryDto>("/api/stats/summary");

        summary.TotalEmails.Should().Be(17);
        summary.InReview.Should().Be(3);
        summary.Rejected.Should().Be(1);
        summary.TrustedEmails.Should().Be(13);
        summary.Categories.Should().ContainEquivalentOf(new CategoryCount(DemoCategories.PurchasesId, 6));
        summary.Categories.Should().ContainEquivalentOf(new CategoryCount(DemoCategories.AdvertisingId, 3));
        summary.Totals.Should().BeEquivalentTo(
            [
                new CurrencyTotal("COP", 125_000_000 + 5_000_000 + 1_000_000, 3),
                new CurrencyTotal("USD", 125_000 + 99_900, 2),
            ],
            "pending, rejected and duplicate purchases are excluded and COP and USD are never added together");
        summary.InReviewPercent.Should().Be(Math.Round(100.0 * 3 / 17, 1));
        summary.ByLlmPercent.Should().Be(Math.Round(100.0 * 2 / 17, 1));
        (summary.ByRulesPercent + summary.ByLlmPercent).Should().BeApproximately(100, 0.1);
    }

    [Fact]
    public async Task Purchases_by_day_and_month_are_per_currency()
    {
        var byDay = await Get<List<DayTotal>>("/api/stats/purchases-by-day");
        var byMonth = await Get<List<MonthTotal>>("/api/stats/purchases-by-month");

        byDay.Should().BeEquivalentTo(
            [
                new DayTotal(new DateOnly(2026, 8, 10), "COP", 130_000_000, 2),
                new DayTotal(new DateOnly(2026, 9, 5), "COP", 1_000_000, 1),
                new DayTotal(new DateOnly(2026, 9, 5), "USD", 224_900, 2),
            ],
            o => o.WithStrictOrdering());
        byMonth.Should().BeEquivalentTo(
            [
                new MonthTotal("2026-08", "COP", 130_000_000, 2),
                new MonthTotal("2026-09", "COP", 1_000_000, 1),
                new MonthTotal("2026-09", "USD", 224_900, 2),
            ],
            o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task Top_merchants_are_ranked_within_each_currency()
    {
        var all = await Get<List<MerchantTotal>>("/api/stats/top-merchants");
        var usd = await Get<List<MerchantTotal>>("/api/stats/top-merchants?currency=usd&limit=1");

        all.Should().BeEquivalentTo(
            [
                new MerchantTotal("TiendaMax", "COP", 130_000_000, 2),
                new MerchantTotal("Libros", "COP", 1_000_000, 1),
                new MerchantTotal("ElectroCumbre", "USD", 125_000, 1),
                new MerchantTotal("TiendaMax", "USD", 99_900, 1),
            ],
            o => o.WithStrictOrdering());
        usd.Should().Equal(new MerchantTotal("ElectroCumbre", "USD", 125_000, 1));
    }

    [Fact]
    public async Task Top_merchants_follow_the_category_filter()
    {
        var all = await Get<List<MerchantTotal>>("/api/stats/top-merchants");
        var purchases = await Get<List<MerchantTotal>>($"/api/stats/top-merchants?categoryId={DemoCategories.PurchasesId}");
        var education = await Get<List<MerchantTotal>>($"/api/stats/top-merchants?categoryId={DemoCategories.EducationId}");

        purchases.Should().BeEquivalentTo(all, o => o.WithStrictOrdering());
        education.Should().BeEmpty();
    }

    [Fact]
    public async Task Top_merchants_without_limit_returns_every_merchant_and_a_limit_applies_per_currency()
    {
        // 11 more COP merchants: 13 in COP, more than the old default of 10.
        await _factory.WithDbAsync(async db =>
        {
            for (var i = 1; i <= 11; i++)
            {
                SeedData.Purchase(db, $"extra{i}", Sep05, $"Tienda {i:00}", 10_000 * i, "COP", from: $"ventas{i}@tienda.example");
            }

            await db.SaveChangesAsync();
        });

        var all = await Get<List<MerchantTotal>>("/api/stats/top-merchants");
        var two = await Get<List<MerchantTotal>>("/api/stats/top-merchants?limit=2");

        all.Count(m => m.Currency == "COP").Should().Be(13);
        all.Count(m => m.Currency == "USD").Should().Be(2);
        two.Select(m => (m.Merchant, m.Currency)).Should().Equal(
            ("TiendaMax", "COP"), ("Libros", "COP"), ("ElectroCumbre", "USD"), ("TiendaMax", "USD"));
    }

    [Fact]
    public async Task Top_senders_without_limit_returns_every_sender()
    {
        // 11 more Advertising senders: 13 in all, more than the old default of 10.
        await _factory.WithDbAsync(async db =>
        {
            for (var i = 1; i <= 11; i++)
            {
                SeedData.Email(db, $"ad-extra{i}", DemoCategories.AdvertisingId, Sep05, $"promo{i:00}@ofertas.example");
            }

            await db.SaveChangesAsync();
        });

        var all = await Get<List<SenderCount>>($"/api/stats/top-senders?categoryId={DemoCategories.AdvertisingId}");
        var one = await Get<List<SenderCount>>($"/api/stats/top-senders?categoryId={DemoCategories.AdvertisingId}&limit=1");

        all.Should().HaveCount(13);
        all.Take(2).Select(a => a.Sender).Should().Equal("news@promo.example", "deals@mail.otra.example");
        one.Select(a => a.Sender).Should().Equal("news@promo.example");
    }

    [Fact]
    public async Task Category_over_time_counts_per_month_and_sender()
    {
        var months = await Get<List<CategoryMonth>>($"/api/stats/category-over-time?categoryId={DemoCategories.EducationId}");

        months.Select(m => (m.Month, m.Count)).Should().Equal(("2026-08", 1), ("2026-09", 2));
        months[1].Senders.Select(s => (s.Sender, s.Count)).Should().BeEquivalentTo(new[] { ("cursos@academia.example", 1), ("info@uni.example", 1) });
    }

    [Fact]
    public async Task Top_senders_excludes_items_in_review()
    {
        var ads = await Get<List<SenderCount>>($"/api/stats/top-senders?categoryId={DemoCategories.AdvertisingId}&limit=10");

        ads.Select(a => (a.Sender, a.Count)).Should().Equal(("news@promo.example", 2), ("deals@mail.otra.example", 1));
    }

    [Fact]
    public async Task Statements_lists_trusted_statements_only()
    {
        var statements = await Get<List<StatementItem>>("/api/stats/statements");

        statements.Should().ContainSingle().Which.Should().Match<StatementItem>(s =>
            s.EmailId == "fin1" && s.Institution == "Banco Andino" && s.AmountMinor == 250_000_000 && s.Currency == "COP");
    }

    [Fact]
    public async Task Date_range_is_inclusive_in_the_app_time_zone()
    {
        // 2026-08-31 23:30 in Bogota is 2026-09-01 04:30 UTC: it belongs to August locally.
        await _factory.WithDbAsync(async db =>
        {
            SeedData.Email(db, "late", DemoCategories.OtherId, new DateTimeOffset(2026, 8, 31, 23, 30, 0, Bogota));
            await db.SaveChangesAsync();
        });

        var august = await Get<SummaryDto>("/api/stats/summary?from=2026-08-01&to=2026-08-31");
        var sept = await Get<SummaryDto>("/api/stats/summary?from=2026-09-01&to=2026-09-30");

        august.TotalEmails.Should().Be(6);
        august.Categories.Single(c => c.CategoryId == DemoCategories.OtherId).Count.Should().Be(1);
        sept.TotalEmails.Should().Be(12);
        sept.Totals.Should().BeEquivalentTo([new CurrencyTotal("COP", 1_000_000, 1), new CurrencyTotal("USD", 224_900, 2)]);
    }

    [Fact]
    public async Task Sender_filter_accepts_an_address_or_a_domain()
    {
        var byAddress = await Get<List<SenderCount>>($"/api/stats/top-senders?categoryId={DemoCategories.AdvertisingId}&sender=news@promo.example");
        var byParentDomain = await Get<List<SenderCount>>($"/api/stats/top-senders?categoryId={DemoCategories.AdvertisingId}&sender=otra.example");

        byAddress.Should().ContainSingle().Which.Sender.Should().Be("news@promo.example");
        byParentDomain.Should().ContainSingle().Which.Sender.Should().Be("deals@mail.otra.example");
    }

    [Fact]
    public async Task Category_and_currency_filters_apply()
    {
        var ads = await Get<SummaryDto>($"/api/stats/summary?categoryId={DemoCategories.AdvertisingId}");
        var cop = await Get<SummaryDto>("/api/stats/summary?currency=COP");
        var adsPurchases = await Get<List<DayTotal>>($"/api/stats/purchases-by-day?categoryId={DemoCategories.AdvertisingId}");

        ads.TotalEmails.Should().Be(4);
        ads.Totals.Should().BeEmpty();
        cop.Totals.Should().ContainSingle().Which.Currency.Should().Be("COP");
        adsPurchases.Should().BeEmpty();
    }

    [Theory]
    [InlineData("/api/stats/summary?from=2026-09-10&to=2026-09-01", "from")]
    [InlineData("/api/stats/summary?categoryId=0", "categoryId")]
    [InlineData("/api/stats/summary?categoryId=999", "categoryId")]
    [InlineData("/api/stats/category-over-time", "categoryId")]
    [InlineData("/api/stats/top-senders", "categoryId")]
    [InlineData("/api/emails?categoryId=999", "categoryId")]
    [InlineData("/api/stats/summary?currency=EUR", "currency")]
    [InlineData("/api/stats/summary?sender=not%20a%20sender", "sender")]
    [InlineData("/api/stats/top-merchants?limit=0", "limit")]
    [InlineData("/api/stats/top-senders?categoryId=2&limit=1000", "limit")]
    [InlineData("/api/emails?page=0", "page")]
    [InlineData("/api/emails?pageSize=500", "pageSize")]
    [InlineData("/api/emails?reviewStatus=Maybe", "reviewStatus")]
    public async Task Invalid_filters_return_problem_details(string url, string field)
    {
        var response = await _client.GetAsync(new Uri(url, UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        problem!.Errors.Should().ContainKey(field);
    }

    [Fact]
    public async Task Malformed_date_is_a_bad_request()
    {
        var response = await _client.GetAsync(new Uri("/api/stats/summary?from=yesterday", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Emails_are_paged_newest_first_and_filter_by_review_status()
    {
        var first = await Get<EmailPage>("/api/emails?pageSize=5");
        var pending = await Get<EmailPage>("/api/emails?reviewStatus=pending");
        var usd = await Get<EmailPage>("/api/emails?currency=USD");

        first.Total.Should().Be(17);
        first.Items.Should().HaveCount(5);
        first.Items.Select(i => i.ReceivedAt).Should().BeInDescendingOrder();
        pending.Items.Select(i => i.Id).Should().BeEquivalentTo("pending", "ad-review", "fin-pending");
        usd.Items.Select(i => i.Id).Should().BeEquivalentTo("p3", "p4");
        usd.Items.Should().OnlyContain(i => i.Currency == "USD" && i.AmountMinor > 0);
    }

    [Fact]
    public async Task Cors_allows_only_the_dashboard_origin()
    {
        using var allowed = new HttpRequestMessage(HttpMethod.Get, "/api/stats/summary");
        allowed.Headers.Add("Origin", "http://dashboard.test");
        using var other = new HttpRequestMessage(HttpMethod.Get, "/api/stats/summary");
        other.Headers.Add("Origin", "http://evil.test");

        var ok = await _client.SendAsync(allowed);
        var denied = await _client.SendAsync(other);

        ok.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("http://dashboard.test");
        denied.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }
}
