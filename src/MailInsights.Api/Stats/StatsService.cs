using System.Globalization;
using MailInsights.Core;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Api.Stats;

/// <summary>
/// Read-only aggregates. The trusted-data rule lives here: only rows accepted by validation or approved/corrected by
/// a person count; Pending and Rejected never do, and duplicate orders never do. Amounts are summed in C# per
/// currency (minor units) and never converted.
/// </summary>
public sealed class StatsService(AppDbContext db, TimeZoneInfo zone)
{
    private static readonly ReviewStatus[] Trusted = [ReviewStatus.NotRequired, ReviewStatus.Approved, ReviewStatus.Corrected];

    private IQueryable<Email> Emails(ParsedFilter f)
    {
        var q = db.Emails.AsNoTracking().Where(e => e.Classification != null);
        if (f.AccountId is { } account)
        {
            q = account == MailAccount.DemoAccountId
                ? q.Where(e => e.AccountId == account || e.AccountId == null)
                : q.Where(e => e.AccountId == account);
        }
        if (f.FromUtc is { } from)
        {
            q = q.Where(e => e.ReceivedAt >= from);
        }

        if (f.ToUtcExclusive is { } to)
        {
            q = q.Where(e => e.ReceivedAt < to);
        }

        if (f.SenderAddress is { } address)
        {
            q = q.Where(e => e.FromAddress == address);
        }

        if (f.SenderDomain is { } domain)
        {
            var suffix = "." + domain;
            q = q.Where(e => e.FromDomain == domain || e.FromDomain.EndsWith(suffix));
        }

        if (f.Category is { } category)
        {
            q = q.Where(e => e.Classification!.Category == category);
        }

        return q;
    }

    private IQueryable<Email> TrustedEmails(ParsedFilter f) =>
        Emails(f).Where(e => Trusted.Contains(e.Classification!.ReviewStatus));

