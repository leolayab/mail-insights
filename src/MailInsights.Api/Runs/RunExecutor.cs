using System.Diagnostics;
using MailInsights.Agents;
using MailInsights.Agents.Telemetry;
using MailInsights.Api.Accounts;
using MailInsights.Api.Categories;
using MailInsights.Api.Pipeline;
using MailInsights.Core;
using MailInsights.Core.Categories;
using MailInsights.Core.Pipeline;
using MailInsights.Data;
using MailInsights.Data.Entities;
using MailInsights.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MailInsights.Api.Runs;

/// <summary>
/// Executes one run. NewEmails: for each enabled mailbox, reads the emails after that mailbox's watermark (oldest first,
/// up to Runs:MaxEmailsPerAccount), classifies them with the pipeline, and saves each one in its own transaction while
/// updating the run's live counters. A mailbox's watermark advances only when all its emails were saved; otherwise its
/// row is Failed and the next run retries the same emails. ReprocessReview: sends the emails still waiting for review back through the pipeline and
/// updates them in place, without touching the watermark. Logs run summaries only, never email content.
/// </summary>
public sealed partial class RunExecutor(
    IServiceScopeFactory scopes,
    AppDbContext db,
    AccountSources mailSources,
    MailProviderRegistry providers,
    PipelineFactory pipelines,
    AgentClients clients,
    IOptions<RunsOptions> runsOptions,
    IOptions<PricingOptions> pricing,
    TimeProvider time,
    TimeZoneInfo zone,
    ILogger<RunExecutor> logger)
{
    public const string CancelledMessage = "Cancelled";

    /// <summary>The active categories, snapshotted when the run starts: edits during the run apply to the next one.</summary>
    private CategorySet _categories = null!;

    public Task ExecuteAsync(Guid runId, CancellationToken ct) => ExecuteAsync(runId, default, ct);

    /// <param name="requestedBy">Trace context of the request that queued the run; pipeline.run links to it.</param>
    public async Task ExecuteAsync(Guid runId, ActivityContext requestedBy, CancellationToken ct)
    {
        var run = await db.Runs.SingleOrDefaultAsync(r => r.Id == runId, ct).ConfigureAwait(false);
        if (run is not { Status: RunStatus.Queued })
        {
            return;
        }

        // A run is its own trace (the request that queued it has already returned), linked to that request.
        var previous = Activity.Current;
        Activity.Current = null;
        using var span = PipelineTelemetry.Source.StartActivity(
            PipelineTelemetry.Spans.Run,
            ActivityKind.Internal,
            parentContext: default,
            links: requestedBy == default ? null : [new ActivityLink(requestedBy)]);
        try
        {
            var triggeredBy = run.TriggeredBy ?? RunIdentity.DefaultUser;
            using var context = TelemetryContext.BeginRun(new RunTelemetry(run.Id.ToString(), triggeredBy));
            span?.SetTag(PipelineTelemetry.Tags.RunId, run.Id.ToString());
            span?.SetTag(PipelineTelemetry.Tags.RunKind, run.Kind.ToString());
            span?.SetTag(PipelineTelemetry.Tags.TriggerSource, (run.TriggerSource ?? TriggerSource.Api).ToString());
            span?.SetTag(PipelineTelemetry.Tags.TriggeredBy, triggeredBy);
            run.TraceId = span?.TraceId.ToHexString();
            await RunTracedAsync(run, span, ct).ConfigureAwait(false);
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    private async Task RunTracedAsync(PipelineRun run, Activity? span, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        run.Status = RunStatus.Running;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        try
        {
            if (clients.ConfigurationError is { } configError)
            {
                throw new ModelSettingsException(configError);
            }

            // Checked again here (the endpoint checks first): categories may have been archived while it was queued.
            _categories = await db.LoadActiveSetAsync(ct).ConfigureAwait(false);
            if (!_categories.HasUserCategories)
            {
                throw new NoCategoriesException(CategoryService.RunBlockedMessage);
            }

            if (run.Kind == RunKind.ReprocessReview)
            {
                await ReprocessReviewAsync(run, ct).ConfigureAwait(false);
            }
            else
            {
                await ProcessAsync(run, ct).ConfigureAwait(false);
            }

            run.Status = RunStatus.Completed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            run.Status = RunStatus.Failed;
            run.ErrorMessage = CancelledMessage;
            run.ProcessedTo = null;
            run.ProcessedToEmailId = null;
            PipelineTelemetry.RecordFailure(span, CancelledMessage);
        }
#pragma warning disable CA1031 // Any failure must mark the run Failed so the watermark does not advance.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            run.Status = RunStatus.Failed;
            run.ErrorMessage = SafeError(ex);
            run.ProcessedTo = null;
            run.ProcessedToEmailId = null;
            PipelineTelemetry.RecordFailure(span, ex);
        }

        run.FinishedAt = time.GetUtcNow().UtcDateTime;

        // The host may be stopping: the final status must still be written.
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        span?.SetTag(PipelineTelemetry.Tags.EmailsRead, run.EmailsRead);
        span?.SetTag(PipelineTelemetry.Tags.EmailsProcessed, run.EmailsProcessed);
        span?.SetTag(PipelineTelemetry.Tags.Status, run.Status.ToString());
        PipelineTelemetry.RunDuration.Record(
            stopwatch.Elapsed.TotalSeconds,
            new KeyValuePair<string, object?>(PipelineTelemetry.Tags.Status, run.Status.ToString()),
            new KeyValuePair<string, object?>(PipelineTelemetry.Tags.RunKind, run.Kind.ToString()));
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

    /// <summary>
    /// Reads every enabled mailbox in turn (the demo mailbox first, then the others by provider), each from its own
    /// watermark. One mailbox failing (expired connection, provider down) does not stop the others: its row is Failed
    /// and its watermark stays, the rest advance. The run is Completed only when every mailbox completed.
    /// </summary>
    private async Task ProcessAsync(PipelineRun run, CancellationToken ct)
    {
        var accounts = await db.MailAccounts
            .Where(a => a.Enabled)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        accounts = accounts.OrderByDescending(a => a.IsDemo).ThenBy(a => a.Provider, StringComparer.Ordinal).ThenBy(a => a.CreatedAt).ToList();
        if (accounts.Count == 0)
        {
            throw new NoMailboxException("No mailbox is enabled: enable one in Settings.");
        }

        var failures = new List<string>();
        foreach (var account in accounts)
        {
            var row = new PipelineRunAccount
            {
                Id = Guid.NewGuid(),
                RunId = run.Id,
                AccountId = account.Id,
                Provider = account.Provider,
                Status = RunStatus.Running,
            };
            db.RunAccounts.Add(row);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            try
            {
                if (AccountReadiness.Problem(account, providers) is { } problem)
                {
                    throw new AccountNotReadyException(problem);
                }

                await ProcessAccountAsync(run, row, account, ct).ConfigureAwait(false);
                row.Status = RunStatus.Completed;
                account.LastSuccessfulReadAt = time.GetUtcNow().UtcDateTime;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                FailAccount(row, CancelledMessage);
                throw;
            }
#pragma warning disable CA1031 // One mailbox failing must not stop the others.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                if (ex is MailConnectionExpiredException)
                {
                    account.ExpiredAt = time.GetUtcNow().UtcDateTime;
                    mailSources.Forget(account.Id);
                }

                FailAccount(row, SafeError(ex));
                failures.Add(accounts.Count == 1 ? row.ErrorMessage! : $"{Label(account)}: {row.ErrorMessage}");
                LogAccountFailed(run.Id, account.Id, account.Provider, ex.GetType().Name);
            }
            finally
            {
                row.FinishedAt = time.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        run.ProcessedFrom = run.Accounts.Select(a => a.ProcessedFrom).Where(d => d is not null).Min();
        var latest = run.Accounts
            .Where(a => a.ProcessedTo is not null)
            .OrderByDescending(a => a.ProcessedTo)
            .FirstOrDefault();
        run.ProcessedTo = latest?.ProcessedTo;
        run.ProcessedToEmailId = latest?.ProcessedToEmailId;
        if (failures.Count > 0)
        {
            throw new AccountsFailedException(string.Join("; ", failures));
        }
    }

    private static void FailAccount(PipelineRunAccount row, string message)
    {
        row.Status = RunStatus.Failed;
        row.ErrorMessage = Cap(message);
        row.ProcessedTo = null;
        row.ProcessedToEmailId = null;
    }

    /// <summary>Provider and masked address, e.g. "Gmail l***@gmail.com" (never the full address).</summary>
    private string Label(MailAccount account) =>
        account.IsDemo ? "Demo mailbox" : $"{(providers.TryGet(account.Provider, out var p) ? p.DisplayName : account.Provider)} {account.DisplayName}";

    private async Task ProcessAccountAsync(PipelineRun run, PipelineRunAccount row, MailAccount account, CancellationToken ct)
    {
        var provider = mailSources.ProviderOf(account);
        var (since, after) = await WatermarkAsync(account, provider, ct).ConfigureAwait(false);
        row.ProcessedFrom = (after?.ReceivedAt ?? since)?.UtcDateTime;

        var source = mailSources.Create(account);
        var pipeline = pipelines.Create(source, _categories, account.IsDemo);
        var max = runsOptions.Value.MaxEmailsPerAccount;
        var pageSize = Math.Clamp(runsOptions.Value.PageSize, 1, MailLimits.MaxListLimit);

        // With an overlap (Gmail) the first page starts a little before the watermark, so mail the provider indexed
        // late is still read; emails from that window that are already saved are skipped by id.
        var overlap = after is not null && provider.WatermarkOverlap > TimeSpan.Zero;
        var floor = overlap ? after!.ReceivedAt - provider.WatermarkOverlap : since;
        var cursor = overlap ? null : after;

        // Read: page oldest first until there are no more emails or the per-account cap is reached.
        var messages = new List<EmailMessage>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var readBefore = run.EmailsRead;
        while (messages.Count < max)
        {
            var page = await source.ListMessagesAfterAsync(floor, cursor, Math.Min(pageSize, max - messages.Count), ct).ConfigureAwait(false);
            if (page.Count == 0)
            {
                break;
            }

            cursor = MailCursor.Of(page[^1]);
            var wanted = page.Where(s => seen.Add(s.Id)).ToList();
            if (overlap)
            {
                wanted = await SkipAlreadySavedAsync(wanted, after!, ct).ConfigureAwait(false);
            }

            var ids = wanted.Select(s => s.Id).ToList();
            var fetched = await source.GetMessagesAsync(ids, ct).ConfigureAwait(false);
            foreach (var missing in ids.Except(fetched.Select(m => m.Id), StringComparer.Ordinal))
            {
                LogMissing(run.Id, missing);
            }

            messages.AddRange(fetched.Take(max - messages.Count));
            row.EmailsRead = messages.Count;
            run.EmailsRead = readBefore + messages.Count;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        var saved = await SaveAllAsync(run, row, pipeline, messages, _ => account.Id, ct).ConfigureAwait(false);

        // Every email was saved: advance this account's watermark (never backwards), or keep it when nothing was new.
        var last = Latest(saved, after);
        row.ProcessedTo = last?.ReceivedAt.UtcDateTime;
        row.ProcessedToEmailId = last?.Id;
        if (row.ProcessedTo is null && since is { } start)
        {
            row.ProcessedTo = start.UtcDateTime;
        }
    }

    private static MailCursor? Latest(MailCursor? a, MailCursor? b) =>
        a is null ? b : b is null ? a : b.IsBefore(a.ReceivedAt, a.Id) ? a : b;

    /// <summary>Drops the overlap window's emails (at or before the watermark) that are already saved.</summary>
    private async Task<List<EmailSummary>> SkipAlreadySavedAsync(List<EmailSummary> page, MailCursor watermark, CancellationToken ct)
    {
        var old = page.Where(s => !watermark.IsBefore(s.ReceivedAt, s.Id)).Select(s => s.Id).ToList();
        if (old.Count == 0)
        {
            return page;
        }

        var saved = await db.Emails.Where(e => old.Contains(e.Id)).Select(e => e.Id).ToListAsync(ct).ConfigureAwait(false);
        return page.Where(s => !saved.Contains(s.Id, StringComparer.Ordinal)).ToList();
    }

    /// <summary>
    /// Processes the messages through the pipeline and saves them one at a time (each in its own transaction and
    /// context), updating the run's live counters after every email. Returns the latest email saved.
    /// </summary>
    private async Task<MailCursor?> SaveAllAsync(
        PipelineRun run,
        PipelineRunAccount? row,
        EmailPipeline pipeline,
        IReadOnlyList<EmailMessage> messages,
        Func<string, Guid?> accountOf,
        CancellationToken ct)
    {
        // Process and save one at a time; each save is its own transaction in its own context.
        var classifiedAt = time.GetUtcNow().UtcDateTime;
        var promptVersion = PromptHash.PipelineVersion(_categories);
        var byId = messages.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var cost = run.EstimatedCost ?? 0m;
        var costKnown = run.EmailsProcessed == 0 || run.EstimatedCost is not null;
        MailCursor? last = null;
        async Task<SavedReview?> SaveAsync(PipelineResult result, CancellationToken token)
        {
            var message = byId[result.EmailId];
            var context = new SaveContext(classifiedAt, promptVersion, clients.AgentModels) { AccountId = accountOf(message.Id) };
            SaveOutcome outcome;
            using (var scope = scopes.CreateScope())
            {
                var writer = new EmailResultWriter(scope.ServiceProvider.GetRequiredService<AppDbContext>());
                outcome = await writer.SaveAsync(message, result, context, token).ConfigureAwait(false);
            }

            run.EmailsProcessed++;
            if (row is not null)
            {
                row.EmailsProcessed++;
            }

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
            last = Latest(last, new MailCursor(message.ReceivedAt, message.Id));
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return outcome.ToSavedReview();
        }

        // Each email is saved inside its email.process span (as email.save), one transaction per email.
        await foreach (var _ in pipeline.ProcessStreamAsync(messages, ct, SaveAsync).ConfigureAwait(false))
        {
        }

        return last;
    }

    /// <summary>
    /// Sends the emails still Pending in the review queue (oldest first, up to MaxEmailsPerAccount per mailbox) back
    /// through the pipeline, each read from the mailbox it came from. Mailboxes that cannot be read now are skipped.
    /// Approved, corrected and rejected emails are never read; no watermark is touched.
    /// </summary>
    private async Task ReprocessReviewAsync(PipelineRun run, CancellationToken ct)
    {
        var max = runsOptions.Value.MaxEmailsPerAccount;
        var pending = await db.Classifications
            .Where(c => c.ReviewStatus == ReviewStatus.Pending)
            .OrderBy(c => c.Email!.ReceivedAt).ThenBy(c => c.EmailId)
            .Select(c => new { c.EmailId, c.Email!.AccountId })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var accounts = await db.MailAccounts.ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
        var messages = new List<EmailMessage>();
        var accountOfEmail = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var demoEmails = new HashSet<string>(StringComparer.Ordinal);
        IMailSource? anySource = null;
        foreach (var group in pending.GroupBy(p => p.AccountId ?? MailAccount.DemoAccountId))
        {
            if (!accounts.TryGetValue(group.Key, out var account) || AccountReadiness.Problem(account, providers) is not null)
            {
                LogReprocessSkipped(run.Id, group.Key, group.Count());
                continue;
            }

            var source = mailSources.Create(account);
            anySource ??= source;
            var ids = group.Select(g => g.EmailId).Take(max).ToList();
            IReadOnlyList<EmailMessage> fetched;
            try
            {
                fetched = await source.GetMessagesAsync(ids, ct).ConfigureAwait(false);
            }
            catch (MailConnectionExpiredException)
            {
                account.ExpiredAt = time.GetUtcNow().UtcDateTime;
                mailSources.Forget(account.Id);
                LogReprocessSkipped(run.Id, group.Key, ids.Count);
                continue;
            }

            foreach (var missing in ids.Except(fetched.Select(m => m.Id), StringComparer.Ordinal))
            {
                LogMissing(run.Id, missing);
            }

            foreach (var message in fetched)
            {
                accountOfEmail[message.Id] = account.Id;
                if (account.IsDemo)
                {
                    demoEmails.Add(message.Id);
                }
            }

            messages.AddRange(fetched);
        }

        run.EmailsRead = messages.Count;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        if (anySource is null)
        {
            return;
        }

        // Demo rules apply only to the demo mailbox's emails (see PipelineFactory.Create), so each group gets its pipeline.
        foreach (var demo in new[] { true, false })
        {
            var group = messages.Where(m => demoEmails.Contains(m.Id) == demo).ToList();
            if (group.Count > 0)
            {
                await SaveAllAsync(run, null, pipelines.Create(anySource, _categories, demo), group, id => accountOfEmail.GetValueOrDefault(id), ct)
                    .ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// This account's watermark: the last email saved by its latest Completed read. Json: Runs:InitialSince is always
    /// the lower bound. Other providers: the first read looks back InitialLookbackDays (Runs:GmailInitialSinceDays);
    /// after a read that saved nothing, the floor it used is kept.
    /// </summary>
    private async Task<(DateTimeOffset? Since, MailCursor? After)> WatermarkAsync(MailAccount account, IMailProvider provider, CancellationToken ct)
    {
        var completed = db.RunAccounts.Where(r => r.AccountId == account.Id && r.Status == RunStatus.Completed);
        var last = await completed
            .Where(r => r.ProcessedToEmailId != null)
            .OrderByDescending(r => r.ProcessedTo)
            .ThenByDescending(r => r.FinishedAt)
            .Select(r => new { r.ProcessedTo, r.ProcessedToEmailId })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        var after = last is { ProcessedTo: { } to, ProcessedToEmailId: { } id }
            ? new MailCursor(new DateTimeOffset(to, TimeSpan.Zero), id)
            : null;

        if (provider.InitialLookbackDays is not { } days)
        {
            return (InitialSince(), after);
        }

        if (after is not null)
        {
            return (null, after);
        }

        var floor = await completed
            .Where(r => r.ProcessedTo != null)
            .OrderByDescending(r => r.ProcessedTo)
            .Select(r => r.ProcessedTo)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        return (floor is { } f ? new DateTimeOffset(f, TimeSpan.Zero) : time.GetUtcNow() - TimeSpan.FromDays(days), null);
    }

    private DateTimeOffset? InitialSince()
    {
        if (runsOptions.Value.InitialSince is not { Length: > 0 } text || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return AppTime.TryParseInstant(text, zone, out var parsed)
            ? parsed
            : throw new InvalidOperationException($"Runs:InitialSince '{text}' is not a valid date (use yyyy-MM-dd).");
    }

    /// <summary>Exception type and message only (never email content), capped in length.</summary>
    private static string SafeError(Exception ex)
    {
        if (ex is ModelSettingsException)
        {
            return Cap("Invalid model settings: " + ex.Message);
        }

        // Messages we wrote ourselves, shown as is (e.g. "Gmail connection expired, reconnect from Settings").
        if (ex is MailConnectionExpiredException or MailListingTooLargeException or AccountNotReadyException or AccountsFailedException or NoMailboxException or NoCategoriesException)
        {
            return Cap(ex.Message);
        }

        return Cap($"{ex.GetType().Name}: {ex.Message}");
    }

    private static string Cap(string text) => text.Length <= 500 ? text : text[..500];

    /// <summary>The Llm settings were rejected at startup; the run does not start.</summary>
    private sealed class ModelSettingsException(string message) : Exception(message);

    /// <summary>The account cannot be read (disconnected, expired, provider not configured).</summary>
    private sealed class AccountNotReadyException(string message) : Exception(message);

    /// <summary>At least one account failed; the message lists them.</summary>
    private sealed class AccountsFailedException(string message) : Exception(message);

    private sealed class NoMailboxException(string message) : Exception(message);

    /// <summary>Only Other is active: there is nothing to classify into.</summary>
    private sealed class NoCategoriesException(string message) : Exception(message);

    [LoggerMessage(Level = LogLevel.Information, Message = "Run {RunId} {Status}: read {Read}, processed {Processed} (rules {ByRules}, llm {ByLlm}), review {InReview}, tokens in {InputTokens} out {OutputTokens}, cost {Cost}, {DurationMs} ms")]
    private partial void LogSummary(Guid runId, RunStatus status, int read, int processed, int byRules, int byLlm, int inReview, long inputTokens, long outputTokens, decimal? cost, long durationMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId}: account {AccountId} ({Provider}) failed: {ErrorType}")]
    private partial void LogAccountFailed(Guid runId, Guid accountId, string provider, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId}: {Count} review email(s) of account {AccountId} skipped (mailbox not readable now)")]
    private partial void LogReprocessSkipped(Guid runId, Guid accountId, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId}: email {EmailId} was listed but could not be read; skipped")]
    private partial void LogMissing(Guid runId, string emailId);
}
