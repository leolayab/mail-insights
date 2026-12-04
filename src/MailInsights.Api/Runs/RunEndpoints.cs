using MailInsights.Agents;
using MailInsights.Api.Accounts;
using MailInsights.Api.Categories;
using MailInsights.Api.Pipeline;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MailInsights.Api.Runs;

/// <summary>A run's status and live counters. Times are UTC.</summary>
public sealed record RunDto(
    Guid Id,
    RunKind Kind,
    RunStatus Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? ProcessedFrom,
    DateTimeOffset? ProcessedTo,
    int EmailsRead,
    int EmailsProcessed,
    int ByRules,
    int ByLlm,
    int InReview,
    long InputTokens,
    long OutputTokens,
    decimal? EstimatedCost,
    string CostCurrency,
    string? ErrorMessage,
    string? TraceId,
    TriggerSource? TriggerSource,
    string? TriggeredBy,
    IReadOnlyList<RunAccountDto> Accounts);

/// <summary>What a run did for one mailbox (masked name only). Times are UTC.</summary>
public sealed record RunAccountDto(
    Guid AccountId,
    string Provider,
    string DisplayName,
    RunStatus Status,
    int EmailsRead,
    int EmailsProcessed,
    DateTimeOffset? ProcessedFrom,
    DateTimeOffset? ProcessedTo,
    string? ErrorMessage);

public sealed record RunAccepted(Guid Id);

/// <summary>409 body: a run is already Queued or Running.</summary>
public sealed record RunConflict(Guid ActiveRunId, string Message);

public static class RunEndpoints
{
    public static IEndpointRouteBuilder MapRunEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/runs").WithTags("Runs");

