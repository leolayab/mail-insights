using System.Globalization;
using System.Text.RegularExpressions;
using MailInsights.Core.Text;

namespace MailInsights.Core.Validation;

/// <summary>
/// Finds the first full date in a text: "14/10/2026" (day first), "2026-10-14", "14 de octubre de 2026",
/// "Oct 14, 2026" / "October 14, 2026". A date without a year is not a date.
/// </summary>
public static partial class DateParser
{
    private static readonly Dictionary<string, int> Months = new(StringComparer.Ordinal)
    {
        ["enero"] = 1, ["febrero"] = 2, ["marzo"] = 3, ["abril"] = 4, ["mayo"] = 5, ["junio"] = 6,
        ["julio"] = 7, ["agosto"] = 8, ["septiembre"] = 9, ["setiembre"] = 9, ["octubre"] = 10,
        ["noviembre"] = 11, ["diciembre"] = 12,
        ["january"] = 1, ["february"] = 2, ["march"] = 3, ["april"] = 4, ["may"] = 5, ["june"] = 6,
        ["july"] = 7, ["august"] = 8, ["september"] = 9, ["october"] = 10, ["november"] = 11, ["december"] = 12,
        ["jan"] = 1, ["feb"] = 2, ["mar"] = 3, ["apr"] = 4, ["jun"] = 6, ["jul"] = 7, ["aug"] = 8,
        ["sep"] = 9, ["sept"] = 9, ["oct"] = 10, ["nov"] = 11, ["dec"] = 12,
    };

    public static bool TryParse(string? text, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        // Normalized text keeps digits and separators in place and makes month names accent- and case-free.
        var normalized = TextNormalizer.Normalize(text);
        var best = (Index: int.MaxValue, Date: default(DateOnly));

        Consider(DayMonthYear().Matches(normalized), m => Create(m, "y", "m", "d"), ref best);
        Consider(Iso().Matches(normalized), m => Create(m, "y", "m", "d"), ref best);
        Consider(SpanishLong().Matches(normalized), m => CreateNamed(m), ref best);
        Consider(EnglishLong().Matches(normalized), m => CreateNamed(m), ref best);

        date = best.Date;
        return best.Index != int.MaxValue;
    }

    /// <summary>
    /// Year and month stated in <paramref name="text"/>: from the first full date, else from a month name with a
    /// year ("julio de 2026", "September 2026"). A quarter alone is not a month.
    /// </summary>
    public static bool TryParseMonth(string? text, out int year, out int month)
    {
        (year, month) = (0, 0);
        if (TryParse(text, out var date))
        {
            (year, month) = (date.Year, date.Month);
            return true;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (Match m in MonthYear().Matches(TextNormalizer.Normalize(text)))
        {
            if (Months.TryGetValue(m.Groups["month"].Value, out var named) && Int(m, "y") is >= 1900 and <= 9999 and var y)
            {
                (year, month) = (y, named);
                return true;
            }
        }

        return false;
    }

    /// <summary>Year and quarter stated as "tercer trimestre de 2026", "third quarter of 2026", "Q3 2026" or "2026-Q3".</summary>
    public static bool TryParseQuarter(string? text, out int year, out int quarter)
    {
        (year, quarter) = (0, 0);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = TextNormalizer.Normalize(text);
        if (OrdinalQuarter().Match(normalized) is { Success: true } ordinal)
        {
            (year, quarter) = (Int(ordinal, "y"), Ordinals[ordinal.Groups["ordinal"].Value]);
            return true;
        }

        var q = QNotation().Match(normalized);
        if (q.Success)
        {
            (year, quarter) = (Int(q, "y"), Int(q, "q"));
            return true;
        }

        return false;
    }

    private static readonly Dictionary<string, int> Ordinals = new(StringComparer.Ordinal)
    {
        ["primer"] = 1, ["primero"] = 1, ["first"] = 1,
        ["segundo"] = 2, ["second"] = 2,
        ["tercer"] = 3, ["tercero"] = 3, ["third"] = 3,
        ["cuarto"] = 4, ["fourth"] = 4,
    };

    private static void Consider(MatchCollection matches, Func<Match, DateOnly?> create, ref (int Index, DateOnly Date) best)
    {
        foreach (Match m in matches)
        {
            if (m.Index < best.Index && create(m) is { } d)
            {
                best = (m.Index, d);
            }
        }
    }

    private static DateOnly? Create(Match m, string year, string month, string day) =>
        Create(Int(m, year), Int(m, month), Int(m, day));

    private static DateOnly? CreateNamed(Match m) =>
        Months.TryGetValue(m.Groups["month"].Value, out var month) ? Create(Int(m, "y"), month, Int(m, "d")) : null;

    private static DateOnly? Create(int year, int month, int day) =>
        year is >= 1900 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? new DateOnly(year, month, day)
            : null;

    private static int Int(Match m, string group) =>
        int.Parse(m.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"(?<![0-9/])(?<d>[0-9]{1,2})/(?<m>[0-9]{1,2})/(?<y>[0-9]{4})(?![0-9/])", RegexOptions.CultureInvariant)]
    private static partial Regex DayMonthYear();

    [GeneratedRegex(@"(?<![0-9-])(?<y>[0-9]{4})-(?<m>[0-9]{2})-(?<d>[0-9]{2})(?![0-9-])", RegexOptions.CultureInvariant)]
    private static partial Regex Iso();

    [GeneratedRegex(@"(?<![0-9])(?<d>[0-9]{1,2}) de (?<month>[a-z]+) del? (?<y>[0-9]{4})(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex SpanishLong();

    [GeneratedRegex(@"(?<![a-z])(?<month>[a-z]{3,9})\.? (?<d>[0-9]{1,2}),? (?<y>[0-9]{4})(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex EnglishLong();

    [GeneratedRegex(@"(?<![a-z])(?<month>[a-z]{3,10})\.?(?: del?)? (?<y>[0-9]{4})(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex MonthYear();

    [GeneratedRegex(@"(?<![a-z])(?<ordinal>primero?|segundo|tercero?|cuarto|first|second|third|fourth) (?:trimestre|quarter)(?: del?| of)? (?<y>[0-9]{4})(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex OrdinalQuarter();

    [GeneratedRegex(@"(?<![a-z0-9])(?:q(?<q>[1-4])[ -]?(?<y>[0-9]{4})|(?<y>[0-9]{4})[ -]?q(?<q>[1-4]))(?![a-z0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex QNotation();
}
