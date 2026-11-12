using System.Net;
using System.Text.RegularExpressions;

namespace MailInsights.Core.Cleaning;

/// <summary>
/// Minimal HTML to plain text for email bodies (BCL only): drops script, style and comments,
/// turns block tags and &lt;br&gt; into line breaks and table cells into spaces, keeps link targets as text so URL cleaning
/// can reduce them to domains, strips the remaining tags and decodes entities.
/// </summary>
public static partial class HtmlText
{
    public static string ToText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        var text = Hidden().Replace(html, " ");
        text = Anchor().Replace(text, m => $"{m.Groups["text"].Value} {m.Groups["href"].Value}");
        text = LineBreak().Replace(text, "\n");
        text = CellBreak().Replace(text, " ");
        text = Tag().Replace(text, string.Empty);
        return WebUtility.HtmlDecode(text).Replace(' ', ' ');
    }

    [GeneratedRegex(@"<(script|style|head|noscript)\b[^>]*>.*?</\1\s*>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Hidden();

    // Only absolute http(s) links: mailto, tel and relative links keep just their text.
    [GeneratedRegex(@"<a\b[^>]*?\bhref\s*=\s*([""'])(?<href>https?://[^""']*)\1[^>]*>(?<text>.*?)</a\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Anchor();

    [GeneratedRegex(@"<br\s*/?>|</?(p|div|tr|li|ul|ol|table|h[1-6]|blockquote|section|article|header|footer)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LineBreak();

    // Table cells become spaces (rows are already line breaks), so "Account number" and its value stay apart.
    [GeneratedRegex(@"</?(td|th)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CellBreak();

    [GeneratedRegex(@"<[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex Tag();
}
