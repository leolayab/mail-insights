using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using MailInsights.Agents;
using MailInsights.Api.Pipeline;
using MailInsights.Api.Runs;
using MailInsights.Core;
using MailInsights.Data;
using MailInsights.Data.Entities;
using MailInsights.Mcp;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Tests.Integration.Api;

[Trait("Category", "Integration")]
public sealed class RunTests : IDisposable
{
    private static readonly DateTimeOffset Initial = new(2026, 8, 1, 0, 0, 0, TimeSpan.FromHours(-5));
    private readonly ApiFactory _factory = new() { InitialSince = Initial };

    public void Dispose() => _factory.Dispose();

    private void Email(string id, DateTimeOffset at) => TestEmails.Write(_factory.EmailsFolder, id, at);

    private Task<int> CountAsync<T>()
        where T : class => _factory.WithDbAsync(db => db.Set<T>().CountAsync());

    [Fact]
    public async Task First_run_uses_InitialSince()
    {
        Email("before", Initial.AddDays(-1));
        Email("a", Initial.AddDays(1));
        Email("b", Initial.AddDays(2));
        using var client = _factory.CreateClient();

        var run = await _factory.RunAndWaitAsync(client);

        run.Status.Should().Be(RunStatus.Completed);
        run.EmailsRead.Should().Be(2);
        run.EmailsProcessed.Should().Be(2);
        run.ProcessedFrom.Should().Be(Initial);
        run.ProcessedTo.Should().Be(Initial.AddDays(2));
        (await _factory.WithDbAsync(db => db.Emails.Select(e => e.Id).OrderBy(i => i).ToListAsync())).Should().Equal("a", "b");
    }

    [Fact]
    public async Task Second_run_processes_only_newer_emails()
    {
        Email("a", Initial.AddDays(1));
        using var client = _factory.CreateClient();
        await _factory.RunAndWaitAsync(client);
        Email("b", Initial.AddDays(5));

        var second = await _factory.RunAndWaitAsync(client);

        second.Status.Should().Be(RunStatus.Completed);
        second.EmailsProcessed.Should().Be(1);
        second.ProcessedTo.Should().Be(Initial.AddDays(5));
        (await CountAsync<Email>()).Should().Be(2);
    }

    [Fact]
    public async Task Run_with_nothing_new_completes_and_keeps_the_watermark()
    {
        Email("a", Initial.AddDays(1));
        using var client = _factory.CreateClient();
        await _factory.RunAndWaitAsync(client);

        var empty = await _factory.RunAndWaitAsync(client);
        Email("b", Initial.AddDays(2));
        var third = await _factory.RunAndWaitAsync(client);

        empty.EmailsProcessed.Should().Be(0);
        empty.Status.Should().Be(RunStatus.Completed);
        third.EmailsProcessed.Should().Be(1);
    }

    [Fact]
    public async Task Failed_run_does_not_advance_the_watermark_and_reprocessing_does_not_duplicate_rows()
    {
        Email("a", Initial.AddDays(1));
        Email("b", Initial.AddDays(2));
        Email("c", Initial.AddDays(3));
        var failing = new FailingSourceFactory(_factory.EmailsFolder, failOnId: "c");
        _factory.MailSources = failing;
        using var client = _factory.CreateClient();

        var failed = await _factory.RunAndWaitAsync(client);
        failing.Fail = false;
        var retry = await _factory.RunAndWaitAsync(client);

        failed.Status.Should().Be(RunStatus.Failed);
        failed.ErrorMessage.Should().Contain("IOException");
        failed.ProcessedTo.Should().BeNull();
        retry.Status.Should().Be(RunStatus.Completed);
        retry.EmailsProcessed.Should().Be(3, "the failed run's emails are retried");
        (await CountAsync<Email>()).Should().Be(3);
        (await CountAsync<Classification>()).Should().Be(3);
    }

    [Fact]
    public async Task Reprocessing_the_same_emails_updates_rows_instead_of_duplicating_them()
    {
        Email("a", Initial.AddDays(1));
        Email("b", Initial.AddDays(2));
        using var client = _factory.CreateClient();
        await _factory.RunAndWaitAsync(client);

        // Lose the watermark so the next run reads the same emails again.
        await _factory.WithDbAsync(db => db.Runs.ExecuteDeleteAsync());
        var again = await _factory.RunAndWaitAsync(client);

        again.EmailsProcessed.Should().Be(2);
        (await CountAsync<Email>()).Should().Be(2);
        (await CountAsync<Classification>()).Should().Be(2);
    }

    [Fact]
    public async Task Capped_run_continues_where_it_stopped()
    {
        _factory.MaxEmailsPerAccount = 2;
        Email("a", Initial.AddDays(1));
        Email("b", Initial.AddDays(1));
        Email("c", Initial.AddDays(1));
        using var client = _factory.CreateClient();

        var first = await _factory.RunAndWaitAsync(client);
        var second = await _factory.RunAndWaitAsync(client);

        first.EmailsProcessed.Should().Be(2);
        second.EmailsProcessed.Should().Be(1, "c shares the watermark timestamp but has a later id");
        (await CountAsync<Email>()).Should().Be(3);
    }

