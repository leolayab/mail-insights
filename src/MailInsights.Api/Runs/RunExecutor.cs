using System.Diagnostics;
using MailInsights.Agents;
using MailInsights.Api.Pipeline;
using MailInsights.Core;
using MailInsights.Core.Pipeline;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MailInsights.Api.Runs;

/// <summary>
/// Executes one run: reads the emails after the watermark (oldest first, up to MaxEmailsPerRun), classifies them with
/// the pipeline, and saves each one in its own transaction while updating the run's live counters. The run is
/// Completed (and the watermark advances) only when every email was saved; otherwise it is Failed and the next run
/// retries the same emails. Logs run summaries only, never email content.
/// </summary>
public sealed partial class RunExecutor(
    IServiceScopeFactory scopes,
    AppDbContext db,
    IMailSourceFactory mailSources,
    PipelineFactory pipelines,
    AgentClients clients,
    IOptions<RunsOptions> runsOptions,
    IOptions<PricingOptions> pricing,
    TimeProvider time,
    TimeZoneInfo zone,
    ILogger<RunExecutor> logger)
{
    public const string CancelledMessage = "Cancelled";

    public async Task ExecuteAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.Runs.SingleOrDefaultAsync(r => r.Id == runId, ct).ConfigureAwait(false);
        if (run is not { Status: RunStatus.Queued })
        {
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        run.Status = RunStatus.Running;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        try
        {
            if (clients.ConfigurationError is { } configError)
            {
                throw new ModelSettingsException(configError);
            }

            await ProcessAsync(run, ct).ConfigureAwait(false);
            run.Status = RunStatus.Completed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            run.Status = RunStatus.Failed;
            run.ErrorMessage = CancelledMessage;
            run.ProcessedTo = null;
            run.ProcessedToEmailId = null;
        }
#pragma warning disable CA1031 // Any failure must mark the run Failed so the watermark does not advance.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            run.Status = RunStatus.Failed;
            run.ErrorMessage = SafeError(ex);
            run.ProcessedTo = null;
            run.ProcessedToEmailId = null;
        }

        run.FinishedAt = time.GetUtcNow().UtcDateTime;

        // The host may be stopping: the final status must still be written.
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        LogSummary(
            run.Id,
            run.Status,
            run.EmailsRead,
            run.EmailsProcessed,
            run.ByRules,
            run.ByLlm,
            run.InReview,
            run.InputTokens,
            run.OutputTokens,
            run.EstimatedCost,
            stopwatch.ElapsedMilliseconds);
    }

    private async Task ProcessAsync(PipelineRun run, CancellationToken ct)
    {
        var (since, after) = await WatermarkAsync(ct).ConfigureAwait(false);
        run.ProcessedFrom = (after?.ReceivedAt ?? since)?.UtcDateTime;

        var source = mailSources.Create();
        var pipeline = pipelines.Create(source);
        var max = Math.Min(pipelines.Options.MaxEmailsPerRun, MailLimits.MaxListLimit);
        var pageSize = Math.Clamp(runsOptions.Value.PageSize, 1, MailLimits.MaxListLimit);

        // Read: page oldest first after the watermark until there are no more emails or the cap is reached.
        var messages = new List<EmailMessage>();
        var cursor = after;
        while (messages.Count < max)
        {
            var page = await source.ListMessagesAfterAsync(since, cursor, Math.Min(pageSize, max - messages.Count), ct).ConfigureAwait(false);
            if (page.Count == 0)
            {
                break;
            }

            foreach (var summary in page)
            {
                var message = await source.GetMessageAsync(summary.Id, ct).ConfigureAwait(false);
                if (message is null)
                {
                    LogMissing(run.Id, summary.Id);
                    continue;
                }

                messages.Add(message);
            }

            cursor = MailCursor.Of(page[^1]);
            run.EmailsRead = messages.Count;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        // Process and save one at a time; each save is its own transaction in its own context.
        var context = new SaveContext(time.GetUtcNow().UtcDateTime, PromptHash.PipelineVersion(), clients.AgentModels);
        var byId = messages.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var cost = 0m;
        var costKnown = true;
        MailCursor? last = after;
        await foreach (var result in pipeline.ProcessStreamAsync(messages, ct).ConfigureAwait(false))
        {
            var message = byId[result.EmailId];
            SaveOutcome outcome;
            using (var scope = scopes.CreateScope())
            {
                var writer = new EmailResultWriter(scope.ServiceProvider.GetRequiredService<AppDbContext>());
                outcome = await writer.SaveAsync(message, result, context, ct).ConfigureAwait(false);
            }

            run.EmailsProcessed++;
            if (result.Source == PipelineSources.Llm)
            {
                run.ByLlm++;
            }
            else
            {
                run.ByRules++;
            }

            if (outcome.NeedsReview)
            {
                run.InReview++;
            }

            foreach (var call in result.AgentCalls ?? [])
            {
                var input = call.Tokens?.InputTokens ?? 0;
                var output = call.Tokens?.OutputTokens ?? 0;
                run.InputTokens += input;
                run.OutputTokens += output;
                var callCost = pricing.Value.CostOf(clients.AgentModels.GetValueOrDefault(call.Agent), input, output);
                costKnown &= callCost is not null || (input == 0 && output == 0);
                cost += callCost ?? 0m;
            }

            run.EstimatedCost = costKnown ? cost : null;
            last = new MailCursor(message.ReceivedAt, message.Id);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        // Every email was saved: advance the watermark (or keep the previous one when nothing was new).
        run.ProcessedTo = last?.ReceivedAt.UtcDateTime;
        run.ProcessedToEmailId = last?.Id;
        if (run.ProcessedTo is null && since is { } floor)
        {
            run.ProcessedTo = floor.UtcDateTime;
        }
    }

    /// <summary>
    /// Runs:InitialSince is always the lower bound. The cursor is the last email saved by the latest Completed run
    /// that saved any; on the very first run there is none.
    /// </summary>
    private async Task<(DateTimeOffset? Since, MailCursor? After)> WatermarkAsync(CancellationToken ct)
    {
        var last = await db.Runs
            .Where(r => r.Status == RunStatus.Completed && r.ProcessedToEmailId != null)
            .OrderByDescending(r => r.ProcessedTo)
            .ThenByDescending(r => r.FinishedAt)
            .Select(r => new { r.ProcessedTo, r.ProcessedToEmailId })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        DateTimeOffset? since = null;
        if (runsOptions.Value.InitialSince is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text))
        {
            if (!AppTime.TryParseInstant(text, zone, out var parsed))
            {
                throw new InvalidOperationException($"Runs:InitialSince '{text}' is not a valid date (use yyyy-MM-dd).");
            }

            since = parsed;
        }

        var after = last is { ProcessedTo: { } to, ProcessedToEmailId: { } id }
            ? new MailCursor(new DateTimeOffset(to, TimeSpan.Zero), id)
            : null;
        return (since, after);
    }

    /// <summary>Exception type and message only (never email content), capped in length.</summary>
    private static string SafeError(Exception ex)
    {
        if (ex is ModelSettingsException)
        {
            return Cap("Invalid model settings: " + ex.Message);
        }

        return Cap($"{ex.GetType().Name}: {ex.Message}");
    }

    private static string Cap(string text) => text.Length <= 500 ? text : text[..500];

    /// <summary>The Llm settings were rejected at startup; the run does not start.</summary>
    private sealed class ModelSettingsException(string message) : Exception(message);

    [LoggerMessage(Level = LogLevel.Information, Message = "Run {RunId} {Status}: read {Read}, processed {Processed} (rules {ByRules}, llm {ByLlm}), review {InReview}, tokens in {InputTokens} out {OutputTokens}, cost {Cost}, {DurationMs} ms")]
    private partial void LogSummary(Guid runId, RunStatus status, int read, int processed, int byRules, int byLlm, int inReview, long inputTokens, long outputTokens, decimal? cost, long durationMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId}: email {EmailId} was listed but could not be read; skipped")]
    private partial void LogMissing(Guid runId, string emailId);
}
