using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Agents;
using MailInsights.Api.Pipeline;
using MailInsights.Api.Review;
using MailInsights.Api.Runs;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Tests.Integration.Api;

/// <summary>Reprocess review items: pending emails go back through the pipeline (with the model) and are updated in place.</summary>
[Trait("Category", "Integration")]
public sealed class ReprocessReviewTests : IDisposable
{
    private static readonly DateTimeOffset Initial = new(2026, 8, 1, 0, 0, 0, TimeSpan.FromHours(-5));
    private static readonly object Answer = new { categoryId = "3", confidence = 0.95, reason = "Course update.", injectionDetected = false };

    private readonly ApiFactory _factory = new() { InitialSince = Initial };
    private readonly FakeChatClient _classifier = new();
    private readonly FakeChatClient _extractor = new();

    public ReprocessReviewTests()
    {
        var llm = new LlmOptions { Endpoint = "https://example.openai.azure.com/", ClassifierDeployment = "small", ExtractorDeployment = "medium", RetryDelayMilliseconds = 0 };
        _factory.Agents = new AgentClients(_classifier, _extractor, llm, modelConfigured: true);
    }

    public void Dispose()
    {
        _factory.Dispose();
        _classifier.Dispose();
        _extractor.Dispose();
    }

    private async Task<RunDto> ReprocessAndWaitAsync(HttpClient client)
    {
        var response = await client.PostAsync(new Uri("/api/runs/reprocess-review", UriKind.Relative), null);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var accepted = await response.Content.ReadFromJsonAsync<RunAccepted>(ApiFactory.Json);
        return await ApiFactory.WaitAsync(client, accepted!.Id);
    }

    /// <summary>A first run where every model call fails, so every email ends Pending with ModelError.</summary>
    private async Task<HttpClient> FailedFirstRunAsync(params string[] ids)
    {
        for (var i = 0; i < ids.Length; i++)
        {
            TestEmails.Write(_factory.EmailsFolder, ids[i], Initial.AddDays(i + 1));
            _classifier.Throws(new InvalidOperationException("model down"));
        }

        var client = _factory.CreateClient();
        var first = await _factory.RunAndWaitAsync(client);
        first.InReview.Should().Be(ids.Length);
        return client;
    }

    [Fact]
    public async Task Pending_items_are_reprocessed_in_place_and_leave_the_queue()
    {
        using var client = await FailedFirstRunAsync("a", "b");
        _classifier.ReturnsJson(Answer, 500, 30).ReturnsJson(Answer, 500, 30);

        var run = await ReprocessAndWaitAsync(client);

        run.Kind.Should().Be(RunKind.ReprocessReview);
        run.Status.Should().Be(RunStatus.Completed);
        run.EmailsRead.Should().Be(2);
        run.EmailsProcessed.Should().Be(2);
        run.ByLlm.Should().Be(2);
        run.InReview.Should().Be(0);
        run.InputTokens.Should().Be(1_000);
        run.ProcessedFrom.Should().BeNull();
        run.ProcessedTo.Should().BeNull();
        var queue = await client.GetFromJsonAsync<ReviewPage>(new Uri("/api/review-queue", UriKind.Relative), ApiFactory.Json);
        queue!.Total.Should().Be(0);
        (await _factory.WithDbAsync(db => db.Classifications.Select(c => c.ReviewStatus).ToListAsync()))
            .Should().AllBeEquivalentTo(ReviewStatus.NotRequired);
        (await _factory.WithDbAsync(db => db.Emails.CountAsync())).Should().Be(2, "rows are updated, never duplicated");
    }

    [Fact]
    public async Task Reviewed_items_are_never_reprocessed()
    {
        using var client = await FailedFirstRunAsync("a", "b", "c");
        await client.PatchAsJsonAsync(new Uri("/api/review-queue/a", UriKind.Relative), new { action = "Reject" }, ApiFactory.Json);
        await client.PatchAsJsonAsync(new Uri("/api/review-queue/b", UriKind.Relative), new { action = "Correct", categoryId = DemoCategories.AdvertisingId }, ApiFactory.Json);
        _classifier.ReturnsJson(Answer);

        var run = await ReprocessAndWaitAsync(client);

        run.EmailsProcessed.Should().Be(1);
        _classifier.CallCount.Should().Be(4, "3 failed calls in the first run, then only c");
        var statuses = await _factory.WithDbAsync(db => db.Classifications.OrderBy(c => c.EmailId).Select(c => new { c.EmailId, c.ReviewStatus, c.CategoryId }).ToListAsync());
        statuses.Select(s => (s.EmailId, s.ReviewStatus)).Should().Equal(("a", ReviewStatus.Rejected), ("b", ReviewStatus.Corrected), ("c", ReviewStatus.NotRequired));
    }

    [Fact]
    public async Task Reprocessing_does_not_move_the_watermark()
    {
        using var client = await FailedFirstRunAsync("a");
        _classifier.ReturnsJson(Answer);
        await ReprocessAndWaitAsync(client);
        TestEmails.Write(_factory.EmailsFolder, "new", Initial.AddDays(10));
        _classifier.ReturnsJson(Answer);

        var next = await _factory.RunAndWaitAsync(client);

        next.Kind.Should().Be(RunKind.NewEmails);
        next.EmailsProcessed.Should().Be(1);
        next.ProcessedFrom.Should().Be(Initial.AddDays(1), "the watermark is still the first run's last email");
    }

    [Fact]
    public async Task Items_still_uncertain_stay_in_review()
    {
        using var client = await FailedFirstRunAsync("a");
        _classifier.ReturnsJson(new { categoryId = "1", confidence = 0.4, reason = "Unclear.", injectionDetected = false });

        var run = await ReprocessAndWaitAsync(client);

        run.InReview.Should().Be(1);
        var queue = await client.GetFromJsonAsync<ReviewPage>(new Uri("/api/review-queue", UriKind.Relative), ApiFactory.Json);
        queue!.Items.Should().ContainSingle().Which.ReviewReasons.Should().Equal("LowConfidence");
    }

    [Fact]
    public async Task Reprocess_needs_a_model()
    {
        _factory.Agents = null;
        using var client = _factory.CreateClient();

        var response = await client.PostAsync(new Uri("/api/runs/reprocess-review", UriKind.Relative), null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await response.Content.ReadAsStringAsync()).Should().Contain("model");
        (await _factory.WithDbAsync(db => db.Runs.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task Reprocess_is_refused_while_another_run_is_active()
    {
        await _factory.WithDbAsync(async db =>
        {
            db.Runs.Add(new PipelineRun { Id = Guid.NewGuid(), Status = RunStatus.Completed, StartedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        });
        using var client = _factory.CreateClient();
        var active = Guid.NewGuid();
        await _factory.WithDbAsync(async db =>
        {
            db.Runs.Add(new PipelineRun { Id = active, Status = RunStatus.Running, StartedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        });

        var response = await client.PostAsync(new Uri("/api/runs/reprocess-review", UriKind.Relative), null);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadFromJsonAsync<RunConflict>(ApiFactory.Json))!.ActiveRunId.Should().Be(active);
    }
}
