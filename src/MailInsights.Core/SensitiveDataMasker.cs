using System.Text.RegularExpressions;

namespace MailInsights.Core;

/// <summary>
/// Masks card and account numbers before any text reaches a model.
/// A candidate is 8 to 19 digits, optionally separated by single spaces or dashes;
/// all digits except the last 4 become '*'. Amounts ($1.250.000, $1,250.00),
/// prefixed ids (TM-2026-08812), ISO dates and already-masked numbers are left alone.
/// </summary>
public static partial class SensitiveDataMasker
{
    private const int VisibleDigits = 4;

    public static string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return CandidateNumber().Replace(text, MaskMatch);
    }

    private static string MaskMatch(Match match)
    {
        var chars = match.Value.ToCharArray();
        var digitsToHide = chars.Count(char.IsAsciiDigit) - VisibleDigits;
        for (var i = 0; i < chars.Length && digitsToHide > 0; i++)
        {
            if (char.IsAsciiDigit(chars[i]))
            {
                chars[i] = '*';
                digitsToHide--;
            }
        }

        return new string(chars);
    }

    // Not preceded by a word char, '*', '$', a digit+[.,/] (amounts, dates) or word+'-' (prefixed ids).
    // Not an ISO date. Not followed by a word char, '*', [.,/]+digit or '-'+word.
    [GeneratedRegex(
        @"(?<![\w*$]|\d[.,/]|\w-)(?!\d{4}-\d{2}-\d{2}(?!\d))\d(?:[ -]?\d){7,18}(?![\w*]|[.,/]\d|-\w)",
        RegexOptions.CultureInvariant)]
    private static partial Regex CandidateNumber();
}
