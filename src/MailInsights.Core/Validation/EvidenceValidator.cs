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
                // Currency from markers in its evidence, from amounts in its evidence (separator pattern) and from
                // the amount field. All known sources must agree, and at least one must exist.
                var known = new[] { MoneyParser.CurrencyMarkerIn(currency.Evidence) }
                    .Concat(MoneyParser.FindAll(currency.Evidence).Select(m => m.Money.Currency))
                    .Append(amountMoney?.Currency)
                    .OfType<string>()
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (known.Any(c => c != value))
                {
                    issues.Add(ValidationCodes.ValueMismatch, "Currency");
                }
                else if (known.Count == 0)
                {
                    issues.Add(ValidationCodes.ValueNotConfirmed, "Currency");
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

        if (issues.Present(statement.Type, "Type") is { } type)
        {
            var value = type.Value?.Trim() ?? string.Empty;
            if (!StatementTypes.Contains(value))
            {
                issues.Add(ValidationCodes.InvalidValue, "Type");
            }
            else
            {
                var evidence = TextNormalizer.Normalize(type.Evidence);
                var (supports, contradicts) = value == "statement"
                    ? (StatementWords().IsMatch(evidence), AlertWords().IsMatch(evidence))
                    : (AlertWords().IsMatch(evidence), StatementWords().IsMatch(evidence));
                if (!supports)
                {
                    issues.Add(contradicts ? ValidationCodes.ValueMismatch : ValidationCodes.ValueNotConfirmed, "Type");
                }
            }
        }

        if (issues.Present(statement.Period, "Period") is { } period)
        {
            var match = PeriodFormat().Match(period.Value ?? string.Empty);
            if (!match.Success)
            {
                issues.Add(ValidationCodes.InvalidValue, "Period");
            }
            else if (CheckPeriod(match, period.Evidence) is { } code)
            {
                issues.Add(code, "Period");
            }
        }

        if (statement.Amount is not null && issues.Present(statement.Amount, "Amount", required: false) is { } amount)
        {
            issues.CheckAmount(amount, "Amount");
        }

        return issues.Result();
    }

    /// <summary>
    /// Null when the period evidence states the returned period; ValueMismatch when it states another one;
    /// ValueNotConfirmed when no month or quarter can be read from it. A quarter is confirmed by a quarter phrase or
    /// by any date or month inside it; a month needs that month (a quarter phrase alone cannot confirm it).
    /// </summary>
    private static string? CheckPeriod(Match value, string? evidence)
    {
        var year = int.Parse(value.Groups["y"].Value, System.Globalization.CultureInfo.InvariantCulture);
        var isQuarter = value.Groups["q"].Success;
        var quarter = isQuarter ? value.Groups["q"].Value[0] - '0' : 0;
        var month = isQuarter ? 0 : int.Parse(value.Groups["m"].Value, System.Globalization.CultureInfo.InvariantCulture);

        if (isQuarter && DateParser.TryParseQuarter(evidence, out var qy, out var qq))
        {
            return qy == year && qq == quarter ? null : ValidationCodes.ValueMismatch;
        }

        if (DateParser.TryParseMonth(evidence, out var ey, out var em))
        {
            var ok = isQuarter ? ey == year && QuarterOf(em) == quarter : ey == year && em == month;
            return ok ? null : ValidationCodes.ValueMismatch;
        }

        if (!isQuarter && DateParser.TryParseQuarter(evidence, out var my, out var mq))
        {
            return my == year && mq == QuarterOf(month) ? ValidationCodes.ValueNotConfirmed : ValidationCodes.ValueMismatch;
        }

        return ValidationCodes.ValueNotConfirmed;
    }

    private static int QuarterOf(int month) => ((month - 1) / 3) + 1;

    private static bool HasTotalKeyword(string evidence) => TotalKeyword().IsMatch(TextNormalizer.Normalize(evidence));

    /// <summary>
    /// The amount the evidence states: the first amount after the last total keyword, else the last amount before
    /// it, else the first amount. So "Subtotal $80.000 Total $89.900" reads as 89.900.
    /// </summary>
    /// <summary>
    /// The amount (and its currency) the evidence states, chosen exactly as validation chooses it, so stored values
    /// and validated values always come from the same match.
    /// </summary>
    public static Money? AmountStatedIn(string evidence) => AmountIn(evidence);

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

    [GeneratedRegex(@"^(?<y>[0-9]{4})-(?:(?<m>0[1-9]|1[0-2])|Q(?<q>[1-4]))$", RegexOptions.CultureInvariant)]
    private static partial Regex PeriodFormat();

    // Words that show a periodic statement or report (normalized text, whole words).
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:extractos?|estado de cuenta|statements?|reportes?|resumen|informe|trimestral)(?![\p{L}\p{N}])", RegexOptions.CultureInvariant)]
    private static partial Regex StatementWords();

    // Words that show a transaction, security or account alert (normalized text, whole words).
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:alertas?|alerts?|compra aprobada|transaccion|transaction|sign-in|sign in|inicio de sesion|es bajo|saldo bajo|low balance|recordatorio|reminder|vence|due)(?![\p{L}\p{N}])", RegexOptions.CultureInvariant)]
    private static partial Regex AlertWords();

    private sealed class Issues(CleanEmail email)
    {
        private readonly List<ValidationIssue> _list = [];
        // The three parts of the envelope the model saw (masked exactly as in the prompt), searched separately so
        // evidence cannot stitch them together. Header lines include their "From: " / "Subject: " labels.
        private readonly string[] _parts =
        [
            TextNormalizer.Normalize(ModelFacingEmail.From(email)),
            TextNormalizer.Normalize(ModelFacingEmail.Subject(email)),
            TextNormalizer.Normalize(ModelFacingEmail.Body(email)),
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
            if (evidence.Length == 0 || !_parts.Any(part => ContainsAtBoundaries(part, evidence)))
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

        /// <summary>
        /// True when <paramref name="evidence"/> occurs in <paramref name="part"/> as whole tokens: it does not start
        /// or end inside a word or number, so "$1.250" is not evidence inside "$1.250.000" and "TM-2026-0881" is not
        /// evidence inside "TM-2026-08812".
        /// </summary>
        private static bool ContainsAtBoundaries(string part, string evidence)
        {
            for (var i = part.IndexOf(evidence, StringComparison.Ordinal); i >= 0; i = part.IndexOf(evidence, i + 1, StringComparison.Ordinal))
            {
                var end = i + evidence.Length;
                if (!ContinuesBefore(part, i, evidence[0]) && !ContinuesAfter(part, end, evidence[^1], evidence))
                {
                    return true;
                }
            }

            return false;
        }

        // The token the evidence starts with continues to the left: "x|y", "1.|250", "TM-|2026".
        private static bool ContinuesBefore(string part, int start, char first)
        {
            if (start == 0 || !char.IsLetterOrDigit(first))
            {
                return false;
            }

            var prev = part[start - 1];
            return char.IsLetterOrDigit(prev)
                || (prev is '.' or ',' or '-' or '/' && start >= 2 && char.IsLetterOrDigit(part[start - 2]));
        }

        // The token the evidence ends with continues to the right: "x|y", "1.250|.000", "08|812", "1.250.|000".
        private static bool ContinuesAfter(string part, int end, char last, string evidence)
        {
            if (end >= part.Length)
            {
                return false;
            }

            var next = part[end];
            if (char.IsLetterOrDigit(last))
            {
                return char.IsLetterOrDigit(next)
                    || (next is '.' or ',' or '-' or '/' && end + 1 < part.Length && char.IsLetterOrDigit(part[end + 1]));
            }

            // Evidence ending in a separator right after a digit ("$1.250.") continues if the number does.
            return last is '.' or ',' or '-' or '/' && evidence.Length >= 2 && char.IsDigit(evidence[^2]) && char.IsDigit(next);
        }
    }
}
