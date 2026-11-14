using System.Text.RegularExpressions;
using MailInsights.Core.Cleaning;
using MailInsights.Core.Extraction;
using MailInsights.Core.Text;

namespace MailInsights.Core.Validation;

/// <summary>
/// Deterministic check of model extractions. Model output is untrusted: each value must come with evidence that
/// appears in the sender line, subject line or text the model was shown (after <see cref="TextNormalizer.Normalize"/>), and the value must be what C# parses from
/// that evidence. Issues carry only codes and field names, so results are safe to log.
/// </summary>
public sealed partial class EvidenceValidator(TimeProvider time)
{
    /// <summary>Oldest accepted purchase date, relative to today.</summary>
    public const int MaxAgeYears = 2;

    public static readonly IReadOnlySet<string> Currencies = new HashSet<string>(StringComparer.Ordinal)
    {
        MoneyParser.Cop,
        MoneyParser.Usd,
    };

    public static readonly IReadOnlySet<string> StatementTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "statement",
        "alert",
    };

    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));

    public ValidationResult Validate(object extraction, CleanEmail email) => extraction switch
    {
        PurchaseData purchase => Validate(purchase, email),
        StatementData statement => Validate(statement, email),
        null => throw new ArgumentNullException(nameof(extraction)),
        _ => throw new ArgumentException($"Unsupported extraction type {extraction.GetType().Name}.", nameof(extraction)),
    };

    public ValidationResult Validate(PurchaseData purchase, CleanEmail email)
    {
        ArgumentNullException.ThrowIfNull(purchase);
        var issues = new Issues(email);

        if (issues.Present(purchase.Merchant, "Merchant") is { } merchant)
        {
            issues.RequireLiteral(merchant, "Merchant");
        }

        Money? amountMoney = null;
        if (issues.Present(purchase.Amount, "Amount") is { } amount)
        {
            amountMoney = issues.CheckAmount(amount, "Amount");
            if (!HasTotalKeyword(amount.Evidence))
            {
                issues.Add(ValidationCodes.TotalNotConfirmed, "Amount", IssueSeverity.Warning);
            }
        }

        if (issues.Present(purchase.Currency, "Currency") is { } currency)
        {
            var value = currency.Value?.Trim().ToUpperInvariant() ?? string.Empty;
            if (!Currencies.Contains(value))
            {
                issues.Add(ValidationCodes.InvalidValue, "Currency");
            }
            else
            {
                var fromEvidence = MoneyParser.CurrencyMarkerIn(currency.Evidence);
                var fromAmount = amountMoney?.Currency;
                if ((fromEvidence is not null && fromEvidence != value) || (fromAmount is not null && fromAmount != value))
                {
                    issues.Add(ValidationCodes.ValueMismatch, "Currency");
                }
            }
        }

        if (issues.Present(purchase.Date, "Date") is { } date)
        {
            if (!DateParser.TryParse(date.Evidence, out var parsed) || parsed != date.Value)
            {
                issues.Add(ValidationCodes.ValueMismatch, "Date");
            }

            var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
            if (date.Value > today || date.Value < today.AddYears(-MaxAgeYears))
            {
                issues.Add(ValidationCodes.InvalidValue, "Date");
            }
        }

        if (purchase.OrderId is not null && issues.Present(purchase.OrderId, "OrderId", required: false) is { } orderId)
        {
            issues.RequireLiteral(orderId, "OrderId");
        }

        return issues.Result();
    }

    public ValidationResult Validate(StatementData statement, CleanEmail email)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var issues = new Issues(email);

        if (issues.Present(statement.Institution, "Institution") is { } institution)
        {
            issues.RequireLiteral(institution, "Institution");
        }

        if (issues.Present(statement.Type, "Type") is { } type && !StatementTypes.Contains(type.Value?.Trim() ?? string.Empty))
        {
            issues.Add(ValidationCodes.InvalidValue, "Type");
        }

        if (issues.Present(statement.Period, "Period") is { } period && !PeriodFormat().IsMatch(period.Value ?? string.Empty))
        {
            issues.Add(ValidationCodes.InvalidValue, "Period");
        }

        if (statement.Amount is not null && issues.Present(statement.Amount, "Amount", required: false) is { } amount)
        {
            issues.CheckAmount(amount, "Amount");
        }

        return issues.Result();
    }

    private static bool HasTotalKeyword(string evidence) => TotalKeyword().IsMatch(TextNormalizer.Normalize(evidence));

    /// <summary>
    /// The amount the evidence states: the first amount after the last total keyword, else the last amount before
    /// it, else the first amount. So "Subtotal $80.000 Total $89.900" reads as 89.900.
    /// </summary>
    private static Money? AmountIn(string evidence)
    {
        var all = MoneyParser.FindAll(evidence);
        if (all.Count == 0)
        {
            return null;
        }

        var keyword = TotalKeyword().Matches(evidence.ToLowerInvariant()).LastOrDefault();
        if (keyword is null)
        {
            return all[0].Money;
        }

        var end = keyword.Index + keyword.Length;
        var after = all.FirstOrDefault(m => m.Index >= end);
        return after != default ? after.Money : all.Last(m => m.Index < keyword.Index).Money;
    }

    // Whole words only: "subtotal" is not "total".
    [GeneratedRegex(@"(?<![\p{L}])(?:total|pagado|paid|charged|cobrado)(?![\p{L}])", RegexOptions.CultureInvariant)]
    private static partial Regex TotalKeyword();

    [GeneratedRegex(@"^\d{4}-(?:0[1-9]|1[0-2]|Q[1-4])$", RegexOptions.CultureInvariant)]
    private static partial Regex PeriodFormat();

    private sealed class Issues(CleanEmail email)
    {
        private readonly List<ValidationIssue> _list = [];
        // The three parts of the envelope the model saw, searched separately so evidence cannot stitch them together.
        // Header lines include their "From: " / "Subject: " labels, so evidence copied with the label is found too;
        // a bare name or subject is still found because it is part of its line.
        private readonly string[] _parts =
        [
            TextNormalizer.Normalize(EmailHeaderLines.From(email)),
            TextNormalizer.Normalize(EmailHeaderLines.Subject(email)),
            TextNormalizer.Normalize(UntrustedContent.Neutralize(email.Text)),
        ];

        public void Add(string code, string field, IssueSeverity severity = IssueSeverity.Error)
        {
            var issue = new ValidationIssue(code, field, severity);
            if (!_list.Contains(issue))
            {
                _list.Add(issue);
            }
        }

        /// <summary>Null (with MissingField) when absent; EvidenceNotFound when the evidence is not in the email.</summary>
        public Evidenced<T>? Present<T>(Evidenced<T>? field, string name, bool required = true)
        {
            if (field is null || field.Value is null)
            {
                if (required)
                {
                    Add(ValidationCodes.MissingField, name);
                }

                return null;
            }

            var evidence = TextNormalizer.Normalize(field.Evidence);
            if (evidence.Length == 0 || !_parts.Any(part => part.Contains(evidence, StringComparison.Ordinal)))
            {
                Add(ValidationCodes.EvidenceNotFound, name);
            }

            return field;
        }

        /// <summary>Merchant, institution and order id must be copied from their evidence.</summary>
        public void RequireLiteral(Evidenced<string> field, string name)
        {
            var value = TextNormalizer.Normalize(field.Value);
            if (value.Length == 0 || !TextNormalizer.Normalize(field.Evidence).Contains(value, StringComparison.Ordinal))
            {
                Add(ValidationCodes.ValueMismatch, name);
            }
        }

        public Money? CheckAmount(Evidenced<decimal> amount, string name)
        {
            var parsed = AmountIn(amount.Evidence ?? string.Empty);
            if (parsed is not { } money || money.Amount != amount.Value)
            {
                Add(ValidationCodes.ValueMismatch, name);
            }

            if (amount.Value <= 0)
            {
                Add(ValidationCodes.InvalidValue, name);
            }

            return parsed;
        }

        public ValidationResult Result() => ValidationResult.From(_list.ToList());
    }
}
