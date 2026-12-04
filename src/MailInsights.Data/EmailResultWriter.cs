using MailInsights.Core;
using MailInsights.Core.Extraction;
using MailInsights.Core.Pipeline;
using MailInsights.Core.Validation;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Data;

/// <summary>What the writer needs besides the result: when, which prompt version, and which model each agent used.</summary>
public sealed record SaveContext(DateTime ClassifiedAt, string? PromptVersion, IReadOnlyDictionary<string, string> AgentModels)
{
    /// <summary>The mailbox the email came from; null keeps the stored value.</summary>
    public Guid? AccountId { get; init; }
}

/// <param name="NeedsReview">The saved row needs review (including a duplicate order found in the database).</param>
/// <param name="KeptReview">A human decision already existed, so only the metadata was refreshed.</param>
/// <param name="ReviewReasons">The review reasons saved on the row (pipeline reasons plus DuplicateOrder, or the kept ones).</param>
public sealed record SaveOutcome(bool NeedsReview, bool KeptReview, IReadOnlyList<string> ReviewReasons)
{
    public SavedReview ToSavedReview() => new(NeedsReview, ReviewReasons);
}

/// <summary>
/// Saves one email's pipeline result in its own transaction, idempotent by EmailId: reprocessing updates rows and
/// never duplicates them. Stores metadata and extracted values only; never the body or evidence text.
/// A row a person already reviewed (approved, corrected or rejected) is never overwritten.
/// </summary>
public sealed class EmailResultWriter(AppDbContext db)
{
    public async Task<SaveOutcome> SaveAsync(EmailMessage message, PipelineResult result, SaveContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            return await SaveOnceAsync(message, result, context, ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A review was saved between our read and our write: start over from the current row, which keeps the
            // human decision if there is one.
            db.ChangeTracker.Clear();
            return await SaveOnceAsync(message, result, context, ct).ConfigureAwait(false);
        }
    }

    private async Task<SaveOutcome> SaveOnceAsync(EmailMessage message, PipelineResult result, SaveContext context, CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var email = await db.Emails
                .Include(e => e.Classification)
                .Include(e => e.Purchase)
                .Include(e => e.Statement)
                .SingleOrDefaultAsync(e => e.Id == message.Id, ct)
                .ConfigureAwait(false);
            if (email is null)
            {
                email = new Email { Id = message.Id };
                db.Emails.Add(email);
            }

            SetMetadata(email, message);
            email.AccountId = context.AccountId ?? email.AccountId;

            if (email.Classification is { ReviewStatus: not (ReviewStatus.Pending or ReviewStatus.NotRequired) } reviewed)
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                var pending = reviewed.ReviewStatus == ReviewStatus.Pending;
                return new SaveOutcome(pending, KeptReview: true, pending ? [.. reviewed.ReviewReasons] : []);
            }

            // The run classified with a snapshot of the categories taken when it started. If the category was archived
            // or deleted since, it can no longer receive classifications: save Other for review, without extracted values.
            if (!await IsAvailableAsync(result.CategoryId, ct).ConfigureAwait(false))
            {
                var other = await db.Categories.Where(c => c.IsSystem).Select(c => c.Id).SingleAsync(ct).ConfigureAwait(false);
                result = result with
                {
                    CategoryId = other,
                    Extraction = null,
                    Validation = null,
                    NeedsReview = true,
                    ReviewReasons = [.. result.ReviewReasons, ReviewReasons.UnknownCategory],
                };
            }

            var reasons = result.ReviewReasons.ToList();
            SetPurchase(email, result, reasons);
            await MarkDuplicateAsync(email, reasons, ct).ConfigureAwait(false);
            SetStatement(email, result);

            var needsReview = reasons.Count > 0;
            var isNew = email.Classification is null;
            var classification = email.Classification ??= new Classification { EmailId = email.Id };
            if (!isNew)
            {
                classification.Version++;
            }

            classification.CategoryId = result.CategoryId;
            classification.OriginalCategoryId = null;
            classification.Source = result.Source;
            classification.Confidence = result.Confidence;
            classification.MatchedRules = [.. result.MatchedRules];
            classification.ReviewReasons = reasons;
            classification.NeedsReview = needsReview;
            classification.ReviewStatus = needsReview ? ReviewStatus.Pending : ReviewStatus.NotRequired;
            classification.ReviewedAt = null;
            classification.ClassifiedAt = context.ClassifiedAt;

