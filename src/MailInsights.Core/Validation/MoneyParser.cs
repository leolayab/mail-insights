using System.Globalization;
using System.Text.RegularExpressions;

namespace MailInsights.Core.Validation;

/// <summary>An amount and its currency ("COP", "USD"), or a null currency when the text does not say.</summary>
public readonly record struct Money(decimal Amount, string? Currency);

/// <summary>A money amount found in a text, with its position.</summary>
public readonly record struct MoneyMatch(Money Money, int Index, int Length);

/// <summary>
/// Reads COP and USD amounts. Currency is decided by markers first (COP, COL$, pesos / USD, US$, dólares),
/// then by the separator pattern: dot thousands or comma decimals ("$1.250.000", "$89.900,50") is COP,
/// comma thousands or dot decimals ("$1,250.00", "$45.99") is USD. A bare "$" says nothing (both use it).
/// A plain integer counts as money only next to a marker, so years, order numbers and card endings are skipped.
/// </summary>
public static partial class MoneyParser
{
    public const string Cop = "COP";
    public const string Usd = "USD";

    /// <summary>The first amount in <paramref name="text"/>.</summary>
    public static bool TryParse(string? text, out Money money)
    {
        var all = FindAll(text);
        money = all.Count > 0 ? all[0].Money : default;
        return all.Count > 0;
    }

    /// <summary>Every amount in <paramref name="text"/>, in order.</summary>
    public static IReadOnlyList<MoneyMatch> FindAll(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var result = new List<MoneyMatch>();
        foreach (Match m in Candidate().Matches(text))
        {
            var pre = m.Groups["pre"].Value;
            var post = m.Groups["post"].Value;
            if (!TryParseNumber(m.Groups["num"].Value, out var amount, out var style))
            {
                continue;
            }

            var hasMarker = pre.Length > 0 || post.Length > 0;
            if (style == NumberStyle.Plain && !hasMarker)
            {
                continue;
            }

            var currency = CurrencyFromMarkers(pre, post, out var conflict);
            if (currency is null && !conflict)
            {
                currency = style switch
                {
                    NumberStyle.CopPattern => Cop,
                    NumberStyle.UsdPattern => Usd,
                    _ => null,
                };
            }

            result.Add(new MoneyMatch(new Money(amount, currency), m.Index, m.Length));
        }

        return result;
    }

    /// <summary>
    /// The currency named by explicit markers anywhere in the text (not by separators), or null when there is
    /// none or the markers disagree.
    /// </summary>
    public static string? CurrencyMarkerIn(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var found = Marker().Matches(text).Select(m => CurrencyOf(m.Value)).Distinct().ToList();
        return found.Count == 1 ? found[0] : null;
    }

    private static string? CurrencyFromMarkers(string pre, string post, out bool conflict)
    {
        var a = pre.Length > 0 ? CurrencyOf(pre) : null;
        var b = post.Length > 0 ? CurrencyOf(post) : null;
        conflict = a is not null && b is not null && a != b;
        return conflict ? null : a ?? b;
    }

    /// <summary>USD or COP for a marker; null for the bare "$".</summary>
    private static string? CurrencyOf(string marker)
    {
        var m = marker.Trim().ToLowerInvariant();
        return m switch
        {
            "$" => null,
            "us$" or "usd" or "dolares" or "dólares" or "dollars" => Usd,
            _ => Cop,
        };
    }

    private enum NumberStyle
    {
        Plain,
        CopPattern,
        UsdPattern,
    }

    /// <summary>
    /// "1.250.000" / "89.900,50" (COP pattern), "1,250.00" / "45.99" (USD pattern), "1250" (plain).
    /// Thousands groups must be 3 digits after a leading group of 1-3; decimals are 1-2 digits.
    /// </summary>
    private static bool TryParseNumber(string num, out decimal amount, out NumberStyle style)
    {
        amount = 0;
        style = NumberStyle.Plain;

        var lastDot = num.LastIndexOf('.');
        var lastComma = num.LastIndexOf(',');
        if (lastDot < 0 && lastComma < 0)
        {
            return decimal.TryParse(num, NumberStyles.None, CultureInfo.InvariantCulture, out amount);
        }

        char? decimalSep;
        char? thousandsSep;
        if (lastDot >= 0 && lastComma >= 0)
        {
            decimalSep = lastDot > lastComma ? '.' : ',';
            thousandsSep = decimalSep == '.' ? ',' : '.';
        }
        else
        {
            var sep = lastDot >= 0 ? '.' : ',';
            var count = num.Count(c => c == sep);
            var digitsAfter = num.Length - num.LastIndexOf(sep) - 1;
            if (count > 1 || digitsAfter == 3)
            {
                thousandsSep = sep;
                decimalSep = null;
            }
            else if (digitsAfter is 1 or 2)
            {
                decimalSep = sep;
                thousandsSep = null;
            }
            else
            {
                return false;
            }
        }

        var integerPart = decimalSep is { } d ? num[..num.LastIndexOf(d)] : num;
        var fraction = decimalSep is { } d2 ? num[(num.LastIndexOf(d2) + 1)..] : string.Empty;
        if (fraction.Length > 2 || (decimalSep is not null && fraction.Length == 0) || fraction.Any(c => !char.IsAsciiDigit(c)))
        {
            return false;
        }

        if (thousandsSep is { } t)
        {
            var groups = integerPart.Split(t);
            if (groups[0].Length is < 1 or > 3 || groups.Skip(1).Any(g => g.Length != 3))
            {
                return false;
            }

            integerPart = string.Concat(groups);
        }

        if (integerPart.Length == 0 || integerPart.Any(c => !char.IsAsciiDigit(c)))
        {
            return false;
        }

        var normalized = fraction.Length > 0 ? integerPart + "." + fraction : integerPart;
        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount))
        {
            return false;
        }

        // COP writes dots for thousands and a comma for decimals; USD the other way round.
        style = thousandsSep == '.' || decimalSep == ',' ? NumberStyle.CopPattern : NumberStyle.UsdPattern;
        return true;
    }

    // Optional marker before, a number that starts and ends with a digit, optional marker after.
    [GeneratedRegex(
        @"(?<![\p{L}\p{N}.,$])(?:(?<pre>US\$|COL\$|USD|COP|\$)\s?)?(?<num>[0-9](?:[0-9.,]*[0-9])?)(?![\p{N}])(?:\s?(?<post>USD|COP|d[oó]lares|dollars|pesos)(?![\p{L}]))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Candidate();

    [GeneratedRegex(
        @"(?<![\p{L}])(?:US\$|COL\$|USD|COP|d[oó]lares|dollars|pesos)(?![\p{L}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Marker();
}
