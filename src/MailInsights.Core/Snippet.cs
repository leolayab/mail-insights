using System.Text;

namespace MailInsights.Core;

public static class Snippet
{
    /// <summary>Collapses whitespace and truncates to at most <paramref name="maxLength"/> chars (ellipsis included).</summary>
    public static string From(string? text, int maxLength = MailLimits.MaxSnippetLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 1);
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(Math.Min(text.Length, maxLength + 1));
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
            if (sb.Length > maxLength)
            {
                break;
            }
        }

        if (sb.Length <= maxLength)
        {
            return sb.ToString();
        }

        return sb.ToString(0, maxLength - 1).TrimEnd() + "…";
    }
}