    [Fact]
    public async Task Second_post_while_a_run_is_active_returns_409_with_the_active_run()
    {
        Email("a", Initial.AddDays(1));
        var blocking = new BlockingSourceFactory(_factory.EmailsFolder);
        _factory.MailSources = blocking;
        using var client = _factory.CreateClient();

        var first = await client.PostAsync(new Uri("/api/runs", UriKind.Relative), null);
        var accepted = await first.Content.ReadFromJsonAsync<RunAccepted>(ApiFactory.Json);
        await blocking.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second = await client.PostAsync(new Uri("/api/runs", UriKind.Relative), null);

        first.StatusCode.Should().Be(HttpStatusCode.Accepted);
        first.Headers.Location!.ToString().Should().Be($"/api/runs/{accepted!.Id}");
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await second.Content.ReadFromJsonAsync<RunConflict>(ApiFactory.Json))!.ActiveRunId.Should().Be(accepted.Id);
        var running = await client.GetFromJsonAsync<RunDto>(new Uri($"/api/runs/{accepted.Id}", UriKind.Relative), ApiFactory.Json);
        running!.Status.Should().Be(RunStatus.Running);

        blocking.Release.SetResult();
        (await ApiFactory.WaitAsync(client, accepted.Id)).Status.Should().Be(RunStatus.Completed);
    }

    [Fact]
    public async Task Runs_left_queued_or_running_are_marked_interrupted_at_startup()
    {
        var running = Guid.NewGuid();
        var queued = Guid.NewGuid();
        var completed = Guid.NewGuid();
        Directory.CreateDirectory(Path.GetDirectoryName(_factory.DatabasePath)!);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DataSetup.Configure(options, _factory.DatabasePath);
        await using (var db = new AppDbContext(options.Options))
        {
            await db.Database.MigrateAsync();
            db.Runs.AddRange(
                new PipelineRun { Id = running, Status = RunStatus.Running, StartedAt = DateTime.UtcNow.AddMinutes(-3) },
                new PipelineRun { Id = queued, Status = RunStatus.Queued, StartedAt = DateTime.UtcNow.AddMinutes(-2) },
                new PipelineRun { Id = completed, Status = RunStatus.Completed, StartedAt = DateTime.UtcNow.AddMinutes(-10) });
            await db.SaveChangesAsync();
        }

        using var client = _factory.CreateClient();
        var runs = await client.GetFromJsonAsync<List<RunDto>>(new Uri("/api/runs", UriKind.Relative), ApiFactory.Json);

        runs!.Single(r => r.Id == running).Should().Match<RunDto>(r => r.Status == RunStatus.Failed && r.ErrorMessage == "Interrupted");
        runs!.Single(r => r.Id == queued).Status.Should().Be(RunStatus.Failed);
        runs!.Single(r => r.Id == completed).Status.Should().Be(RunStatus.Completed);
        runs!.Select(r => r.StartedAt).Should().BeInDescendingOrder();
    }

    [Fact]
    public async Task Run_with_a_model_counts_tokens_and_estimated_cost()
    {
        Email("a", Initial.AddDays(1));
        Email("b", Initial.AddDays(2));
        using var classifier = new FakeChatClient();
        using var extractor = new FakeChatClient();
        var answer = new { category = "Other", confidence = 0.9, reason = "Generic message.", injectionDetected = false };
        classifier.ReturnsJson(answer, inputTokens: 1_000, outputTokens: 50).ReturnsJson(answer, inputTokens: 1_000, outputTokens: 50);
        var llm = new LlmOptions { Endpoint = "https://example.openai.azure.com/", ClassifierDeployment = "small", ExtractorDeployment = "medium", RetryDelayMilliseconds = 0 };
        _factory.Agents = new AgentClients(classifier, extractor, llm, modelConfigured: true);
        _factory.Pricing = ("small", 1.0m, 5.0m);
        using var client = _factory.CreateClient();

        var run = await _factory.RunAndWaitAsync(client);

        run.Status.Should().Be(RunStatus.Completed);
        run.ByLlm.Should().Be(2);
        run.InReview.Should().Be(0);
        run.InputTokens.Should().Be(2_000);
        run.OutputTokens.Should().Be(100);
        run.EstimatedCost.Should().Be(Math.Round((2_000 * 1.0m + 100 * 5.0m) / 1_000_000m, 6));
        var models = await _factory.WithDbAsync(db => db.Classifications.Select(c => c.ModelName).Distinct().ToListAsync());
        models.Should().Equal("small");
    }

    [Fact]
    public async Task Invalid_model_settings_fail_the_run_with_a_clear_message_and_keep_the_watermark()
    {
        Email("a", Initial.AddDays(1));
        _factory.LlmSettings = new Dictionary<string, string>
        {
            ["Provider"] = "Anthropic",
            ["Endpoint"] = "https://your-resource.openai.azure.com/",
            ["ClassifierDeployment"] = "claude-haiku-5-5",
            ["ExtractorDeployment"] = "claude-sonnet-5-5",
            ["ApiKey"] = "test-key-not-real",
        };
        using var client = _factory.CreateClient();

        var run = await _factory.RunAndWaitAsync(client);

        run.Status.Should().Be(RunStatus.Failed);
        run.ErrorMessage.Should().StartWith("Invalid model settings:").And.Contain("leave it empty for Anthropic").And.NotContain("test-key");
        run.EmailsProcessed.Should().Be(0);
        run.ProcessedTo.Should().BeNull();
        (await CountAsync<Email>()).Should().Be(0);
    }

    [Fact]
    public async Task InitialSince_without_offset_starts_at_midnight_in_the_app_time_zone()
    {
        var bogota = TimeSpan.FromHours(-5);
        _factory.InitialSince = null;
        _factory.InitialSinceText = "2026-08-01";
        Email("late-july", new DateTimeOffset(2026, 7, 31, 20, 0, 0, bogota));
        Email("first-august", new DateTimeOffset(2026, 8, 1, 0, 30, 0, bogota));
        using var client = _factory.CreateClient();

        var run = await _factory.RunAndWaitAsync(client);

        run.EmailsProcessed.Should().Be(1, "31 Jul 20:00 in Bogota is 1 Aug 01:00 UTC, but it is still July locally");
        run.ProcessedFrom.Should().Be(new DateTimeOffset(2026, 8, 1, 0, 0, 0, bogota));
        (await _factory.WithDbAsync(db => db.Emails.Select(e => e.Id).ToListAsync())).Should().Equal("first-august");
    }

    [Fact]
    public async Task Invalid_InitialSince_fails_the_run_with_a_clear_message()
    {
        _factory.InitialSince = null;
        _factory.InitialSinceText = "first of august";
        Email("a", Initial.AddDays(1));
        using var client = _factory.CreateClient();

        var run = await _factory.RunAndWaitAsync(client);

        run.Status.Should().Be(RunStatus.Failed);
        run.ErrorMessage.Should().Contain("Runs:InitialSince");
    }

    [Fact]
    public async Task Unknown_run_is_404()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync(new Uri($"/api/runs/{Guid.NewGuid()}", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Rules_only_run_on_the_fake_dataset_counts_rules_and_review()
    {
        _factory.EmailsFolder = RepoPaths.EmailsFolder;
        using var client = _factory.CreateClient();

        var run = await _factory.RunAndWaitAsync(client);

        run.Status.Should().Be(RunStatus.Completed);
        run.EmailsProcessed.Should().Be(60);
        (run.ByRules + run.ByLlm).Should().Be(60);
        run.ByRules.Should().BeGreaterThan(0);
        run.InReview.Should().BeGreaterThanOrEqualTo(run.ByLlm, "without a model every undecided email goes to review");
        run.InputTokens.Should().Be(0);
    }

    private sealed class FailingSourceFactory(string folder, string? failOnId) : IMailSourceFactory
    {
        public bool Fail { get; set; } = true;

        public IMailSource Create() => new FailingSource(new JsonFolderMailSource(folder), this, failOnId);

        private sealed class FailingSource(IMailSource inner, FailingSourceFactory owner, string? failOnId) : IMailSource
        {
            public Task<IReadOnlyList<EmailSummary>> ListMessagesAsync(DateTimeOffset? since, int limit, CancellationToken ct) =>
                inner.ListMessagesAsync(since, limit, ct);

            public Task<IReadOnlyList<EmailSummary>> ListMessagesAfterAsync(DateTimeOffset? since, MailCursor? after, int limit, CancellationToken ct) =>
                inner.ListMessagesAfterAsync(since, after, limit, ct);

            public Task<EmailMessage?> GetMessageAsync(string id, CancellationToken ct) =>
                owner.Fail && id == failOnId ? throw new IOException("mailbox unavailable") : inner.GetMessageAsync(id, ct);
        }
    }

    private sealed class BlockingSourceFactory(string folder) : IMailSourceFactory
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IMailSource Create() => new BlockingSource(new JsonFolderMailSource(folder), this);

        private sealed class BlockingSource(IMailSource inner, BlockingSourceFactory owner) : IMailSource
        {
            public Task<IReadOnlyList<EmailSummary>> ListMessagesAsync(DateTimeOffset? since, int limit, CancellationToken ct) =>
                inner.ListMessagesAsync(since, limit, ct);

            public async Task<IReadOnlyList<EmailSummary>> ListMessagesAfterAsync(DateTimeOffset? since, MailCursor? after, int limit, CancellationToken ct)
            {
                owner.Started.TrySetResult();
                await owner.Release.Task.WaitAsync(ct);
                return await inner.ListMessagesAfterAsync(since, after, limit, ct);
            }

            public Task<EmailMessage?> GetMessageAsync(string id, CancellationToken ct) => inner.GetMessageAsync(id, ct);
        }
    }
}
