using Microsoft.AspNetCore.Http.HttpResults;

namespace MailInsights.Api.Stats;

public static class StatsEndpoints
{
    public static IEndpointRouteBuilder MapStatsEndpoints(this IEndpointRouteBuilder app)
    {
        var stats = app.MapGroup("/api/stats").WithTags("Stats");

        stats.MapGet("/summary", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct) =>
                Run(s, filter, zone, f => s.SummaryAsync(f, ct), ct))
            .WithSummary("Trusted counts per category, totals per currency, rules vs LLM share and review share.");
        stats.MapGet("/purchases-by-day", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct) =>
                Run(s, filter, zone, f => s.PurchasesByDayAsync(f, ct), ct))
            .WithSummary("Trusted purchase totals per purchase date and currency.");
        stats.MapGet("/purchases-by-month", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct) =>
                Run(s, filter, zone, f => s.PurchasesByMonthAsync(f, ct), ct))
            .WithSummary("Trusted purchase totals per month (yyyy-MM) and currency.");
        stats.MapGet("/top-merchants", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct, int? limit) =>
                Run(s, filter, zone, f => s.TopMerchantsAsync(f, limit, ct), ct, limit))
            .WithSummary("Merchants by trusted spend, ranked per currency (limit per currency; omit it for every merchant).");
        stats.MapGet("/category-over-time", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct) =>
                RunForCategory(s, filter, zone, f => s.CategoryOverTimeAsync(f, ct), null, ct))
            .WithSummary("Trusted emails of one category (categoryId, required) per month, with the count per sender.");

        stats.MapGet("/top-senders", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct, int? limit) =>
                RunForCategory(s, filter, zone, f => s.TopSendersAsync(f, limit, ct), limit, ct))
            .WithSummary("Senders with the most trusted emails in one category (categoryId, required; limit optional, omit it for every sender).");
        stats.MapGet("/statements", (StatsService s, [AsParameters] StatsFilter filter, TimeZoneInfo zone, CancellationToken ct) =>
                Run(s, filter, zone, f => s.StatementsAsync(f, ct), ct))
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
        await CheckCategoryAsync(service, parsed, required: false, errors, ct).ConfigureAwait(false);
        var (page, size, status) = list.Parse(errors);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        return TypedResults.Ok(await service.EmailsAsync(parsed, page, size, status, ct).ConfigureAwait(false));
    }

    private static Task<Results<Ok<T>, ValidationProblem>> Run<T>(
        StatsService service,
        StatsFilter filter,
        TimeZoneInfo zone,
        Func<ParsedFilter, Task<T>> query,
        CancellationToken ct,
        int? limit = null) =>
        RunCoreAsync(service, filter, zone, query, limit, requireCategory: false, ct);

    private static Task<Results<Ok<T>, ValidationProblem>> RunForCategory<T>(
        StatsService service,
        StatsFilter filter,
        TimeZoneInfo zone,
        Func<ParsedFilter, Task<T>> query,
        int? limit,
        CancellationToken ct) =>
        RunCoreAsync(service, filter, zone, query, limit, requireCategory: true, ct);

    private static async Task<Results<Ok<T>, ValidationProblem>> RunCoreAsync<T>(
        StatsService service,
        StatsFilter filter,
        TimeZoneInfo zone,
        Func<ParsedFilter, Task<T>> query,
        int? limit,
        bool requireCategory,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var parsed = filter.Parse(zone, errors);
        await CheckCategoryAsync(service, parsed, requireCategory, errors, ct).ConfigureAwait(false);
        if (limit is < 1 or > 100)
        {
            errors["limit"] = ["Must be between 1 and 100."];
        }

        return errors.Count > 0
            ? TypedResults.ValidationProblem(errors)
            : TypedResults.Ok(await query(parsed).ConfigureAwait(false));
    }

    /// <summary>categoryId must name a category that is not deleted; some endpoints require it.</summary>
    private static async Task CheckCategoryAsync(
        StatsService service,
        ParsedFilter parsed,
        bool required,
        Dictionary<string, string[]> errors,
        CancellationToken ct)
    {
        if (errors.ContainsKey("categoryId"))
        {
            return;
        }

        if (parsed.CategoryId is { } id)
        {
            if (!await service.CategoryExistsAsync(id, ct).ConfigureAwait(false))
            {
                errors["categoryId"] = ["Unknown category id."];
            }
        }
        else if (required)
        {
            errors["categoryId"] = ["Required: a category id from /api/categories."];
        }
    }
}
