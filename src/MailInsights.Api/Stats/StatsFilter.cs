using System.Text.RegularExpressions;
using MailInsights.Core;
using MailInsights.Data.Entities;
using Microsoft.AspNetCore.Mvc;

namespace MailInsights.Api.Stats;

/// <summary>
/// Filters shared by the stats and emails endpoints. from/to are dates in the app time zone (App:TimeZone),
/// inclusive, applied to the email's received date. sender is a full address or a domain (subdomains match).
/// currency (COP or USD) narrows monetary results; it never converts.
/// </summary>
public sealed partial class StatsFilter
{
    /// <summary>Supported date range for from/to.</summary>
    public static readonly DateOnly MinDate = new(2000, 1, 1);

    public static readonly DateOnly MaxDate = new(2100, 12, 31);

    [FromQuery(Name = "from")]
    public DateOnly? From { get; set; }

    [FromQuery(Name = "to")]
    public DateOnly? To { get; set; }

    /// <summary>Advertising, Education, Purchases, Financial or Other.</summary>
    [FromQuery(Name = "category")]
    public string? Category { get; set; }

    /// <summary>Sender address ("news@shop.example") or domain ("shop.example").</summary>
    [FromQuery(Name = "sender")]
    public string? Sender { get; set; }

    /// <summary>COP or USD.</summary>
    [FromQuery(Name = "currency")]
    public string? Currency { get; set; }

    /// <summary>Only emails from this mailbox (an id from GET /api/accounts).</summary>
    [FromQuery(Name = "account")]
    public Guid? Account { get; set; }

    public ParsedFilter Parse(TimeZoneInfo zone, Dictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(errors);

        foreach (var (name, value) in new[] { ("from", From), ("to", To) })
        {
            if (value is { } d && (d < MinDate || d > MaxDate))
            {
                errors[name] = [$"Must be between {MinDate:yyyy-MM-dd} and {MaxDate:yyyy-MM-dd}."];
            }
        }

        if (errors.Count > 0)
        {
            // Out-of-range dates cannot be turned into UTC bounds (9999-12-31 + 1 day overflows).
            return new ParsedFilter(null, null, null, null, null, null);
        }

        if (From is { } f && To is { } t && f > t)
        {
            errors["from"] = ["Must be on or before 'to'."];
        }

        EmailCategory? category = null;
        if (!string.IsNullOrWhiteSpace(Category))
        {
            if (Enum.TryParse<EmailCategory>(Category.Trim(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !int.TryParse(Category, out _))
            {
                category = parsed;
            }
            else
            {
                errors["category"] = [$"Must be one of: {string.Join(", ", Enum.GetNames<EmailCategory>())}."];
            }
        }

        string? currency = null;
        if (!string.IsNullOrWhiteSpace(Currency))
        {
            currency = MoneyUnits.NormalizeCurrency(Currency);
            if (currency is null)
            {
                errors["currency"] = ["Must be COP or USD."];
            }
        }

        string? address = null;
        string? domain = null;
        if (!string.IsNullOrWhiteSpace(Sender))
        {
            var sender = Sender.Trim().ToLowerInvariant();
            if (sender.Length > 254 || !SenderPattern().IsMatch(sender))
            {
                errors["sender"] = ["Must be an email address or a domain."];
            }
            else if (sender.Contains('@', StringComparison.Ordinal))
            {
                address = sender;
            }
            else
            {
                domain = sender;
            }
        }

        return new ParsedFilter(
            From is { } from ? StartOfDayUtc(from, zone) : null,
            To is { } to ? StartOfDayUtc(to.AddDays(1), zone) : null,
            category,
            address,
            domain,
            currency)
        {
            AccountId = Account,
        };
    }

    private static DateTime StartOfDayUtc(DateOnly date, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone);

    [GeneratedRegex(@"^[a-z0-9._%+\-]*@?[a-z0-9\-]+(\.[a-z0-9\-]+)+$")]
    private static partial Regex SenderPattern();
}

/// <summary>Validated filter: UTC bounds [FromUtc, ToUtcExclusive), sender address or domain, category and currency.</summary>
public sealed record ParsedFilter(
    DateTime? FromUtc,
    DateTime? ToUtcExclusive,
    EmailCategory? Category,
    string? SenderAddress,
    string? SenderDomain,
    string? Currency)
{
    /// <summary>Only emails from this mailbox; rows saved before Phase 6b (no account) count as the demo mailbox.</summary>
    public Guid? AccountId { get; init; }
}

/// <summary>Paging and review status for list endpoints.</summary>
public sealed class ListOptions
{
    [FromQuery(Name = "page")]
    public int? Page { get; set; }

    [FromQuery(Name = "pageSize")]
    public int? PageSize { get; set; }

    /// <summary>NotRequired, Pending, Approved, Corrected or Rejected.</summary>
    [FromQuery(Name = "reviewStatus")]
    public string? ReviewStatus { get; set; }

    public (int Page, int PageSize, ReviewStatus? Status) Parse(Dictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var page = Page ?? 1;
        var size = PageSize ?? 25;
        if (page < 1)
        {
            errors["page"] = ["Must be 1 or more."];
        }

        if (size is < 1 or > 100)
        {
            errors["pageSize"] = ["Must be between 1 and 100."];
        }

        ReviewStatus? status = null;
        if (!string.IsNullOrWhiteSpace(ReviewStatus))
        {
            if (Enum.TryParse<ReviewStatus>(ReviewStatus.Trim(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !int.TryParse(ReviewStatus, out _))
            {
                status = parsed;
            }
            else
            {
                errors["reviewStatus"] = [$"Must be one of: {string.Join(", ", Enum.GetNames<ReviewStatus>())}."];
            }
        }

        return (page, size, status);
    }
}
