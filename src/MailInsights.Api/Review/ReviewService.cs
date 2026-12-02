using System.Text.RegularExpressions;
using MailInsights.Api.Stats;
using MailInsights.Core;
using MailInsights.Core.Categories;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Api.Review;

/// <summary>Outcome of a review: Ok, or an error kind with field errors / a message.</summary>
public sealed record ReviewOutcome(ReviewOutcomeKind Kind, Dictionary<string, string[]>? Errors = null, string? Message = null)
{
    public static ReviewOutcome Ok { get; } = new(ReviewOutcomeKind.Ok);
}

public enum ReviewOutcomeKind
{
    Ok,
    NotFound,
    Invalid,
    Conflict,
}

/// <summary>
/// Human in the loop. Pending items can be approved, corrected or rejected. Approved and corrected items enter the
/// totals; rejected ones do not, unless they are later corrected (assigned the right category), which is the only
/// action a rejected item accepts. Corrected values pass the same C# range checks as validation (amount &gt; 0, COP/USD, at most two
/// decimals, period yyyy-MM or yyyy-Qn, type statement/alert) and the order dedup check.
/// </summary>
public sealed partial class ReviewService(AppDbContext db, TimeProvider time)
{
    /// <param name="status">Pending (the queue) or Rejected (the rejected view).</param>
    /// <param name="reason">Only items with this exact review reason (for example "CategoryReset:Purchases").</param>
    public async Task<ReviewPage> QueueAsync(ParsedFilter f, ReviewStatus status, int page, int pageSize, CancellationToken ct, string? reason = null)
    {
        var q = Queue(f, status);
        if (reason is not null)
        {
            q = q.Where(e => e.Classification!.ReviewReasons.Contains(reason));
        }
        var total = await q.CountAsync(ct).ConfigureAwait(false);
        var rows = await q
            .Include(e => e.Classification)
            .Include(e => e.Purchase)
            .Include(e => e.Statement)
            .OrderByDescending(e => e.ReceivedAt).ThenBy(e => e.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var items = rows.Select(e => new ReviewItem(
            e.Id,
            StatsService.Utc(e.ReceivedAt),
            e.FromName,
            e.FromAddress,
            e.Subject,
            e.Classification!.CategoryId,
            e.Classification.Source,
            e.Classification.Confidence,
            e.Classification.ReviewReasons,
            e.Purchase is { } p ? new PurchaseValues(p.Merchant, p.AmountMinor, p.Currency, p.Date, p.OrderId, p.IsDuplicate) : null,
            e.Statement is { } s ? new StatementValues(s.Institution, s.Type, s.Period, s.AmountMinor, s.Currency) : null,
            e.Classification.ReviewStatus,
            e.Classification.Version)).ToList();
        return new ReviewPage(items, page, pageSize, total);
    }

    /// <summary>The review reasons in the queue (or the rejected view) with their counts, most frequent first.</summary>
    public async Task<List<ReviewReasonCount>> ReasonsAsync(ParsedFilter f, ReviewStatus status, CancellationToken ct)
    {
        var lists = await Queue(f, status).Select(e => e.Classification!.ReviewReasons).ToListAsync(ct).ConfigureAwait(false);
        return lists
            .SelectMany(r => r.Distinct(StringComparer.Ordinal))
            .GroupBy(r => r, StringComparer.Ordinal)
            .Select(g => new ReviewReasonCount(g.Key, g.Count()))
            .OrderByDescending(r => r.Count).ThenBy(r => r.Reason, StringComparer.Ordinal)
            .ToList();
    }

    private IQueryable<Email> Queue(ParsedFilter f, ReviewStatus status)
    {
        var q = db.Emails.AsNoTracking().Where(e => e.Classification != null && e.Classification.ReviewStatus == status);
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

        if (f.CategoryId is { } category)
        {
            q = q.Where(e => e.Classification!.CategoryId == category);
        }

        if (f.Currency is { } currency)
        {
            q = q.Where(e => (e.Purchase != null && e.Purchase.Currency == currency) || (e.Statement != null && e.Statement.Currency == currency));
        }

        return q;
    }

    public async Task<ReviewOutcome> ReviewAsync(string emailId, ReviewRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var email = await db.Emails
            .Include(e => e.Classification)
            .Include(e => e.Purchase)
            .Include(e => e.Statement)
            .SingleOrDefaultAsync(e => e.Id == emailId, ct)
            .ConfigureAwait(false);
        if (email?.Classification is not { } classification)
        {
            return new ReviewOutcome(ReviewOutcomeKind.NotFound);
        }

        if (classification.ReviewStatus is not (ReviewStatus.Pending or ReviewStatus.Rejected))
        {
            return new ReviewOutcome(ReviewOutcomeKind.Conflict, Message: $"Email is not waiting for review (status {classification.ReviewStatus}).");
        }

        if (request.Version is { } seen && seen != classification.Version)
        {
            return new ReviewOutcome(ReviewOutcomeKind.Conflict, Message: StaleMessage);
        }

        if (classification.ReviewStatus == ReviewStatus.Rejected && request.Action != ReviewAction.Correct)
        {
            return new ReviewOutcome(ReviewOutcomeKind.Conflict, Message: "A rejected email can only be corrected: assign the right category.");
        }

        var errors = new Dictionary<string, string[]>();
        if (!Enum.IsDefined(request.Action))
        {
            errors["action"] = ["Must be Approve, Correct or Reject."];
            return new ReviewOutcome(ReviewOutcomeKind.Invalid, errors);
        }

        if (request.Action != ReviewAction.Correct && (request.CategoryId is not null || request.Purchase is not null || request.Statement is not null))
        {
            errors["action"] = ["Only Correct accepts a category or corrected fields."];
            return new ReviewOutcome(ReviewOutcomeKind.Invalid, errors);
        }

        if (request.Action == ReviewAction.Reject)
        {
            return await FinishAsync(classification, ReviewStatus.Rejected, ct).ConfigureAwait(false);
        }

        if (request.Action == ReviewAction.Correct)
        {
            if (request.CategoryId is null && request.Purchase is null && request.Statement is null)
            {
                errors["categoryId"] = ["Correct needs a category or corrected fields."];
                return new ReviewOutcome(ReviewOutcomeKind.Invalid, errors);
            }

            var targetId = request.CategoryId ?? classification.CategoryId;
            if (request.CategoryId is { } requested && !await IsActiveAsync(requested, ct).ConfigureAwait(false))
            {
                errors["categoryId"] = ["Must be an active category: archived and deleted categories receive no new classifications."];
                return new ReviewOutcome(ReviewOutcomeKind.Invalid, errors);
            }

            var targetExtraction = await ExtractionOfAsync(targetId, ct).ConfigureAwait(false);
            if (request.Purchase is not null && targetExtraction != ExtractionType.Purchase)
            {
                errors["purchase"] = ["Purchase fields need a category with Purchase extraction."];
            }

            if (request.Statement is not null && targetExtraction != ExtractionType.Statement)
            {
                errors["statement"] = ["Statement fields need a category with Statement extraction."];
            }

            if (errors.Count > 0)
            {
                return new ReviewOutcome(ReviewOutcomeKind.Invalid, errors);
            }

            if (targetId != classification.CategoryId)
            {
                classification.OriginalCategoryId ??= classification.CategoryId;
                classification.CategoryId = targetId;
            }

            if (request.Purchase is { } pc)
            {
                ApplyPurchase(email, pc, errors);
            }

            if (request.Statement is { } sc)
            {
                ApplyStatement(email, sc, errors);
            }

            if (errors.Count > 0)
            {
                return new ReviewOutcome(ReviewOutcomeKind.Invalid, errors);
            }

            if (targetExtraction != ExtractionType.Purchase && email.Purchase is not null)
            {
                db.Purchases.Remove(email.Purchase);
                email.Purchase = null;
            }

            if (targetExtraction != ExtractionType.Statement && email.Statement is not null)
            {
                db.Statements.Remove(email.Statement);
                email.Statement = null;
            }
        }

        // Approve or correct: a purchase must be complete and must not repeat another email's order.
        if (await ExtractionOfAsync(classification.CategoryId, ct).ConfigureAwait(false) == ExtractionType.Purchase)
        {
            if (email.Purchase is not { Merchant: not null, AmountMinor: not null, Currency: not null, Date: not null } purchase)
            {
                errors["purchase"] = ["A purchase needs merchant, amount, currency and date before it can be accepted; use Correct to fill them in."];
                return new ReviewOutcome(ReviewOutcomeKind.Invalid, errors);
            }

            if (purchase.OrderId is { } orderId)
            {
                var other = await db.Purchases
                    .Where(p => p.EmailId != email.Id && !p.IsDuplicate && p.OrderId == orderId && p.Merchant == purchase.Merchant)
                    .Select(p => p.EmailId)
                    .FirstOrDefaultAsync(ct)
                    .ConfigureAwait(false);
                if (other is not null)
                {
                    return new ReviewOutcome(
                        ReviewOutcomeKind.Conflict,
                        Message: $"Same merchant and order as email {other}: reject this one, or correct the order id.");
                }
            }

            purchase.IsDuplicate = false;
        }

        var status = request.Action == ReviewAction.Correct ? ReviewStatus.Corrected : ReviewStatus.Approved;
        return await FinishAsync(classification, status, ct).ConfigureAwait(false);
    }

    private Task<bool> IsActiveAsync(int categoryId, CancellationToken ct) =>
        db.Categories.Visible().AnyAsync(c => c.Id == categoryId && c.IsActive, ct);

    private async Task<ExtractionType> ExtractionOfAsync(int categoryId, CancellationToken ct) =>
        await db.Categories.Where(c => c.Id == categoryId).Select(c => (ExtractionType?)c.ExtractionType).SingleOrDefaultAsync(ct).ConfigureAwait(false)
            ?? ExtractionType.None;

    private const string StaleMessage = "This item changed since you loaded it (for example, a reprocess run updated it). Reload and review it again.";

    private async Task<ReviewOutcome> FinishAsync(Classification classification, ReviewStatus status, CancellationToken ct)
    {
        classification.ReviewStatus = status;
        classification.ReviewedAt = time.GetUtcNow().UtcDateTime;
        classification.Version++;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A run rewrote the row between our read and our save: never accept values the reviewer did not see.
            return new ReviewOutcome(ReviewOutcomeKind.Conflict, Message: StaleMessage);
        }

        return ReviewOutcome.Ok;
    }

