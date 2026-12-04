using MailInsights.Agents.Telemetry;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace MailInsights.Api.Telemetry;

/// <summary>
/// OpenTelemetry tracing, metrics and logs for the API. Export goes over OTLP to OTEL_EXPORTER_OTLP_ENDPOINT (the
/// Aspire dashboard in Docker; Application Insights in production by swapping only the exporter). Without an
/// endpoint the providers still run, so trace ids exist and are saved and logged, but nothing leaves the process.
/// PRIVACY: spans, metrics and logs carry ids, domains, categories, reasons, counts and model names only.
/// </summary>
public static class TelemetrySetup
{
    public const string DefaultServiceName = "mailinsights-api";
    public const string EndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";
    public const string ServiceNameVariable = "OTEL_SERVICE_NAME";

    /// <summary>The ASP.NET Core meter (request duration, active requests).</summary>
    private const string AspNetCoreMeter = "Microsoft.AspNetCore.Hosting";

    public static bool ExportEnabled(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration?[EndpointVariable]);

    public static WebApplicationBuilder AddMailInsightsTelemetry(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var configuration = builder.Configuration;
        var serviceName = configuration[ServiceNameVariable] is { Length: > 0 } name && !string.IsNullOrWhiteSpace(name)
            ? name.Trim()
            : DefaultServiceName;

        builder.Services.Configure<TelemetryOptions>(configuration.GetSection(TelemetryOptions.SectionName));
        builder.Services.AddSingleton(new AgentTelemetrySettings(
            TelemetrySettings.SensitiveDataEnabled(builder.Environment, configuration)));

        // Logs through OpenTelemetry: every log written inside a span carries its trace and span id.
        builder.Logging.AddOpenTelemetry(o =>
        {
            o.IncludeFormattedMessage = true;
            o.IncludeScopes = true;
        });

        var otel = builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName))
            .WithTracing(t => t
                .AddProcessor(new RunContextEnricher())
                .AddSource(PipelineTelemetry.SourceName, PipelineTelemetry.AgentsSourceName, MailInsights.Mail.MailTelemetry.SourceName, BackupTelemetry.SourceName)
                .AddAspNetCoreInstrumentation(o =>
                {
                    // Health probes (/health, /health/live, /health/ready) are not traced: they would bury the runs.
                    o.Filter = context => !context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase);
                })
                .AddHttpClientInstrumentation(o =>
                {
                    // Mail provider calls are covered by mail.list / mail.get_batch (counts only); their URLs carry
                    // message ids and queries, and token calls carry secrets in the body, so they get no HTTP span.
                    o.FilterHttpRequestMessage = request => !IsMailProviderHost(request.RequestUri);
                }))
            .WithMetrics(m => m
                .AddMeter(PipelineTelemetry.SourceName, PipelineTelemetry.AgentsSourceName, PipelineTelemetry.FrameworkMeterPattern, AspNetCoreMeter, MailInsights.Mail.MailTelemetry.SourceName, BackupTelemetry.SourceName)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation())
            .WithLogging();

        if (ExportEnabled(configuration))
        {
            // Reads OTEL_EXPORTER_OTLP_ENDPOINT (and OTEL_EXPORTER_OTLP_PROTOCOL) itself; one exporter for all signals.
            otel.UseOtlpExporter();
        }

        return builder;
    }

    /// <summary>Google (and later Microsoft) mail and OAuth hosts: no HTTP client span for them.</summary>
    public static bool IsMailProviderHost(Uri? uri) =>
        uri?.Host is { } host && (host.EndsWith(".googleapis.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Scheme, host and port of the export endpoint, for logs. Never the user info, path or query, which can hold
    /// credentials (e.g. https://user:secret@host/?api-key=...).
    /// </summary>
    public static string SafeEndpoint(string? endpoint) =>
        Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host)
            ? $"{uri.Scheme}://{uri.Host}:{uri.Port}"
            : "(invalid endpoint)";

    /// <summary>One startup line about export, plus a warning when sensitive agent telemetry is on.</summary>
    public static void LogTelemetryStatus(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(TelemetrySetup).FullName!);
        if (ExportEnabled(app.Configuration))
        {
            logger.LogInformation("Telemetry export is on (OTLP to {Endpoint})", SafeEndpoint(app.Configuration[EndpointVariable]));
        }
        else
        {
            logger.LogInformation("Telemetry export is off ({Variable} is not set)", EndpointVariable);
        }

        if (app.Services.GetRequiredService<AgentTelemetrySettings>().EnableSensitiveData)
        {
            logger.LogWarning("Telemetry:EnableSensitiveData is ON: model prompts and responses (email content) go into traces. Development only; never with real email.");
        }
    }
}
