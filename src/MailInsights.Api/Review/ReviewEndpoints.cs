using MailInsights.Api.Stats;
using MailInsights.Data.Entities;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MailInsights.Api.Review;

public static class ReviewEndpoints
{
    public static IEndpointRouteBuilder MapReviewEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/review-queue").WithTags("Review");

        group.MapGet("/", QueueAsync)
            .WithSummary("Emails waiting for review (status=Pending, default) or rejected ones (status=Rejected): metadata, decision, extracted values; no body, no evidence.");
        group.MapPatch("/{emailId}", ReviewAsync)
            .WithSummary("Approve, correct or reject a pending email; a rejected email can only be corrected (assigned the right category).");
        return app;
    }

    private static async Task<Results<Ok<ReviewPage>, ValidationProblem>> QueueAsync(
        ReviewService service,
        [AsParameters] StatsFilter filter,
        TimeZoneInfo zone,
        CancellationToken ct,
        int? page,
        int? pageSize,
        string? status)
    {
        var errors = new Dictionary<string, string[]>();
        var parsed = filter.Parse(zone, errors);
        var (p, size, reviewStatus) = new ListOptions { Page = page, PageSize = pageSize, ReviewStatus = status }.Parse(errors);
        if (errors.ContainsKey("reviewStatus") || reviewStatus is not (null or ReviewStatus.Pending or ReviewStatus.Rejected))
        {
            errors.Remove("reviewStatus");
            errors["status"] = ["Must be Pending or Rejected."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        return TypedResults.Ok(await service.QueueAsync(parsed, reviewStatus ?? ReviewStatus.Pending, p, size, ct).ConfigureAwait(false));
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
