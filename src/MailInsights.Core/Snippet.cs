using System.Globalization;
using System.Text;

namespace MailInsights.Core;

public static class Snippet
{
    // Extra chars read past the limit so the last visible character before the cut is seen whole.
    private const int Lookahead = 32;

    /// <summary>
    /// Collapses whitespace and truncates to at most <paramref name="maxLength"/> UTF-16 units (ellipsis included).
    /// Cuts only between whole visible characters (grapheme clusters), so emoji, skin tones,
    /// joined emoji and combining accents are never split.
    /// </summary>
    public static string From(string? text, int maxLength = MailLimits.MaxSnippetLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 1);
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var collapsed = Collapse(text, maxLength + Lookahead);
        if (collapsed.Length <= maxLength)
        {
            return collapsed;
        }

        var budget = maxLength - 1; // room for the ellipsis
        var cut = 0;
        while (cut < collapsed.Length)
        {
            var next = StringInfo.GetNextTextElementLength(collapsed, cut);
            if (cut + next > budget)
            {
                break;
            }

            cut += next;
        }

        return collapsed[..cut].TrimEnd() + "…";
    }

    private static string Collapse(string text, int stopAfter)
    {
        var sb = new StringBuilder(Math.Min(text.Length, stopAfter + 1));
        var pendingSpace = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }

            sb.Append(ch);
            if (sb.Length > stopAfter)
            {
                break;
            }
        }

        return sb.ToString();
    }
}