            var calls = result.AgentCalls ?? [];
            classification.PromptVersion = calls.Count > 0 ? context.PromptVersion : null;
            var models = calls
                .Select(c => context.AgentModels.GetValueOrDefault(c.Agent))
                .OfType<string>()
                .Distinct(StringComparer.Ordinal)
                .ToList();
            classification.ModelName = models.Count > 0 ? string.Join("+", models) : null;

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new SaveOutcome(needsReview, KeptReview: false, reasons);
        }
    }

    private Task<bool> IsAvailableAsync(int categoryId, CancellationToken ct) =>
        db.Categories.AnyAsync(c => c.Id == categoryId && c.IsActive && c.DeletedAt == null, ct);

    private static void SetMetadata(Email email, EmailMessage message)
    {
        var address = (message.Sender?.Address ?? ExtractAddress(message.From)).Trim().ToLowerInvariant();
        email.FromAddress = address;
        email.FromDomain = DomainOf(address);
        email.FromName = message.Sender?.Name.Trim() ?? string.Empty;
        email.Subject = message.Subject;
        email.ReceivedAt = message.ReceivedAt.UtcDateTime;
    }

    private void SetPurchase(Email email, PipelineResult result, List<string> reasons)
    {
        // The pipeline only extracts for a category with Purchase extraction, so the extraction decides.
        if (result.Extraction is not PurchaseData data)
        {
            if (email.Purchase is not null)
            {
                db.Purchases.Remove(email.Purchase);
                email.Purchase = null;
            }

            return;
        }

        var purchase = email.Purchase ??= new Purchase { EmailId = email.Id };
        var currency = MoneyUnits.NormalizeCurrency(data.Currency?.Value);
        purchase.Merchant = Clean(data.Merchant?.Value);
        purchase.Currency = currency;
        purchase.AmountMinor = data.Amount is { } amount && MoneyUnits.TryToMinor(amount.Value, currency, out var minor) ? minor : null;
        purchase.Date = data.Date?.Value;

        // The order id is the dedup key: an unverified one could collide with a real order, so it is not stored.
        var orderIdFailed = result.Validation?.Issues.Any(i => i.Field == "OrderId" && i.Severity == IssueSeverity.Error) == true;
        purchase.OrderId = orderIdFailed ? null : Clean(data.OrderId?.Value);
        purchase.IsDuplicate = reasons.Contains(ReviewReasons.DuplicateOrder, StringComparer.Ordinal);
    }

    /// <summary>Same (Merchant, OrderId) already held by another email: flag this one and send it to review.</summary>
    private async Task MarkDuplicateAsync(Email email, List<string> reasons, CancellationToken ct)
    {
        if (email.Purchase is not { OrderId: { } orderId, Merchant: { } merchant } purchase || purchase.IsDuplicate)
        {
            return;
        }

        var taken = await db.Purchases
            .AnyAsync(p => p.EmailId != email.Id && !p.IsDuplicate && p.OrderId == orderId && p.Merchant == merchant, ct)
            .ConfigureAwait(false);
        if (taken)
        {
            purchase.IsDuplicate = true;
            reasons.Add(ReviewReasons.DuplicateOrder);
        }
    }

    private void SetStatement(Email email, PipelineResult result)
    {
        if (result.Extraction is not StatementData data)
        {
            if (email.Statement is not null)
            {
                db.Statements.Remove(email.Statement);
                email.Statement = null;
            }

            return;
        }

        var statement = email.Statement ??= new Statement { EmailId = email.Id };
        statement.Institution = Clean(data.Institution?.Value);
        statement.Type = Clean(data.Type?.Value)?.ToLowerInvariant();
        statement.Period = Clean(data.Period?.Value);

        // Statements carry no currency field: read it deterministically from the amount's evidence (kept in memory only).
        // Amount and currency both come from the one amount validation reads in the evidence; if the value does not
        // match it, neither is stored.
        string? currency = null;
        long? amountMinor = null;
        if (data.Amount is { } amount && EvidenceValidator.AmountStatedIn(amount.Evidence) is { } money && money.Amount == amount.Value)
        {
            currency = MoneyUnits.NormalizeCurrency(money.Currency);
            amountMinor = MoneyUnits.TryToMinor(money.Amount, currency, out var minor) ? minor : null;
        }

        statement.Currency = amountMinor is null ? null : currency;
        statement.AmountMinor = amountMinor;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string ExtractAddress(string from)
    {
        var start = from.LastIndexOf('<');
        var end = from.LastIndexOf('>');
        return start >= 0 && end > start ? from[(start + 1)..end] : from;
    }

    public static string DomainOf(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var at = address.LastIndexOf('@');
        return at >= 0 ? address[(at + 1)..].Trim().ToLowerInvariant() : string.Empty;
    }
}