    private void ApplyPurchase(Email email, PurchaseCorrection c, Dictionary<string, string[]> errors)
    {
        var purchase = email.Purchase;
        if (purchase is null)
        {
            purchase = new Purchase { EmailId = email.Id };
            db.Purchases.Add(purchase);
            email.Purchase = purchase;
        }

        if (c.Merchant is not null)
        {
            if (Text(c.Merchant, 200) is { } merchant)
            {
                purchase.Merchant = merchant;
            }
            else
            {
                errors["purchase.merchant"] = ["Must be 1 to 200 characters."];
            }
        }

        if (c.OrderId is not null)
        {
            purchase.OrderId = string.IsNullOrWhiteSpace(c.OrderId) ? null : Text(c.OrderId, 100);
            if (!string.IsNullOrWhiteSpace(c.OrderId) && purchase.OrderId is null)
            {
                errors["purchase.orderId"] = ["Must be at most 100 characters."];
            }
        }

        if (c.Date is { } date)
        {
            var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
            if (date.Year < 2000 || date > today.AddDays(1))
            {
                errors["purchase.date"] = ["Must be between 2000-01-01 and today."];
            }
            else
            {
                purchase.Date = date;
            }
        }

        if (c.Amount is not null || c.Currency is not null)
        {
            var currency = c.Currency is null ? purchase.Currency : MoneyUnits.NormalizeCurrency(c.Currency);
            if (currency is null)
            {
                errors["purchase.currency"] = ["Must be COP or USD."];
                return;
            }

            var amount = c.Amount ?? (purchase.AmountMinor is { } m && purchase.Currency is { } old ? MoneyUnits.FromMinor(m, old) : null);
            if (amount is null)
            {
                purchase.Currency = currency;
                return;
            }

            if (amount <= 0 || !MoneyUnits.TryToMinor(amount.Value, currency, out var minor))
            {
                errors["purchase.amount"] = ["Must be greater than 0 with at most two decimals."];
                return;
            }

            purchase.Currency = currency;
            purchase.AmountMinor = minor;
        }
    }