        group.MapPost("/", StartAsync)
            .WithSummary("Start a run that reads every enabled mailbox from its own watermark. 400 when no enabled mailbox can be read (connect or enable one in Settings); 409 when no active category exists besides Other.");
        group.MapPost("/reprocess-review", ReprocessReviewAsync)
            .WithSummary("Start a run that sends the emails still waiting for review back through the pipeline (needs a model and a category besides Other). Approved, corrected and rejected emails are never touched; the watermark does not move.");
        group.MapGet("/{id:guid}", GetAsync)
            .WithName("GetRun")
            .WithSummary("Run status and live counters.");
        group.MapGet("/", ListAsync)
            .WithSummary("Run history, latest first.");
        return app;
    }

    private static async Task<Results<Accepted<RunAccepted>, Conflict<RunConflict>, ProblemHttpResult>> StartAsync(
        RunCoordinator coordinator,
        RunIdentity identity,
        MailAccountService accounts,
        CategoryService categories,
        HttpRequest http,
        CancellationToken ct)
    {
        if (await NoCategoriesAsync(categories, ct).ConfigureAwait(false) is { } noCategories)
        {
            return noCategories;
        }

        var (canRun, reason) = await accounts.CanRunAsync(ct).ConfigureAwait(false);
        if (!canRun)
        {
            return TypedResults.Problem(reason, statusCode: StatusCodes.Status400BadRequest, title: "No mailbox to read");
        }

        var request = await coordinator.RequestAsync(RunKind.NewEmails, TriggerOf(identity, http), ct).ConfigureAwait(false);
        return ToResult(request);
    }

    private static async Task<Results<Accepted<RunAccepted>, Conflict<RunConflict>, ProblemHttpResult>> ReprocessReviewAsync(
        RunCoordinator coordinator,
        AgentClients clients,
        RunIdentity identity,
        CategoryService categories,
        HttpRequest http,
        CancellationToken ct)
    {
        if (await NoCategoriesAsync(categories, ct).ConfigureAwait(false) is { } noCategories)
        {
            return noCategories;
        }

        if (clients.ConfigurationError is { } error)
        {
            return TypedResults.Problem("Invalid model settings: " + error, statusCode: StatusCodes.Status400BadRequest, title: "No model available");
        }

        if (!clients.ModelConfigured)
        {
            return TypedResults.Problem(
                "Reprocessing needs a model: set the Llm__* settings in .env and recreate the api container.",
                statusCode: StatusCodes.Status400BadRequest,
                title: "No model configured");
        }

        var request = await coordinator.RequestAsync(RunKind.ReprocessReview, TriggerOf(identity, http), ct).ConfigureAwait(false);
        return ToResult(request);
    }

    private static Results<Accepted<RunAccepted>, Conflict<RunConflict>, ProblemHttpResult> ToResult(RunRequest request)
    {
        if (request.BackupInProgress)
        {
            return TypedResults.Problem(BackupInProgressMessage, statusCode: StatusCodes.Status409Conflict, title: "Backup in progress");
        }

        return request.Started
            ? TypedResults.Accepted($"/api/runs/{request.RunId}", new RunAccepted(request.RunId))
            : TypedResults.Conflict(new RunConflict(request.RunId, "A run is already queued or running."));
    }

    public const string BackupInProgressMessage = "A backup is in progress; start the run when it finishes.";

    private static async Task<Results<Ok<RunDto>, NotFound>> GetAsync(Guid id, AppDbContext db, IOptions<PricingOptions> pricing, CancellationToken ct)
    {
        var run = await db.Runs.AsNoTracking().Include(r => r.Accounts).ThenInclude(a => a.Account).SingleOrDefaultAsync(r => r.Id == id, ct).ConfigureAwait(false);
        return run is null ? TypedResults.NotFound() : TypedResults.Ok(ToDto(run, pricing.Value.Currency));
    }

    private static async Task<Results<Ok<List<RunDto>>, ValidationProblem>> ListAsync(
        AppDbContext db,
        IOptions<PricingOptions> pricing,
        CancellationToken ct,
        int? limit = null)
    {
        var take = limit ?? 50;
        if (take is < 1 or > 200)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = ["Must be between 1 and 200."] });
        }

        var runs = await db.Runs.AsNoTracking()
            .Include(r => r.Accounts).ThenInclude(a => a.Account)
            .OrderByDescending(r => r.StartedAt)
            .Take(take)
            .AsSplitQuery()
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return TypedResults.Ok(runs.Select(r => ToDto(r, pricing.Value.Currency)).ToList());
    }

    public static RunDto ToDto(PipelineRun r, string costCurrency)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new RunDto(
            r.Id,
            r.Kind,
            r.Status,
            Utc(r.StartedAt),
            r.FinishedAt is { } f ? Utc(f) : null,
            r.ProcessedFrom is { } pf ? Utc(pf) : null,
            r.ProcessedTo is { } pt ? Utc(pt) : null,
            r.EmailsRead,
            r.EmailsProcessed,
            r.ByRules,
            r.ByLlm,
            r.InReview,
            r.InputTokens,
            r.OutputTokens,
            r.EstimatedCost,
            costCurrency,
            r.ErrorMessage,
            r.TraceId,
            r.TriggerSource,
            r.TriggeredBy,
            r.Accounts
                .OrderBy(a => a.Account?.IsDemo == true ? 0 : 1)
                .ThenBy(a => a.Provider, StringComparer.Ordinal)
                .Select(a => new RunAccountDto(
                    a.AccountId,
                    a.Provider,
                    a.Account?.DisplayName ?? a.Provider,
                    a.Status,
                    a.EmailsRead,
                    a.EmailsProcessed,
                    a.ProcessedFrom is { } af ? Utc(af) : null,
                    a.ProcessedTo is { } at ? Utc(at) : null,
                    a.ErrorMessage))
                .ToList());
    }

    /// <summary>409 while Other is the only active category: there is nothing to classify into.</summary>
    private static async Task<ProblemHttpResult?> NoCategoriesAsync(CategoryService categories, CancellationToken ct) =>
        await categories.CanRunAsync(ct).ConfigureAwait(false)
            ? null
            : TypedResults.Problem(CategoryService.RunBlockedMessage, statusCode: StatusCodes.Status409Conflict, title: "No categories");

    /// <summary>Dashboard when the client header says so, Api otherwise; TriggeredBy never comes from the request.</summary>
    private static RunTrigger TriggerOf(RunIdentity identity, HttpRequest http) => identity.For(http.Headers[ClientHeader.Name]);

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
