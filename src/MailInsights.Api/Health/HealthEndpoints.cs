using MailInsights.Data;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MailInsights.Api.Health;

/// <summary>
/// Health checks (protected area, see CLAUDE.md). /health runs every check; /health/live only "live" (the process);
/// /health/ready only "ready" (SQLite reachable). All answer 200 "ok" when healthy and 503 "unhealthy" otherwise.
/// </summary>
public static class HealthEndpoints
{
    public const string LiveTag = "live";
    public const string ReadyTag = "ready";

    public static IServiceCollection AddMailInsightsHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), tags: [LiveTag])
            .AddDbContextCheck<AppDbContext>("sqlite", tags: [ReadyTag]);
        return services;
    }

    public static IEndpointRouteBuilder MapMailInsightsHealthChecks(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health", Options(_ => true));
        app.MapHealthChecks("/health/live", Options(c => c.Tags.Contains(LiveTag)));
        app.MapHealthChecks("/health/ready", Options(c => c.Tags.Contains(ReadyTag)));
        return app;
    }

    private static HealthCheckOptions Options(Func<HealthCheckRegistration, bool> predicate) => new()
    {
        Predicate = predicate,
        ResponseWriter = WriteAsync,
    };

    private static Task WriteAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "text/plain";
        return context.Response.WriteAsync(
            report.Status == HealthStatus.Healthy ? "ok" : "unhealthy",
            context.RequestAborted);
    }
}
