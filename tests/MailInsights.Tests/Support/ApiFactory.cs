using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using MailInsights.Api.Pipeline;
using MailInsights.Api.Runs;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace MailInsights.Tests.Support;

/// <summary>
/// The API on a temp SQLite file and a temp email folder, rules-only (no model), so tests never touch /data or a
/// real model. Configure before the first CreateClient.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public ApiFactory()
    {
        Folder = Path.Combine(Path.GetTempPath(), "mail-insights-api-" + Guid.NewGuid().ToString("N"));
        EmailsFolder = Path.Combine(Folder, "emails");
        Directory.CreateDirectory(EmailsFolder);
        DatabasePath = Path.Combine(Folder, "db", "mailinsights.db");
        BackupFolder = Path.Combine(Folder, "backups");
    }

    /// <summary>Backup:Path; a temp folder so tests never write to C:\backups or .local.</summary>
    public string BackupFolder { get; set; }

    public string Folder { get; }

    public string EmailsFolder { get; set; }

    public string DatabasePath { get; }

    public DateTimeOffset? InitialSince { get; set; }

    /// <summary>Raw Runs:InitialSince text (wins over <see cref="InitialSince"/>), e.g. "2026-08-01".</summary>
    public string? InitialSinceText { get; set; }

    public int? MaxEmailsPerRun { get; set; }

    /// <summary>Runs:MaxEmailsPerAccount; 200 by default in tests so the fake dataset fits in one run.</summary>
    public int? MaxEmailsPerAccount { get; set; } = 200;

    /// <summary>Fake gmail.googleapis.com / oauth2.googleapis.com; set with <see cref="GmailConfigured"/> to connect Gmail.</summary>
    internal FakeGmailServer Gmail { get; } = new();

    /// <summary>Sets a (fake) Google client id and secret so Gmail can be connected.</summary>
    public bool GmailConfigured { get; set; }

    /// <summary>One model price (per 1M tokens) for cost tests.</summary>
    public (string Model, decimal InputPerMillion, decimal OutputPerMillion)? Pricing { get; set; }

    /// <summary>Llm:* settings; when set, the API builds its model clients from configuration (no fake).</summary>
    public IReadOnlyDictionary<string, string>? LlmSettings { get; set; }

    /// <summary>Model clients for the pipeline; rules-only (no model) when null.</summary>
    public AgentClients? Agents { get; set; }

    /// <summary>Spans, metrics and logs exported by this API (in memory).</summary>
    public TelemetryCapture Telemetry { get; } = new();

    /// <summary>Extra configuration (e.g. App:LocalUserName, OTEL_EXPORTER_OTLP_ENDPOINT).</summary>
    public Dictionary<string, string?> Settings { get; } = new(StringComparer.Ordinal);

    /// <summary>Extra test service overrides, applied last (e.g. a fake handler for a named HttpClient).</summary>
    public Action<IServiceCollection>? TestServices { get; set; }

    /// <summary>
    /// Seeds the FICTIONAL demo categories (fixed ids, see DemoCategories) into the temp database once the API has
    /// migrated it. False leaves only the system category Other, like a brand-new real database.
    /// </summary>
    public bool SeedDemoCategories { get; set; } = true;

    /// <summary>With <see cref="SeedDemoCategories"/>: also the demo rules, trusted senders and settings (data/demo/demo-config.json).</summary>
    public bool SeedDemoRules { get; set; } = true;

    /// <summary>Host environment name; "Testing" by default.</summary>
    public string Environment { get; set; } = "Testing";

    /// <summary>Collects the metrics recorded so far into <see cref="Telemetry"/>.</summary>
    public void FlushMetrics() => Services.GetRequiredService<MeterProvider>().ForceFlush();

    /// <summary>Replaces the system clock (e.g. a fixed time for dated backup names).</summary>
    public TimeProvider? Time { get; set; }

    /// <summary>Replaces the mail source factory (e.g. to fail or block a run).</summary>
    public IMailSourceFactory? MailSources { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment(Environment);
        builder.UseSetting("Database:Path", DatabasePath);
        builder.UseSetting("Mail:DataPath", EmailsFolder);
        builder.UseSetting("Backup:Path", BackupFolder);
        builder.UseSetting("App:ConfigFolder", Path.Combine(RepoPaths.Root, "config"));
        builder.UseSetting("App:TimeZone", "America/Bogota");
        builder.UseSetting("Dashboard:Origin", "http://dashboard.test");
        if (InitialSinceText is { } sinceText)
        {
            builder.UseSetting("Runs:InitialSince", sinceText);
        }
        else if (InitialSince is { } since)
        {
            builder.UseSetting("Runs:InitialSince", since.ToString("O"));
        }

        if (MaxEmailsPerRun is { } max)
        {
            builder.UseSetting("Pipeline:MaxEmailsPerRun", max.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (MaxEmailsPerAccount is { } perAccount)
        {
            builder.UseSetting("Runs:MaxEmailsPerAccount", perAccount.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (GmailConfigured)
        {
            builder.UseSetting("Gmail:ClientId", "test-client-id.apps.googleusercontent.com");
            builder.UseSetting("Gmail:ClientSecret", "test-client-secret-not-real");
        }

        if (Pricing is { } price)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            builder.UseSetting($"Evals:Pricing:Models:{price.Model}:InputPerMillion", price.InputPerMillion.ToString(c));
            builder.UseSetting($"Evals:Pricing:Models:{price.Model}:OutputPerMillion", price.OutputPerMillion.ToString(c));
        }

        foreach (var (key, value) in LlmSettings ?? new Dictionary<string, string>())
        {
            builder.UseSetting($"Llm:{key}", value);
        }

        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.ConfigureOpenTelemetryTracerProvider(t => t.AddProcessor(new SimpleActivityExportProcessor(Telemetry.SpanExporter)));
            services.ConfigureOpenTelemetryMeterProvider(m => m.AddInMemoryExporter(Telemetry.MetricSink));
            services.ConfigureOpenTelemetryLoggerProvider(l => l.AddProcessor(new SimpleLogRecordExportProcessor(Telemetry.LogExporter)));

            if (LlmSettings is null)
            {
                services.RemoveAll<AgentClients>();
                services.AddSingleton(_ => Agents ?? AgentClients.RulesOnly());
            }

            // Every Google call (Gmail API and OAuth) goes to the in-memory fake: tests never reach the network.
            services.AddHttpClient(MailInsights.Api.Accounts.MailProvidersSetup.GmailHttpClient)
                .ConfigurePrimaryHttpMessageHandler(() => new NonDisposing(Gmail));
            services.AddHttpClient(MailInsights.Mail.OAuthClient.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new NonDisposing(Gmail));

            if (Time is { } clock)
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton(clock);
            }

            if (MailSources is { } sources)
            {
                services.RemoveAll<IMailSourceFactory>();
                services.AddSingleton(sources);
            }

            TestServices?.Invoke(services);
        });
    }

    protected override Microsoft.Extensions.Hosting.IHost CreateHost(Microsoft.Extensions.Hosting.IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        if (SeedDemoCategories)
        {
            // The API migrated the database during startup; seed into that temporary database only.
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (!db.Categories.Any(c => !c.IsSystem))
            {
                if (SeedDemoRules)
                {
                    MailInsights.Data.Config.DemoConfigSeeder.SeedAsync(db, RepoPaths.DemoConfigFile, TimeProvider.System, CancellationToken.None).GetAwaiter().GetResult();
                }
                else
                {
                    DemoCategorySeeder.SeedDemoAsync(db, DateTime.UtcNow, CancellationToken.None).GetAwaiter().GetResult();
                }
            }
        }

        return host;
    }

    public AppDbContext CreateDbContext() => Services.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    public async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        using var scope = Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public async Task WithDbAsync(Func<AppDbContext, Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        using var scope = Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>POST /api/runs and wait until the run is Completed or Failed.</summary>
    public async Task<RunDto> RunAndWaitAsync(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        var response = await client.PostAsync(new Uri("/api/runs", UriKind.Relative), null);
        response.EnsureSuccessStatusCode();
        var accepted = await response.Content.ReadFromJsonAsync<RunAccepted>(Json);
        return await WaitAsync(client, accepted!.Id);
    }

    public static async Task<RunDto> WaitAsync(HttpClient client, Guid id)
    {
        ArgumentNullException.ThrowIfNull(client);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var run = await client.GetFromJsonAsync<RunDto>(new Uri($"/api/runs/{id}", UriKind.Relative), Json);
            if (run!.Status is RunStatus.Completed or RunStatus.Failed)
            {
                return run;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Run {id} still {run.Status}.");
            }

            await Task.Delay(50);
        }
    }

    /// <summary>The header the dashboard sends on every write (POST/PATCH); required by the API.</summary>
    public const string ClientHeader = "X-MailInsights-Client";

    /// <summary>Test clients act like the dashboard: they send the client header on every request.</summary>
    protected override void ConfigureClient(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        base.ConfigureClient(client);
        client.DefaultRequestHeaders.Add(ClientHeader, "dashboard");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            Gmail.Dispose();
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Folder, recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }
}
