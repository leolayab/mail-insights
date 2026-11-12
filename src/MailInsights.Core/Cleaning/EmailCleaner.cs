using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MailInsights.Core.Cleaning;

/// <summary>
/// Deterministic cleaning, in order: plain text (HTML converted when there is no text body),
/// URLs replaced by "[link: domain]", whitespace normalized, card and account numbers masked,
/// truncated at a word boundary. Money amounts, dates and order ids are kept for extraction.
/// </summary>
public static partial class EmailCleaner
{
    public const int MaxTextLength = 2_000;

    public static CleanEmail Clean(EmailMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var raw = !string.IsNullOrWhiteSpace(message.Body) ? message.Body : HtmlText.ToText(message.BodyHtml);

        var domains = new List<string>();
        var text = ReplaceUrls(raw, domains);
        text = NormalizeWhitespace(text);
        var (maskedText, maskedInText) = NumberMasker.Mask(text);
        var (truncated, wasTruncated) = Truncate(maskedText, MaxTextLength);

        var (subject, maskedInSubject) = NumberMasker.Mask(NormalizeWhitespace(message.Subject).Replace('\n', ' '));

        return new CleanEmail(
            message.Id,
            message.Sender ?? ParseSender(message.From),
            subject,
            truncated,
            wasTruncated,
            maskedInText + maskedInSubject,
            domains);
    }

    /// <summary>Replaces each URL with "[link: domain]" and collects distinct domains in order of appearance.</summary>
    public static string ReplaceUrls(string text, ICollection<string> domains)
    {
        ArgumentNullException.ThrowIfNull(domains);
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return Url().Replace(text, m =>
        {
            var url = m.Value;
            var trailing = url.Length - url.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']').Length;
            var core = url[..^trailing];
            var domain = DomainOf(core);
            if (domain is null)
            {
                return url;
            }

            if (!domains.Contains(domain))
            {
                domains.Add(domain);
            }

            return $"[link: {domain}]" + url[^trailing..];
        });
    }

    /// <summary>Collapses spaces and tabs, trims lines and removes blank lines.</summary>
    public static string NormalizeWhitespace(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var lines = text.ReplaceLineEndings("\n")
            .Split('\n')
            .Select(line => InlineSpace().Replace(line, " ").Trim())
            .Where(line => line.Length > 0);
        return string.Join('\n', lines);
    }

    private static (string Text, bool WasTruncated) Truncate(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return (text, false);
        }

        // Last whitespace that leaves at most maxLength characters before it.
        var cut = -1;
        for (var i = maxLength; i > 0; i--)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                cut = i;
                break;
            }
        }

        if (cut <= 0)
        {
            // One giant word: cut between whole visible characters.
            cut = 0;
            while (cut < text.Length)
            {
                var next = StringInfo.GetNextTextElementLength(text, cut);
                if (cut + next > maxLength)
                {
                    break;
                }

                cut += next;
            }
        }

        return (text[..cut].TrimEnd(), true);
    }

    private static string? DomainOf(string url)
    {
        var rest = url;
        var scheme = rest.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            rest = rest[(scheme + 3)..];
        }

        var end = rest.IndexOfAny(['/', '?', '#']);
        var host = end >= 0 ? rest[..end] : rest;
        var at = host.LastIndexOf('@');
        if (at >= 0)
        {
            host = host[(at + 1)..];
        }

        var colon = host.IndexOf(':');
        if (colon >= 0)
        {
            host = host[..colon];
        }

        host = host.Trim('.').ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            host = host[4..];
        }

        return host.Contains('.') ? host : null;
    }

    private static EmailAddress ParseSender(string from)
    {
        var match = DisplaySender().Match(from ?? string.Empty);
        return match.Success
            ? new EmailAddress(match.Groups["name"].Value.Trim().Trim('"').Trim(), match.Groups["address"].Value.Trim())
            : new EmailAddress(string.Empty, (from ?? string.Empty).Trim());
    }

    // http(s):// or www. URLs, or a bare domain followed by a path (academianexo.example/python).
    // A bare domain without a path is left as text so names like "laura.gomez" are not links.
    [GeneratedRegex(
        @"(?<![@\w.\-/])(?:(?:https?://|www\.)[^\s<>""'\[\]]+|(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,}/[^\s<>""'\[\]]*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Url();

    [GeneratedRegex(@"[^\S\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex InlineSpace();

    [GeneratedRegex(@"^\s*(?<name>.*?)\s*<(?<address>[^<>]+)>\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex DisplaySender();
}
