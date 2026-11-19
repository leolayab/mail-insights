using MailInsights.Agents;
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
    string? TriggeredBy);

public sealed record RunAccepted(Guid Id);

/// <summary>409 body: a run is already Queued or Running.</summary>
public sealed record RunConflict(Guid ActiveRunId, string Message);

public static class RunEndpoints
{
    public static IEndpointRouteBuilder MapRunEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/runs").WithTags("Runs");

        group.MapPost("/", StartAsync)
            .WithSummary("Start a run that processes the emails received since the last successful run.");
        group.MapPost("/reprocess-review", ReprocessReviewAsync)
            .WithSummary("Start a run that sends the emails still waiting for review back through the pipeline (needs a model). Approved, corrected and rejected emails are never touched; the watermark does not move.");
        group.MapGet("/{id:guid}", GetAsync)
            .WithName("GetRun")
            .WithSummary("Run status and live counters.");
        group.MapGet("/", ListAsync)
            .WithSummary("Run history, latest first.");
        return app;
    }

    private static async Task<Results<Accepted<RunAccepted>, Conflict<RunConflict>>> StartAsync(
        RunCoordinator coordinator,
        RunIdentity identity,
        HttpRequest http,
        CancellationToken ct)
    {
        var request = await coordinator.RequestAsync(RunKind.NewEmails, TriggerOf(identity, http), ct).ConfigureAwait(false);
        return request.Started
            ? TypedResults.Accepted($"/api/runs/{request.RunId}", new RunAccepted(request.RunId))
            : TypedResults.Conflict(new RunConflict(request.RunId, "A run is already queued or running."));
    }

    private static async Task<Results<Accepted<RunAccepted>, Conflict<RunConflict>, ProblemHttpResult>> ReprocessReviewAsync(
        RunCoordinator coordinator,
        AgentClients clients,
        RunIdentity identity,
        HttpRequest http,
        CancellationToken ct)
    {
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
        return request.Started
            ? TypedResults.Accepted($"/api/runs/{request.RunId}", new RunAccepted(request.RunId))
            : TypedResults.Conflict(new RunConflict(request.RunId, "A run is already queued or running."));
    }

    private static async Task<Results<Ok<RunDto>, NotFound>> GetAsync(Guid id, AppDbContext db, IOptions<PricingOptions> pricing, CancellationToken ct)
    {
        var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct).ConfigureAwait(false);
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

        var runs = await db.Runs.AsNoTracking().OrderByDescending(r => r.StartedAt).Take(take).ToListAsync(ct).ConfigureAwait(false);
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
            r.TriggeredBy);
    }

    /// <summary>Dashboard when the client header says so, Api otherwise; TriggeredBy never comes from the request.</summary>
    private static RunTrigger TriggerOf(RunIdentity identity, HttpRequest http) => identity.For(http.Headers[ClientHeader.Name]);

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
