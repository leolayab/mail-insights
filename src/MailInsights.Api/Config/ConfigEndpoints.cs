using System.Globalization;
using System.Text.Json;
using MailInsights.Data;
using MailInsights.Data.Config;
using Microsoft.AspNetCore.Http.HttpResults;

namespace MailInsights.Api.Config;

/// <summary>
/// Backup of the whole classification configuration (categories, rules, trusted senders, settings). The file is
/// personal data: it is meant for git-ignored *.mailinsights-config.json files only.
/// </summary>
public static partial class ConfigEndpoints
{
    public const string FileSuffix = ".mailinsights-config.json";

    public static IEndpointRouteBuilder MapConfigEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/config").WithTags("Configuration");
        group.MapGet("/export", ExportAsync)
            .WithSummary("Download categories, rules, trusted senders and settings as JSON (personal data: keep the file private).");
        group.MapPost("/import", ImportAsync)
            .WithSummary("Validate and import a configuration file in one transaction: mode=replace (the file becomes the configuration) or mode=merge (add and update only).");
        return app;
    }

    private static async Task<FileContentHttpResult> ExportAsync(ConfigTransfer transfer, TimeProvider time, ILoggerFactory loggers, CancellationToken ct)
    {
        var document = await transfer.ExportAsync(ct).ConfigureAwait(false);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, ConfigJson.Options);
        LogExported(loggers.CreateLogger(typeof(ConfigEndpoints)), document.Categories?.Count ?? 0);
        var name = "mailinsights-" + time.GetUtcNow().ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + FileSuffix;
        return TypedResults.File(bytes, "application/json", name);
    }

    private static async Task<Results<Ok<ImportSummary>, ValidationProblem>> ImportAsync(
        HttpRequest request,
        ConfigTransfer transfer,
        RuleConfigCache cache,
        ILoggerFactory loggers,
        string? mode,
        CancellationToken ct)
    {
        ImportMode? parsed = mode?.Trim().ToLowerInvariant() switch
        {
            "replace" => ImportMode.Replace,
            "merge" => ImportMode.Merge,
            _ => null,
        };
        if (parsed is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["mode"] = ["Must be replace or merge."] });
        }

        ConfigDocument? document;
        try
        {
            using var reader = new StreamReader(request.Body);
            document = ConfigJson.Parse(await reader.ReadToEndAsync(ct).ConfigureAwait(false));
        }
        catch (InvalidDataException ex)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["document"] = [ex.Message] });
        }

        var (summary, errors) = await transfer.ImportAsync(document, parsed.Value, ct).ConfigureAwait(false);
        if (summary is null)
        {
            return TypedResults.ValidationProblem(errors);
        }

        cache.Invalidate();
        LogImported(loggers.CreateLogger(typeof(ConfigEndpoints)), parsed.Value, summary.CategoriesCreated, summary.RulesCreated, summary.RulesDeleted);
        return TypedResults.Ok(summary);
    }

    // Counts only: never names or values.
    [LoggerMessage(Level = LogLevel.Information, Message = "Configuration exported ({Categories} categories)")]
    private static partial void LogExported(ILogger logger, int categories);

    [LoggerMessage(Level = LogLevel.Information, Message = "Configuration imported ({Mode}): {CategoriesCreated} categories created, {RulesCreated} rules created, {RulesDeleted} rules deleted")]
    private static partial void LogImported(ILogger logger, ImportMode mode, int categoriesCreated, int rulesCreated, int rulesDeleted);
}
