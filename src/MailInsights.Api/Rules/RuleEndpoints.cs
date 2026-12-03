using MailInsights.Api.Categories;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MailInsights.Api.Rules;

public static class RuleEndpoints
{
    public static IEndpointRouteBuilder MapRuleEndpoints(this IEndpointRouteBuilder app)
    {
        var rules = app.MapGroup("/api/categories/{categoryId:int}/rules").WithTags("Rules");
        rules.MapGet("/", async (int categoryId, RuleService s, CancellationToken ct) => ToResult(await s.ListAsync(categoryId, ct).ConfigureAwait(false)))
            .WithSummary("The category's rules (active and inactive).");
        rules.MapPost("/", async (int categoryId, RuleRequest request, RuleService s, CancellationToken ct) =>
                ToCreated(await s.CreateAsync(categoryId, request, ct).ConfigureAwait(false), r => $"/api/categories/{categoryId}/rules/{r.Id}"))
            .WithSummary("Add a rule. Values are normalized; an invalid regex or a duplicate rule is a 400.");
        rules.MapPut("/{ruleId:int}", async (int categoryId, int ruleId, RuleRequest request, RuleService s, CancellationToken ct) =>
                ToResult(await s.UpdateAsync(categoryId, ruleId, request, ct).ConfigureAwait(false)))
            .WithSummary("Update a rule; omitted fields keep their value.");
        rules.MapDelete("/{ruleId:int}", async (int categoryId, int ruleId, RuleService s, CancellationToken ct) =>
                await s.DeleteAsync(categoryId, ruleId, ct).ConfigureAwait(false) == CategoryOutcomeKind.Ok
                    ? Results.NoContent()
                    : Results.NotFound())
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound)
            .WithSummary("Delete a rule.");

        var trusted = app.MapGroup("/api/trusted-senders").WithTags("Rules");
        trusted.MapGet("/", async (RuleService s, CancellationToken ct) => TypedResults.Ok(await s.TrustedSendersAsync(ct).ConfigureAwait(false)))
            .WithSummary("Trusted domains: who sent an email (spoofing detection, Statement gate).");
        trusted.MapPost("/", async (TrustedSenderRequest request, RuleService s, CancellationToken ct) =>
                ToCreated(await s.CreateTrustedSenderAsync(request, ct).ConfigureAwait(false), t => $"/api/trusted-senders/{t.Id}"))
            .WithSummary("Trust a domain (and its subdomains).");
        trusted.MapPut("/{id:int}", async (int id, TrustedSenderRequest request, RuleService s, CancellationToken ct) =>
                ToResult(await s.UpdateTrustedSenderAsync(id, request, ct).ConfigureAwait(false)))
            .WithSummary("Update a trusted sender; omitted fields keep their value.");
        trusted.MapDelete("/{id:int}", async (int id, RuleService s, CancellationToken ct) =>
                await s.DeleteTrustedSenderAsync(id, ct).ConfigureAwait(false) == CategoryOutcomeKind.Ok
                    ? Results.NoContent()
                    : Results.NotFound())
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound)
            .WithSummary("Stop trusting a domain.");

        var settings = app.MapGroup("/api/classification-settings").WithTags("Rules");
        settings.MapGet("/", async (RuleService s, CancellationToken ct) => TypedResults.Ok(await s.SettingsAsync(ct).ConfigureAwait(false)))
            .WithSummary("When the rules may decide: minimum confidence, minimum margin over the runner-up, minimum evidence.");
        settings.MapPut("/", async (ClassificationSettingsDto request, RuleService s, CancellationToken ct) =>
                ToResult(await s.UpdateSettingsAsync(request, ct).ConfigureAwait(false)))
            .WithSummary("Change the thresholds (0 < margin < confidence <= 1, evidence > 0).");

        var tools = app.MapGroup("/api/rules").WithTags("Rules");
        tools.MapPost("/preview", async (RulePreviewService s, CancellationToken ct) => TypedResults.Ok(await s.PreviewAsync(ct).ConfigureAwait(false)))
            .WithSummary("Run the current rules (no model, no writes) over up to 50 emails of the latest completed run, read again from their mailbox.");
        tools.MapGet("/stats", async (RuleService s, CancellationToken ct) => TypedResults.Ok(await s.StatsAsync(ct).ConfigureAwait(false)))
            .WithSummary("Last 30 days: how often each rule fired, and per category the share decided by rules vs the model.");

        app.MapGet("/api/review-queue/{emailId}/rule-suggestion", async Task<Results<Ok<RuleSuggestionDto>, NoContent>> (string emailId, RuleService s, CancellationToken ct) =>
                await s.SuggestionAsync(emailId, ct).ConfigureAwait(false) is { } suggestion ? TypedResults.Ok(suggestion) : TypedResults.NoContent())
            .WithTags("Review")
            .WithSummary("After a correction to another category: a sender-domain rule to suggest (204 when there is none). Never created automatically.");
        return app;
    }

    private static Results<Ok<T>, NotFound, ValidationProblem> ToResult<T>(CategoryOutcome<T> outcome) => outcome.Kind switch
    {
        CategoryOutcomeKind.Ok => TypedResults.Ok(outcome.Value!),
        CategoryOutcomeKind.NotFound => TypedResults.NotFound(),
        _ => TypedResults.ValidationProblem(outcome.Errors ?? []),
    };

    private static Results<Created<T>, NotFound, ValidationProblem> ToCreated<T>(CategoryOutcome<T> outcome, Func<T, string> location) => outcome.Kind switch
    {
        CategoryOutcomeKind.Ok => TypedResults.Created(location(outcome.Value!), outcome.Value),
        CategoryOutcomeKind.NotFound => TypedResults.NotFound(),
        _ => TypedResults.ValidationProblem(outcome.Errors ?? []),
    };
}
