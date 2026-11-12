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
        var result = DigitRun().Replace(text, m =>
        {
            var (masked, cards) = MaskCardsInRun(m.Value);
            count += cards;
            return masked;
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

    /// <summary>
    /// A run of digit groups ("4111 1111 1111 1111 123") can hold a card next to other numbers.
    /// Tries every span of whole groups, earliest start first and longest span first, and masks each
    /// span of 13–19 digits that passes Luhn. Groups outside a card are kept as they are.
    /// </summary>
    private static (string Text, int Cards) MaskCardsInRun(string run)
    {
        var groups = DigitGroup().Matches(run);
        var sb = new System.Text.StringBuilder(run.Length);
        var cards = 0;
        var copiedUpTo = 0;
        var i = 0;
        while (i < groups.Count)
        {
            var end = LongestCardSpan(groups, i);
            if (end < 0)
            {
                i++;
                continue;
            }

            var first = groups[i];
            var last = groups[end];
            var digits = string.Concat(Enumerable.Range(i, end - i + 1).Select(g => groups[g].Value));
            sb.Append(run, copiedUpTo, first.Index - copiedUpTo);
            sb.Append("**** **** **** ").Append(digits[^VisibleDigits..]);
            copiedUpTo = last.Index + last.Length;
            cards++;
            i = end + 1;
        }

        sb.Append(run, copiedUpTo, run.Length - copiedUpTo);
        return (sb.ToString(), cards);
    }

    /// <summary>Index of the last group of the longest card starting at group <paramref name="start"/>, or -1.</summary>
    private static int LongestCardSpan(MatchCollection groups, int start)
    {
        var lengths = new List<int>();
        var total = 0;
        for (var g = start; g < groups.Count && total < 19; g++)
        {
            total += groups[g].Length;
            lengths.Add(total);
        }

        for (var k = lengths.Count - 1; k >= 0; k--)
        {
            if (lengths[k] is < 13 or > 19)
            {
                continue;
            }

            var digits = string.Concat(Enumerable.Range(start, k + 1).Select(g => groups[g].Value));
            if (PassesLuhn(digits))
            {
                return start + k;
            }
        }

        return -1;
    }

    private static string Digits(string value) => new(value.Where(char.IsAsciiDigit).ToArray());

    // Money context: a currency symbol, or a currency code or word (any case) on its own.
    private const string Currency =
        @"(?:[$€£¥]|(?<!\p{L})(?i:cop|usd|eur|mxn|clp|pen|ars|brl|gbp|pesos|d[oó]lares|dollars)(?!\p{L}))";

    // Number boundaries shared by both rules:
    // not preceded by a word char, '*', a digit+[.,/] (amounts, dates), word+'-' (prefixed ids like TM-2026-08812),
    // or money context with optional spaces ("$1.250.000", "$ 12345678", "COP 12345678");
    // not an ISO date; not followed by a word char, '*', [.,/]+digit or '-'+word.
    private const string Before =
        @"(?<![\w*]|\d[.,/]|\w-)(?<!" + Currency + @"[^\S\n]*)(?!\d{4}-\d{2}-\d{2}(?!\d))";
    private const string After = @"(?![\w*]|[.,/]\d|-\w)";

    // Account numbers are also not followed by money context ("12345678 COP", "12345678 pesos").
    private const string NotAmountAfter = @"(?![^\S\n]*" + Currency + ")";

    // The whole run of digit groups separated by single spaces or dashes, at least 13 digits.
    [GeneratedRegex(Before + @"\d(?:[ -]?\d){12,}" + After, RegexOptions.CultureInvariant)]
    private static partial Regex DigitRun();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DigitGroup();

    // Keyword, then up to 30 non-digit characters on the same line, then 8–20 digits
    // (not the digits right after a masked card, like the "2026" in "**** **** **** 1111-2026").
    [GeneratedRegex(
        @"(?<prefix>(?<!\p{L})(?:cuenta|cta|account|acct|tarjeta|card)(?!\p{L})[^\d\n]{0,30}?)(?<number>" + Before + @"(?<!\*[ -])\d(?:[ -]?\d){7,19}" + After + NotAmountAfter + ")",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AccountNearKeyword();
}
