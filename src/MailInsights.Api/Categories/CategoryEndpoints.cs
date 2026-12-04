using Microsoft.AspNetCore.Http.HttpResults;

namespace MailInsights.Api.Categories;

public static class CategoryEndpoints
{
    public static IEndpointRouteBuilder MapCategoryEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/categories").WithTags("Categories");

        group.MapGet("/", async (CategoryService s, CancellationToken ct) => TypedResults.Ok(await s.ListAsync(ct).ConfigureAwait(false)))
            .WithSummary("Every category that is not deleted (active and archived), in display order, with its classification count.");
        group.MapPost("/", async (CategoryRequest request, CategoryService s, CancellationToken ct) =>
                ToCreated(await s.CreateAsync(request, ct).ConfigureAwait(false)))
            .WithSummary("Create a category. The description (20-500 characters) is what the AI reads to decide what belongs.");
        group.MapPut("/order", async (CategoryOrderRequest request, CategoryService s, CancellationToken ct) =>
                ToResult(await s.ReorderAsync(request, ct).ConfigureAwait(false)))
            .WithSummary("Set the display order (and the order the AI sees) with every category id exactly once.");
        group.MapPut("/{id:int}", async (int id, CategoryRequest request, CategoryService s, CancellationToken ct) =>
                ToResult(await s.UpdateAsync(id, request, ct).ConfigureAwait(false)))
            .WithSummary("Update a category; omitted fields keep their value. The system category Other cannot be renamed.");
        group.MapPost("/{id:int}/archive", async (int id, CategoryService s, CancellationToken ct) =>
                ToResult(await s.ArchiveAsync(id, ct).ConfigureAwait(false)))
            .WithSummary("Archive: keeps the history, but the AI and the reviewer can no longer choose it.");
        group.MapPost("/{id:int}/restore", async (int id, CategoryService s, CancellationToken ct) =>
                ToResult(await s.RestoreAsync(id, ct).ConfigureAwait(false)))
            .WithSummary("Make an archived category active again.");
        group.MapDelete("/{id:int}", DeleteAsync)
            .WithSummary("Soft-delete a category without classifications (409 otherwise: archive it). Other cannot be deleted.");
        group.MapGet("/setup", async (CategoryService s, CancellationToken ct) => TypedResults.Ok(await s.SetupAsync(ct).ConfigureAwait(false)))
            .WithSummary("Whether the first-start choice is still needed, and whether runs can start (need a category besides Other).");
        group.MapPost("/setup", async (CategorySetupRequest request, CategoryService s, CancellationToken ct) =>
                ToResult(await s.ChooseSetupAsync(request, ct).ConfigureAwait(false)))
            .WithSummary("First start: Empty (create nothing) or Template (generic Advertising, Education, Purchases, Financial; no rules).");
        return app;
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> DeleteAsync(int id, CategoryService s, CancellationToken ct)
    {
        var outcome = await s.DeleteAsync(id, ct).ConfigureAwait(false);
        return outcome.Kind switch
        {
            CategoryOutcomeKind.Ok => TypedResults.NoContent(),
            CategoryOutcomeKind.NotFound => TypedResults.NotFound(),
            _ => Conflict(outcome.Message),
        };
    }

    private static Results<Ok<T>, NotFound, ValidationProblem, ProblemHttpResult> ToResult<T>(CategoryOutcome<T> outcome) => outcome.Kind switch
    {
        CategoryOutcomeKind.Ok => TypedResults.Ok(outcome.Value!),
        CategoryOutcomeKind.NotFound => TypedResults.NotFound(),
        CategoryOutcomeKind.Invalid => TypedResults.ValidationProblem(outcome.Errors ?? []),
        _ => Conflict(outcome.Message),
    };

    private static Results<Created<CategoryDto>, ValidationProblem, ProblemHttpResult> ToCreated(CategoryOutcome<CategoryDto> outcome) => outcome.Kind switch
    {
        CategoryOutcomeKind.Ok => TypedResults.Created($"/api/categories/{outcome.Value!.Id}", outcome.Value),
        CategoryOutcomeKind.Invalid => TypedResults.ValidationProblem(outcome.Errors ?? []),
        _ => Conflict(outcome.Message),
    };

    private static ProblemHttpResult Conflict(string? message) =>
        TypedResults.Problem(message, statusCode: StatusCodes.Status409Conflict, title: "Conflict");
}
