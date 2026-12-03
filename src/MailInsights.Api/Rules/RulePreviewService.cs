using MailInsights.Api.Accounts;
using MailInsights.Core;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Rules;
using MailInsights.Data;
using MailInsights.Data.Entities;
using MailInsights.Mail;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Api.Rules;

/// <summary>
/// "Test rules": runs the CURRENT rules over the emails of the latest completed run, read again from their mailbox.
/// Rules only: no model is called and nothing is written (bodies stay in memory for the request). Logs counts only.
/// </summary>
public sealed partial class RulePreviewService(
    AppDbContext db,
    AccountSources mailSources,
    MailProviderRegistry providers,
    RuleConfigCache cache,
    ILogger<RulePreviewService> logger)
{
    public const int MaxEmails = 50;

    public async Task<RulePreviewDto> PreviewAsync(CancellationToken ct)
    {
        var run = await db.Runs.AsNoTracking()
            .Where(r => r.Status == RunStatus.Completed && r.FinishedAt != null)
            .OrderByDescending(r => r.StartedAt)
            .Select(r => new { r.Id, r.StartedAt, FinishedAt = r.FinishedAt!.Value })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        if (run is null)
        {
            return new RulePreviewDto(null, 0, 0, []);
        }

        // The emails that run saved: classified while it ran (each email's ClassifiedAt is set by its run).
        var rows = await db.Classifications.AsNoTracking()
            .Where(c => c.ClassifiedAt >= run.StartedAt && c.ClassifiedAt <= run.FinishedAt)
            .OrderByDescending(c => c.Email!.ReceivedAt).ThenBy(c => c.EmailId)
            .Take(MaxEmails)
            .Select(c => new { c.EmailId, c.Email!.AccountId, c.CategoryId, c.Source, c.Email.ReceivedAt, c.Email.FromAddress, c.Email.Subject })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var categories = await db.LoadActiveSetAsync(ct).ConfigureAwait(false);
        var engine = new RuleEngine(await cache.GetAsync(db, ct).ConfigureAwait(false), categories, LogRegexTimeout);
        var accounts = await db.MailAccounts.AsNoTracking().ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);

        var items = new List<RulePreviewItem>();
        var skipped = 0;
        foreach (var group in rows.GroupBy(r => r.AccountId ?? MailAccount.DemoAccountId))
        {
            if (!accounts.TryGetValue(group.Key, out var account) || AccountReadiness.Problem(account, providers) is not null)
            {
                skipped += group.Count();
                continue;
            }

            IReadOnlyList<EmailMessage> messages;
            try
            {
                messages = await mailSources.Create(account).GetMessagesAsync(group.Select(r => r.EmailId).ToList(), ct).ConfigureAwait(false);
            }
            catch (MailConnectionExpiredException)
            {
                // Reported as skipped; the next run marks the connection expired (preview never writes).
                skipped += group.Count();
                continue;
            }

            var byId = messages.ToDictionary(m => m.Id, StringComparer.Ordinal);
            foreach (var row in group)
            {
                if (!byId.TryGetValue(row.EmailId, out var message))
                {
                    skipped++;
                    continue;
                }

                var result = engine.Classify(EmailCleaner.Clean(message));
                var byRulesBefore = row.Source == PipelineSources.Rules;
                var changed = result.CategoryId is { } now ? now != row.CategoryId || !byRulesBefore : byRulesBefore;
                items.Add(new RulePreviewItem(
                    row.EmailId,
                    new DateTimeOffset(DateTime.SpecifyKind(row.ReceivedAt, DateTimeKind.Utc)),
                    row.FromAddress,
                    row.Subject,
                    result.CategoryId,
                    Math.Round(result.Confidence, 4),
                    RuleEngine.RuleIds(result.MatchedRules).ToList(),
                    result.Suspicious,
                    row.CategoryId,
                    row.Source,
                    changed));
            }
        }

        LogPreview(run.Id, rows.Count, items.Count, skipped);
        return new RulePreviewDto(run.Id, rows.Count, skipped, items.OrderByDescending(i => i.ReceivedAt).ThenBy(i => i.EmailId, StringComparer.Ordinal).ToList());
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Rule preview over run {RunId}: {Requested} emails, {Scored} scored, {Skipped} skipped")]
    private partial void LogPreview(Guid runId, int requested, int scored, int skipped);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rule {RuleId}: the subject regex timed out and counted as no match")]
    private partial void LogRegexTimeout(int ruleId);
}
