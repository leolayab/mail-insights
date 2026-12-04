using System.Text.Json.Serialization;
using MailInsights.Agents;
using MailInsights.Api;
using MailInsights.Api.Accounts;
using MailInsights.Api.Categories;
using MailInsights.Api.Config;
using MailInsights.Api.Rules;
using MailInsights.Api.Backups;
using MailInsights.Api.Health;
using MailInsights.Api.Pipeline;
using MailInsights.Api.Review;
using MailInsights.Api.Runs;
using MailInsights.Api.Stats;
using MailInsights.Api.Telemetry;
using MailInsights.Data;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

var appOptions = builder.Configuration.GetSection(AppOptions.SectionName).Get<AppOptions>() ?? new AppOptions();
var configFolder = Path.GetFullPath(appOptions.ConfigFolder, builder.Environment.ContentRootPath);

// Prices per 1M tokens (section Evals:Pricing), shared with the evals runner; optional.
builder.Configuration.AddJsonFile(Path.Combine(configFolder, "pricing.json"), optional: true, reloadOnChange: false);
builder.Configuration.AddEnvironmentVariables();

builder.Services.Configure<AppOptions>(builder.Configuration.GetSection(AppOptions.SectionName));

// Traces, metrics and logs (OTLP export only when OTEL_EXPORTER_OTLP_ENDPOINT is set).
builder.AddMailInsightsTelemetry();
builder.Services.AddOptions<RunsOptions>()
    .Bind(builder.Configuration.GetSection(RunsOptions.SectionName))
    .Validate(o => o.MaxEmailsPerAccount is >= 1 and <= MailInsights.Core.MailLimits.MaxListLimit, "Runs:MaxEmailsPerAccount must be between 1 and 200.")
    .Validate(o => o.GmailInitialSinceDays is >= 1 and <= 3650, "Runs:GmailInitialSinceDays must be between 1 and 3650.")
    .ValidateOnStart();
builder.Services.Configure<MailOptions>(builder.Configuration.GetSection(MailOptions.SectionName));
builder.Services.Configure<DashboardOptions>(builder.Configuration.GetSection(DashboardOptions.SectionName));
builder.Services.Configure<PipelineOptions>(builder.Configuration.GetSection(PipelineOptions.SectionName));
builder.Services.Configure<PricingOptions>(builder.Configuration.GetSection(PricingOptions.SectionName));

// SQLite (WAL + busy timeout on every connection). Relative paths resolve from the content root.
builder.Services.Configure<DatabaseOptions>(builder.Configuration.GetSection(DatabaseOptions.SectionName));
builder.Services.AddMailInsightsData(sp => Path.GetFullPath(
    sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.Path,
    sp.GetRequiredService<IHostEnvironment>().ContentRootPath));

// Pipeline: rules, model clients (rules-only without Llm settings), a fresh read-only mail source per run.
builder.Services.AddSingleton(TimeProvider.System);
// Rules, trusted senders and settings live in the database; a shared cache is invalidated by every write.
builder.Services.AddSingleton<RuleConfigCache>();
builder.Services.AddScoped<MailInsights.Data.Config.ConfigTransfer>();
builder.Services.AddSingleton(sp => AgentClients.FromConfiguration(
    sp.GetRequiredService<IConfiguration>(),
    sp.GetRequiredService<ILoggerFactory>().CreateLogger<AgentClients>()));
builder.Services.AddSingleton<IMailSourceFactory, JsonFolderMailSourceFactory>();

// Mailboxes: one Strategy per provider (Json demo, Gmail); which accounts a run reads is data, set in Settings.
builder.AddMailProviders();
builder.Services.AddSingleton<PipelineFactory>();

// Runs: one at a time, processed in the background.
builder.Services.AddSingleton<RunIdentity>();
builder.Services.AddSingleton<RunQueue>();
builder.Services.AddSingleton<RunCoordinator>();
builder.Services.AddScoped<RunExecutor>();
builder.Services.AddHostedService<RunProcessor>();

// Backups: manual (Runs page) and before migrations; never during a run.
builder.Services.AddOptions<BackupOptions>()
    .Bind(builder.Configuration.GetSection(BackupOptions.SectionName))
    .Validate(o => o.RetentionDays is >= 1 and <= 3650, "Backup:RetentionDays must be between 1 and 3650.")
    .ValidateOnStart();
builder.Services.AddSingleton<BackupService>();

// Stats and review.
builder.Services.AddSingleton(sp => AppTime.ResolveZone(sp.GetRequiredService<IOptions<AppOptions>>().Value.TimeZone));
builder.Services.AddScoped<StatsService>();
builder.Services.AddScoped<ReviewService>();
builder.Services.AddScoped<CategoryService>();
builder.Services.AddScoped<RuleService>();
builder.Services.AddScoped<RulePreviewService>();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddCors();
builder.Services.AddOptions<Microsoft.AspNetCore.Cors.Infrastructure.CorsOptions>()
    .Configure<IOptions<DashboardOptions>>((cors, dashboard) => cors.AddDefaultPolicy(policy => policy
        .WithOrigins(dashboard.Value.Origin)
        .WithMethods("GET", "POST", "PATCH", "PUT", "DELETE")
        .WithHeaders("Content-Type", ClientHeader.Name)));

builder.Services.AddMailInsightsHealthChecks();

var app = builder.Build();
app.LogTelemetryStatus();
_ = app.Services.GetRequiredService<RunIdentity>();

await RunStartup.InitializeDatabaseAsync(app.Services, app.Lifetime.ApplicationStopping);

// Build the model clients now, so missing or invalid Llm settings are reported in the startup log, not on the first run.
_ = app.Services.GetRequiredService<AgentClients>();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseClientHeaderForWrites();

app.MapOpenApi();
app.MapMailInsightsHealthChecks();
app.MapRunEndpoints();
app.MapStatsEndpoints();
app.MapReviewEndpoints();
app.MapAccountEndpoints();
app.MapCategoryEndpoints();
app.MapRuleEndpoints();
app.MapConfigEndpoints();
app.MapBackupEndpoints();
app.MapGet("/api/settings", (IOptions<AppOptions> options) => TypedResults.Ok(new AppSettingsDto(options.Value.TimeZone)))
    .WithTags("Settings")
    .WithSummary("Settings the dashboard needs, such as the time zone that dates and presets use.");

await app.RunAsync();

// Exposes Program to WebApplicationFactory in integration tests.
public partial class Program;
