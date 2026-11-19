using MailInsights.Api.Stats;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MailInsights.Api.Review;

public static class ReviewEndpoints
{
    public static IEndpointRouteBuilder MapReviewEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/review-queue").WithTags("Review");

        group.MapGet("/", QueueAsync)
            .WithSummary("Emails waiting for review (metadata, decision, extracted values; no body, no evidence).");
        group.MapPatch("/{emailId}", ReviewAsync)
            .WithSummary("Approve, correct or reject an email in the review queue.");
        return app;
    }

    private static async Task<Results<Ok<ReviewPage>, ValidationProblem>> QueueAsync(
        ReviewService service,
        [AsParameters] StatsFilter filter,
        TimeZoneInfo zone,
        CancellationToken ct,
        int? page,
        int? pageSize)
    {
        var errors = new Dictionary<string, string[]>();
        var parsed = filter.Parse(zone, errors);
        var (p, size, _) = new ListOptions { Page = page, PageSize = pageSize }.Parse(errors);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        return TypedResults.Ok(await service.QueueAsync(parsed, p, size, ct).ConfigureAwait(false));
    }

    private static async Task<Results<NoContent, NotFound, ValidationProblem, ProblemHttpResult>> ReviewAsync(
        string emailId,
        ReviewRequest request,
        ReviewService service,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(emailId) || emailId.Length > 200)
        {
            return TypedResults.NotFound();
        }

        var outcome = await service.ReviewAsync(emailId, request, ct).ConfigureAwait(false);
        return outcome.Kind switch
        {
            ReviewOutcomeKind.Ok => TypedResults.NoContent(),
            ReviewOutcomeKind.NotFound => TypedResults.NotFound(),
            ReviewOutcomeKind.Invalid => TypedResults.ValidationProblem(outcome.Errors ?? []),
            _ => TypedResults.Problem(outcome.Message, statusCode: StatusCodes.Status409Conflict, title: "Conflict"),
        };
    }
}
