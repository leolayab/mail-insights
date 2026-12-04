using MailInsights.Data;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MailInsights.Api.Health;

/// <summary>
/// Health checks (protected area, see CLAUDE.md). /health runs every check except the "dependencies" ones;
/// /health/live only "live" (the process); /health/ready only "ready" (SQLite reachable); /health/dependencies only
/// "dependencies" (mailboxes readable, model provider answering), so an expired mailbox or a model outage never turns
/// /health, /health/live or /health/ready into a 503. All answer 200 "ok" when healthy and 503 "unhealthy" otherwise.
/// </summary>
public static class HealthEndpoints
{
    public const string LiveTag = "live";
    public const string ReadyTag = "ready";
    public const string DependenciesTag = "dependencies";

    public static IServiceCollection AddMailInsightsHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), tags: [LiveTag])
            .AddDbContextCheck<AppDbContext>("sqlite", tags: [ReadyTag])
            .AddCheck<MailAccountsHealthCheck>(MailAccountsHealthCheck.Name, tags: [DependenciesTag])
            .AddCheck<ModelProviderHealthCheck>(ModelProviderHealthCheck.Name, tags: [DependenciesTag]);

        // Singleton so its 5-minute cache survives between probes.
        services.AddSingleton<ModelProviderHealthCheck>();
        services.AddHttpClient(ModelProviderHealthCheck.HttpClientName);
        return services;
    }

    public static IEndpointRouteBuilder MapMailInsightsHealthChecks(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health", Options(c => !c.Tags.Contains(DependenciesTag)));
        app.MapHealthChecks("/health/live", Options(c => c.Tags.Contains(LiveTag)));
        app.MapHealthChecks("/health/ready", Options(c => c.Tags.Contains(ReadyTag)));
        app.MapHealthChecks("/health/dependencies", Options(c => c.Tags.Contains(DependenciesTag)));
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
