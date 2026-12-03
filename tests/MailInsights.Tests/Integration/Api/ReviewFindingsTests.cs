using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Api.Review;
using MailInsights.Api.Runs;
using MailInsights.Core;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MailInsights.Tests.Integration.Api;

/// <summary>Regression tests for the PR #11 review findings (API side).</summary>
[Trait("Category", "Integration")]
public sealed class ReviewFindingsTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 9, 5, 10, 0, 0, TimeSpan.FromHours(-5));
    private readonly ApiFactory _factory = new() { InitialSince = Day.AddDays(-30) };

    public void Dispose() => _factory.Dispose();

    // Finding 1: once the run row is saved it is always queued, even if the request is cancelled.
    [Fact]
    public async Task A_run_is_queued_even_when_the_request_is_cancelled_after_the_decision()
    {
        TestEmails.Write(_factory.EmailsFolder, "a", Day);
        using var client = _factory.CreateClient();
        using var cts = new CancellationTokenSource();
        var coordinator = new RunCoordinator(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            _factory.Services.GetRequiredService<RunQueue>(),
            new CancellingTimeProvider(cts),
            _factory.Services.GetRequiredService<RunIdentity>());

        var request = await coordinator.RequestAsync(cts.Token);

        cts.IsCancellationRequested.Should().BeTrue("the token was cancelled before the run row was saved");
        request.Started.Should().BeTrue();
        (await ApiFactory.WaitAsync(client, request.RunId)).Status.Should().Be(RunStatus.Completed);
    }

    // Finding 2: writes need the dashboard header, so a cross-site form post cannot start a run.
    [Theory]
    [InlineData("/api/runs")]
    [InlineData("/api/runs/reprocess-review")]
    public async Task Run_endpoints_reject_requests_without_the_client_header(string path)
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Remove(ApiFactory.ClientHeader);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>());

        var response = await client.PostAsync(new Uri(path, UriKind.Relative), form);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await _factory.WithDbAsync(db => db.Runs.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task Review_patch_rejects_requests_without_the_client_header_and_reads_do_not_need_it()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Remove(ApiFactory.ClientHeader);

        var patch = await client.PatchAsJsonAsync(new Uri("/api/review-queue/x", UriKind.Relative), new { action = "Reject" });
        var get = await client.GetAsync(new Uri("/api/stats/summary", UriKind.Relative));

        patch.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        get.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // Finding 3: a review based on stale values is refused.
    [Fact]
    public async Task Review_with_a_stale_version_is_a_conflict()
    {
        await Seed(db => SeedData.Purchase(db, "p", Day, "TiendaMax", 1_000_000, "COP", ReviewStatus.Pending));
        using var client = _factory.CreateClient();
        var item = (await client.GetFromJsonAsync<ReviewPage>(new Uri("/api/review-queue", UriKind.Relative), ApiFactory.Json))!.Items.Single();

        // A reprocess rewrites the amount after the reviewer loaded the item.
        await _factory.WithDbAsync(async db =>
        {
            var message = new EmailMessage("p", "shop@tienda.example", "s", "b", Day);
            var result = new MailInsights.Core.Pipeline.PipelineResult(
                "p", DemoCategories.PurchasesId, "Llm", 0.5, [], null, null, true, ["LowConfidence"], null);
            await new EmailResultWriter(db).SaveAsync(message, result, new SaveContext(DateTime.UtcNow, null, new Dictionary<string, string>()), CancellationToken.None);
        });

        var stale = await client.PatchAsJsonAsync(new Uri("/api/review-queue/p", UriKind.Relative), new { action = "Approve", version = item.Version }, ApiFactory.Json);
        var fresh = (await client.GetFromJsonAsync<ReviewPage>(new Uri("/api/review-queue", UriKind.Relative), ApiFactory.Json))!.Items.Single();

        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await stale.Content.ReadAsStringAsync()).Should().Contain("changed");
        fresh.Version.Should().BeGreaterThan(item.Version);
        (await client.PatchAsJsonAsync(new Uri("/api/review-queue/p", UriKind.Relative), new { action = "Reject", version = fresh.Version }, ApiFactory.Json))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Every_review_changes_the_version()
    {
        await Seed(db => SeedData.Email(db, "o", DemoCategories.OtherId, Day, status: ReviewStatus.Pending));
        using var client = _factory.CreateClient();
        await client.PatchAsJsonAsync(new Uri("/api/review-queue/o", UriKind.Relative), new { action = "Reject", version = 1 }, ApiFactory.Json);
        var rejected = (await client.GetFromJsonAsync<ReviewPage>(new Uri("/api/review-queue?status=Rejected", UriKind.Relative), ApiFactory.Json))!.Items.Single();

        var stale = await client.PatchAsJsonAsync(new Uri("/api/review-queue/o", UriKind.Relative), new { action = "Correct", categoryId = DemoCategories.EducationId, version = 1 }, ApiFactory.Json);

        rejected.Version.Should().Be(2);
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    // Finding 4: the dashboard reads the app time zone from the API.
    [Fact]
    public async Task Settings_expose_the_app_time_zone()
    {
        using var client = _factory.CreateClient();

        var settings = await client.GetFromJsonAsync<Dictionary<string, string>>(new Uri("/api/settings", UriKind.Relative));

        settings!["timeZone"].Should().Be("America/Bogota");
    }

    // Finding 5: extreme but parseable dates are a 400, not a 500.
    [Theory]
    [InlineData("/api/stats/summary?to=9999-12-31", "to")]
    [InlineData("/api/emails?from=0001-01-01", "from")]
    [InlineData("/api/review-queue?to=9999-12-31", "to")]
    public async Task Dates_outside_the_supported_range_are_rejected(string url, string field)
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync(new Uri(url, UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain(field);
    }

    // Finding 6: a huge correction amount is a 400, not a 500.
    [Fact]
    public async Task Huge_correction_amount_is_a_validation_error()
    {
        await Seed(db => SeedData.Purchase(db, "p", Day, "TiendaMax", 1_000_000, "COP", ReviewStatus.Pending));
        using var client = _factory.CreateClient();

        var response = await client.PatchAsync(
            new Uri("/api/review-queue/p", UriKind.Relative),
            new StringContent("""{"action":"Correct","purchase":{"amount":79228162514264337593543950335}}""", System.Text.Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // Finding 7: order ids match case-insensitively in the review check too.
    [Fact]
    public async Task Approving_an_order_that_differs_only_in_case_is_a_conflict()
    {
        await Seed(db =>
        {
            SeedData.Purchase(db, "first", Day, "TiendaMax", 1_000_000, "COP", orderId: "TM-1");
            SeedData.Purchase(db, "second", Day, "TiendaMax", 1_000_000, "COP", ReviewStatus.Pending, orderId: "tm-2");
        });
        using var client = _factory.CreateClient();

        var response = await client.PatchAsJsonAsync(
            new Uri("/api/review-queue/second", UriKind.Relative),
            new { action = "Correct", purchase = new { orderId = "tm-1" } },
            ApiFactory.Json);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    private Task Seed(Action<AppDbContext> seed) => _factory.WithDbAsync(async db =>
    {
        seed(db);
        await db.SaveChangesAsync();
    });

    /// <summary>Cancels the request token when the coordinator asks for the time, i.e. right before it saves the run.</summary>
    private sealed class CancellingTimeProvider(CancellationTokenSource cts) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            cts.Cancel();
            return base.GetUtcNow();
        }
    }
}
