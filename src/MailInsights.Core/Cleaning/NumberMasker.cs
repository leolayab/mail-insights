using System.Text.RegularExpressions;

namespace MailInsights.Core.Cleaning;

/// <summary>
/// Precise masking for the cleaning pipeline, keeping the last 4 digits:
/// card numbers (13–19 digits passing Luhn) become "**** **** **** 1234";
/// account numbers (8–20 digits within ~30 characters after an account or card keyword) become "****5678".
/// Money amounts, dates and prefixed order ids are never candidates.
/// </summary>
public static partial class NumberMasker
{
    private const int VisibleDigits = 4;

    public static (string Text, int MaskedCount) Mask(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (string.Empty, 0);
        }

        var count = 0;
        var result = CardCandidate().Replace(text, m =>
        {
            var digits = Digits(m.Value);
            if (digits.Length is < 13 or > 19 || !PassesLuhn(digits))
            {
                return m.Value;
            }

            count++;
            return "**** **** **** " + digits[^VisibleDigits..];
        });

        result = AccountNearKeyword().Replace(result, m =>
        {
            var digits = Digits(m.Groups["number"].Value);
            if (digits.Length is < 8 or > 20)
            {
                return m.Value;
            }

            count++;
            return m.Groups["prefix"].Value + "****" + digits[^VisibleDigits..];
        });

        return (result, count);
    }

    public static bool PassesLuhn(string digits)
    {
        var sum = 0;
        var doubleIt = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            if (!char.IsAsciiDigit(digits[i]))
            {
                return false;
            }

            var d = digits[i] - '0';
            if (doubleIt)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
            doubleIt = !doubleIt;
        }

        return digits.Length > 0 && sum % 10 == 0;
    }

    private static string Digits(string value) => new(value.Where(char.IsAsciiDigit).ToArray());

    // Number boundaries shared by both rules:
    // not preceded by a word char, '*', '$', a digit+[.,/] (amounts, dates) or word+'-' (prefixed ids like TM-2026-08812);
    // not an ISO date; not followed by a word char, '*', [.,/]+digit or '-'+word.
    private const string Before = @"(?<![\w*$]|\d[.,/]|\w-)(?!\d{4}-\d{2}-\d{2}(?!\d))";
    private const string After = @"(?![\w*]|[.,/]\d|-\w)";

    [GeneratedRegex(Before + @"\d(?:[ -]?\d){12,18}" + After, RegexOptions.CultureInvariant)]
    private static partial Regex CardCandidate();

    // Keyword, then up to 30 non-digit characters on the same line, then 8–20 digits.
    [GeneratedRegex(
        @"(?<prefix>(?<!\p{L})(?:cuenta|cta|account|acct|tarjeta|card)(?!\p{L})[^\d\n]{0,30}?)(?<number>" + Before + @"\d(?:[ -]?\d){7,19}" + After + ")",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AccountNearKeyword();
}