    /// <summary>Trusted, complete, non-duplicate purchases in the filter.</summary>
    private async Task<List<PurchaseRow>> PurchasesAsync(ParsedFilter f, CancellationToken ct)
    {
        var q = TrustedEmails(f).Where(e =>
            e.Classification!.Category == EmailCategory.Purchases
            && e.Purchase != null
            && !e.Purchase.IsDuplicate
            && e.Purchase.AmountMinor != null
            && e.Purchase.Currency != null
            && e.Purchase.Date != null);
        if (f.Currency is { } currency)
        {
            q = q.Where(e => e.Purchase!.Currency == currency);
        }

        return await q
            .Select(e => new PurchaseRow(e.Purchase!.Merchant ?? "(unknown)", e.Purchase.AmountMinor!.Value, e.Purchase.Currency!, e.Purchase.Date!.Value))
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<SummaryDto> SummaryAsync(ParsedFilter f, CancellationToken ct)
    {
        var rows = await Emails(f)
            .Select(e => new { e.Classification!.Category, e.Classification.Source, e.Classification.ReviewStatus })
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var trusted = rows.Where(r => Trusted.Contains(r.ReviewStatus)).ToList();
        var total = rows.Count;
        var inReview = rows.Count(r => r.ReviewStatus == ReviewStatus.Pending);

        var categories = Enum.GetValues<EmailCategory>()
            .Select(c => new CategoryCount(c, trusted.Count(r => r.Category == c)))
            .ToList();

        var totals = (await PurchasesAsync(f, ct).ConfigureAwait(false))
            .GroupBy(p => p.Currency, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new CurrencyTotal(g.Key, g.Sum(p => p.AmountMinor), g.Count()))
            .ToList();

        return new SummaryDto(
            total,
            trusted.Count,
            inReview,
            rows.Count(r => r.ReviewStatus == ReviewStatus.Rejected),
            Percent(rows.Count(r => r.Source == "Rules"), total),
            Percent(rows.Count(r => r.Source == "Llm"), total),
            Percent(inReview, total),
            categories,
            totals);
    }

    public async Task<List<DayTotal>> PurchasesByDayAsync(ParsedFilter f, CancellationToken ct) =>
        (await PurchasesAsync(f, ct).ConfigureAwait(false))
            .GroupBy(p => (p.Date, p.Currency))
            .OrderBy(g => g.Key.Date).ThenBy(g => g.Key.Currency, StringComparer.Ordinal)
            .Select(g => new DayTotal(g.Key.Date, g.Key.Currency, g.Sum(p => p.AmountMinor), g.Count()))
            .ToList();

    public async Task<List<MonthTotal>> PurchasesByMonthAsync(ParsedFilter f, CancellationToken ct) =>
        (await PurchasesAsync(f, ct).ConfigureAwait(false))
            .GroupBy(p => (Month: Month(p.Date), p.Currency))
            .OrderBy(g => g.Key.Month, StringComparer.Ordinal).ThenBy(g => g.Key.Currency, StringComparer.Ordinal)
            .Select(g => new MonthTotal(g.Key.Month, g.Key.Currency, g.Sum(p => p.AmountMinor), g.Count()))
            .ToList();

    public async Task<List<MerchantTotal>> TopMerchantsAsync(ParsedFilter f, int limit, CancellationToken ct) =>
        (await PurchasesAsync(f, ct).ConfigureAwait(false))
            .GroupBy(p => (Merchant: p.Merchant.ToUpperInvariant(), p.Currency))
            .Select(g => new MerchantTotal(g.First().Merchant, g.Key.Currency, g.Sum(p => p.AmountMinor), g.Count()))
            .OrderBy(m => m.Currency, StringComparer.Ordinal)
            .ThenByDescending(m => m.AmountMinor)
            .ThenBy(m => m.Merchant, StringComparer.OrdinalIgnoreCase)
            .GroupBy(m => m.Currency, StringComparer.Ordinal)
            .SelectMany(g => g.Take(limit))
            .ToList();

    public async Task<List<EducationMonth>> EducationByMonthAsync(ParsedFilter f, CancellationToken ct)
    {
        if (f.Category is { } c && c != EmailCategory.Education)
        {
            return [];
        }

        var rows = await TrustedEmails(f)
            .Where(e => e.Classification!.Category == EmailCategory.Education)
            .Select(e => new { e.ReceivedAt, e.FromAddress, e.FromName })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rows
            .GroupBy(r => LocalMonth(r.ReceivedAt), StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new EducationMonth(
                g.Key,
                g.Count(),
                g.GroupBy(r => r.FromAddress, StringComparer.Ordinal)
                    .Select(s => new SenderCount(s.Key, s.First().FromName, s.Count()))
                    .OrderByDescending(s => s.Count).ThenBy(s => s.Sender, StringComparer.Ordinal)
                    .ToList()))
            .ToList();
    }

    public async Task<List<SenderCount>> AdsBySenderAsync(ParsedFilter f, int limit, CancellationToken ct)
    {
        if (f.Category is { } c && c != EmailCategory.Advertising)
        {
            return [];
        }

        var rows = await TrustedEmails(f)
            .Where(e => e.Classification!.Category == EmailCategory.Advertising)
            .Select(e => new { e.FromAddress, e.FromName })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rows
            .GroupBy(r => r.FromAddress, StringComparer.Ordinal)
            .Select(g => new SenderCount(g.Key, g.First().FromName, g.Count()))
            .OrderByDescending(s => s.Count).ThenBy(s => s.Sender, StringComparer.Ordinal)
            .Take(limit)
            .ToList();
    }

    public async Task<List<StatementItem>> StatementsAsync(ParsedFilter f, CancellationToken ct)
    {
        var q = TrustedEmails(f).Where(e => e.Classification!.Category == EmailCategory.Financial && e.Statement != null);
        if (f.Currency is { } currency)
        {
            q = q.Where(e => e.Statement!.Currency == currency);
        }

        var rows = await q
            .OrderByDescending(e => e.ReceivedAt)
            .Select(e => new { e.Id, e.ReceivedAt, e.Statement!.Institution, e.Statement.Type, e.Statement.Period, e.Statement.AmountMinor, e.Statement.Currency })
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return rows.Select(r => new StatementItem(r.Id, Utc(r.ReceivedAt), r.Institution, r.Type, r.Period, r.AmountMinor, r.Currency)).ToList();
    }

    public async Task<EmailPage> EmailsAsync(ParsedFilter f, int page, int pageSize, ReviewStatus? status, CancellationToken ct)
    {
        var q = Emails(f);
        if (status is { } s)
        {
            q = q.Where(e => e.Classification!.ReviewStatus == s);
        }

        if (f.Currency is { } currency)
        {
            q = q.Where(e => (e.Purchase != null && e.Purchase.Currency == currency) || (e.Statement != null && e.Statement.Currency == currency));
        }

        var total = await q.CountAsync(ct).ConfigureAwait(false);
        var rows = await q
            .OrderByDescending(e => e.ReceivedAt).ThenBy(e => e.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(e => new
            {
                e.Id,
                e.ReceivedAt,
                e.FromName,
                e.FromAddress,
                e.Subject,
                e.Classification!.Category,
                e.Classification.Source,
                e.Classification.ReviewStatus,
                e.Classification.ClassifiedAt,
                PurchaseAmount = e.Purchase != null ? e.Purchase.AmountMinor : null,
                PurchaseCurrency = e.Purchase != null ? e.Purchase.Currency : null,
                StatementAmount = e.Statement != null ? e.Statement.AmountMinor : null,
                StatementCurrency = e.Statement != null ? e.Statement.Currency : null,
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var items = rows.Select(r => new EmailListItem(
            r.Id,
            Utc(r.ReceivedAt),
            r.FromName,
            r.FromAddress,
            r.Subject,
            r.Category,
            r.Source,
            r.PurchaseAmount ?? r.StatementAmount,
            r.PurchaseAmount is not null ? r.PurchaseCurrency : r.StatementCurrency,
            r.ReviewStatus,
            Utc(r.ClassifiedAt))).ToList();
        return new EmailPage(items, page, pageSize, total);
    }

    private string LocalMonth(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(utc, zone).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static string Month(DateOnly date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static double Percent(int part, int total) => total == 0 ? 0 : Math.Round(100.0 * part / total, 1);

    internal static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private sealed record PurchaseRow(string Merchant, long AmountMinor, string Currency, DateOnly Date);
}
