using System.Globalization;
using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;
using Google.Apis.Gmail.v1.Data;
using MailInsights.Core;
using MailInsights.Core.Cleaning;

namespace MailInsights.Mail.Gmail;

/// <summary>
/// Turns a Gmail API message (format=full or metadata) into an <see cref="EmailMessage"/> (BCL only, no I/O).
/// Walks nested multipart parts, prefers text/plain and falls back to text/html, decodes base64url bodies in their
/// charset (UTF-8, ISO-8859-1, Windows-1252, ...), decodes RFC 2047 headers, and keeps attachment FILE NAMES only:
/// attachment bodies are never requested or read. Output is raw (unmasked) for deterministic C# code.
/// </summary>
public static partial class GmailMimeParser
{
    static GmailMimeParser() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static EmailMessage Parse(Message message, string id, int maxBodyChars)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBodyChars, 1);
        var payload = message.Payload ?? new MessagePart();
        var headers = payload.Headers ?? [];

        var sender = ParseAddress(Header(headers, "From"));
        var to = ParseAddressList(Header(headers, "To"));
        var subject = DecodeHeader(Header(headers, "Subject")).Trim();

        var plain = FindBody(payload, "text/plain");
        var html = FindBody(payload, "text/html");
        var attachments = new List<string>();
        CollectAttachments(payload, attachments);

        var body = plain ?? (html is null ? string.Empty : HtmlText.ToText(html));
        return new EmailMessage(id, sender.ToString(), subject, Cap(body, maxBodyChars), ReceivedAt(message))
        {
            Sender = sender,
            To = to,
            BodyHtml = html is null ? null : Cap(html, maxBodyChars),
            Attachments = attachments,
        };
    }

    /// <summary>Summary from a format=metadata message: From, Subject, internalDate and Gmail's snippet.</summary>
    public static EmailSummary ParseSummary(Message message, string id)
    {
        ArgumentNullException.ThrowIfNull(message);
        var headers = message.Payload?.Headers ?? [];
        var snippet = System.Net.WebUtility.HtmlDecode(message.Snippet ?? string.Empty);
        return new EmailSummary(
            id,
            ParseAddress(Header(headers, "From")),
            DecodeHeader(Header(headers, "Subject")).Trim(),
            ReceivedAt(message),
            // Mask before truncating so a number crossing the cutoff never leaks partially.
            Snippet.From(SensitiveDataMasker.Mask(snippet)));
    }

    /// <summary>internalDate (ms since the epoch, when Gmail received it); the epoch when missing.</summary>
    public static DateTimeOffset ReceivedAt(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return DateTimeOffset.FromUnixTimeMilliseconds(message.InternalDate ?? 0);
    }

    public static string Header(IEnumerable<MessagePartHeader> headers, string name) =>
        headers.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))?.Value ?? string.Empty;

    /// <summary>Base64url (RFC 4648 §5) with or without padding.</summary>
    public static byte[] DecodeBase64Url(string? data)
    {
        if (string.IsNullOrEmpty(data))
        {
            return [];
        }

        var text = data.Trim().Replace('-', '+').Replace('_', '/');
        text = text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=');
        return Convert.FromBase64String(text);
    }

    /// <summary>The charset of a Content-Type value, or UTF-8 when it is missing or unknown.</summary>
    public static Encoding EncodingOf(string? contentType)
    {
        var charset = CharsetOf(contentType);
        if (charset is null)
        {
            return Encoding.UTF8;
        }

        try
        {
            return Encoding.GetEncoding(charset);
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }

    /// <summary>Decodes RFC 2047 encoded words (=?charset?B|Q?text?=); plain text is returned as is.</summary>
    public static string DecodeHeader(string? value)
    {
        if (string.IsNullOrEmpty(value) || !value.Contains("=?", StringComparison.Ordinal))
        {
            return value ?? string.Empty;
        }

        // Whitespace between two adjacent encoded words is not part of the text.
        var joined = AdjacentWords().Replace(value, "$1$2");
        return EncodedWord().Replace(joined, m =>
        {
            Encoding encoding;
            try
            {
                encoding = Encoding.GetEncoding(m.Groups["charset"].Value.Split('*')[0]);
            }
            catch (ArgumentException)
            {
                return m.Value;
            }

            var text = m.Groups["text"].Value;
            try
            {
                var bytes = m.Groups["enc"].Value is "B" or "b" ? Convert.FromBase64String(text) : DecodeQ(text);
                return encoding.GetString(bytes);
            }
            catch (FormatException)
            {
                return m.Value;
            }
        });
    }

    public static EmailAddress ParseAddress(string? value)
    {
        var decoded = DecodeHeader(value).Trim();
        if (decoded.Length == 0)
        {
            return new EmailAddress(string.Empty, string.Empty);
        }

        try
        {
            var address = new MailAddress(decoded);
            return new EmailAddress(address.DisplayName.Trim(), address.Address);
        }
        catch (FormatException)
        {
            return new EmailAddress(string.Empty, decoded);
        }
    }

    public static IReadOnlyList<EmailAddress> ParseAddressList(string? value)
    {
        var decoded = DecodeHeader(value).Trim();
        if (decoded.Length == 0)
        {
            return [];
        }

        try
        {
            var collection = new MailAddressCollection { decoded };
            return collection.Select(a => new EmailAddress(a.DisplayName.Trim(), a.Address)).ToList();
        }
        catch (FormatException)
        {
            return decoded.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(ParseAddress).ToList();
        }
    }

    /// <summary>The first inline (not attachment) part of <paramref name="mimeType"/>, depth first.</summary>
    private static string? FindBody(MessagePart part, string mimeType)
    {
        if (IsAttachment(part))
        {
            return null;
        }

        if (string.Equals(part.MimeType, mimeType, StringComparison.OrdinalIgnoreCase) && part.Body?.Data is { Length: > 0 } data)
        {
            var headers = part.Headers ?? [];
            return EncodingOf(Header(headers, "Content-Type")).GetString(DecodeBase64Url(data));
        }

        foreach (var child in part.Parts ?? [])
        {
            if (FindBody(child, mimeType) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static void CollectAttachments(MessagePart part, List<string> names)
    {
        if (!string.IsNullOrWhiteSpace(part.Filename))
        {
            names.Add(DecodeHeader(part.Filename).Trim());
        }

        foreach (var child in part.Parts ?? [])
        {
            CollectAttachments(child, names);
        }
    }

    private static bool IsAttachment(MessagePart part) =>
        !string.IsNullOrWhiteSpace(part.Filename)
        || Header(part.Headers ?? [], "Content-Disposition").TrimStart().StartsWith("attachment", StringComparison.OrdinalIgnoreCase);

    private static string? CharsetOf(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return null;
        }

        try
        {
            return new System.Net.Mime.ContentType(contentType).CharSet is { Length: > 0 } charset ? charset.Trim('"', ' ') : null;
        }
        catch (FormatException)
        {
            var match = CharsetParameter().Match(contentType);
            return match.Success ? match.Groups[1].Value : null;
        }
    }

    private static byte[] DecodeQ(string text)
    {
        var bytes = new List<byte>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '_')
            {
                bytes.Add((byte)' ');
            }
            else if (c == '=' && i + 2 < text.Length
                && byte.TryParse(text.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                bytes.Add(b);
                i += 2;
            }
            else
            {
                bytes.Add((byte)c);
            }
        }

        return [.. bytes];
    }

    private static string Cap(string text, int max) => text.Length <= max ? text : text[..max];

    [GeneratedRegex(@"=\?(?<charset>[^?]+)\?(?<enc>[BbQq])\?(?<text>[^?]*)\?=", RegexOptions.CultureInvariant)]
    private static partial Regex EncodedWord();

    [GeneratedRegex(@"(\?=)\s+(=\?)", RegexOptions.CultureInvariant)]
    private static partial Regex AdjacentWords();

    [GeneratedRegex(@"charset\s*=\s*""?([^"";\s]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CharsetParameter();
}