    private void ApplyStatement(Email email, StatementCorrection c, Dictionary<string, string[]> errors)
    {
        var statement = email.Statement;
        if (statement is null)
        {
            statement = new Statement { EmailId = email.Id };
            db.Statements.Add(statement);
            email.Statement = statement;
        }

        if (c.Institution is not null)
        {
            if (Text(c.Institution, 200) is { } institution)
            {
                statement.Institution = institution;
            }
            else
            {
                errors["statement.institution"] = ["Must be 1 to 200 characters."];
            }
        }

        if (c.Type is not null)
        {
            var type = c.Type.Trim().ToLowerInvariant();
            if (type is "statement" or "alert")
            {
                statement.Type = type;
            }
            else
            {
                errors["statement.type"] = ["Must be statement or alert."];
            }
        }

        if (c.Period is not null)
        {
            var period = c.Period.Trim().ToUpperInvariant();
            if (PeriodPattern().IsMatch(period))
            {
                statement.Period = period;
            }
            else
            {
                errors["statement.period"] = ["Must be yyyy-MM or yyyy-Qn."];
            }
        }

        if (c.Amount is not null || c.Currency is not null)
        {
            var currency = MoneyUnits.NormalizeCurrency(c.Currency ?? statement.Currency);
            if (c.Amount is not { } amount || currency is null || amount < 0 || !MoneyUnits.TryToMinor(amount, currency, out var minor))
            {
                errors["statement.amount"] = ["Needs an amount (0 or more, at most two decimals) and a currency (COP or USD)."];
                return;
            }

            statement.AmountMinor = minor;
            statement.Currency = currency;
        }
    }

    private static string? Text(string value, int max)
    {
        var trimmed = value.Trim();
        return trimmed.Length > 0 && trimmed.Length <= max ? trimmed : null;
    }

    [GeneratedRegex(@"^\d{4}-(0[1-9]|1[0-2]|Q[1-4])$")]
    private static partial Regex PeriodPattern();
}
