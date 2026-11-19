using Microsoft.AspNetCore.Http.HttpResults;

namespace MailInsights.Api.Stats;

public static class StatsEndpoints
{
    public static IEndpointRouteBuilder MapStatsEndpoints(this IEndpointRouteBuilder app)
    {
        var stats = app.MapGroup("/api/stats").WithTags("Stats");

        stats.MapGet("/summary", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct) =>
                Run(filter, zone, f => s.SummaryAsync(f, ct)))
            .WithSummary("Trusted counts per category, totals per currency, rules vs LLM share and review share.");
        stats.MapGet("/purchases-by-day", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct) =>
                Run(filter, zone, f => s.PurchasesByDayAsync(f, ct)))
            .WithSummary("Trusted purchase totals per purchase date and currency.");
        stats.MapGet("/purchases-by-month", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct) =>
                Run(filter, zone, f => s.PurchasesByMonthAsync(f, ct)))
            .WithSummary("Trusted purchase totals per month (yyyy-MM) and currency.");
        stats.MapGet("/top-merchants", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct, int? limit) =>
                Run(filter, zone, f => s.TopMerchantsAsync(f, limit ?? 10, ct), limit))
            .WithSummary("Top merchants by trusted spend, per currency (limit per currency, default 10).");
        stats.MapGet("/education-by-month", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct) =>
                Run(filter, zone, f => s.EducationByMonthAsync(f, ct)))
            .WithSummary("Trusted Education emails per month, with the count per sender.");
        stats.MapGet("/ads-by-sender", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct, int? limit) =>
                Run(filter, zone, f => s.AdsBySenderAsync(f, limit ?? 10, ct), limit))
            .WithSummary("Trusted Advertising emails per sender (default 10).");
        stats.MapGet("/statements", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct) =>
                Run(filter, zone, f => s.StatementsAsync(f, ct)))
            .WithSummary("Trusted statements and account alerts, newest first.");

        app.MapGet("/api/emails", EmailsAsync)
            .WithTags("Emails")
            .WithSummary("Paged list of classified emails (metadata only), newest first.");

        return app;
    }

    private static async Task<Results<Ok<EmailPage>, ValidationProblem>> EmailsAsync(
        StatsService service,
        [AsParameters] StatsFilter filter,
        [AsParameters] ListOptions list,
        TimeZoneInfo zone,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var parsed = filter.Parse(zone, errors);
        var (page, size, status) = list.Parse(errors);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        return TypedResults.Ok(await service.EmailsAsync(parsed, page, size, status, ct).ConfigureAwait(false));
    }

    private static async Task<Results<Ok<T>, ValidationProblem>> Ok<T>(Task<T> task) => TypedResults.Ok(await task.ConfigureAwait(false));

    private static Task<Results<Ok<T>, ValidationProblem>> Run<T>(StatsFilter filter, TimeZoneInfo zone, Func<ParsedFilter, Task<T>> query, int? limit = null)
    {
        var errors = new Dictionary<string, string[]>();
        var parsed = filter.Parse(zone, errors);
        if (limit is < 1 or > 100)
        {
            errors["limit"] = ["Must be between 1 and 100."];
        }

        return errors.Count > 0
            ? Task.FromResult<Results<Ok<T>, ValidationProblem>>(TypedResults.ValidationProblem(errors))
            : Ok(query(parsed));
    }
}
