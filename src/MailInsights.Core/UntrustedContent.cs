using System.Text.RegularExpressions;

namespace MailInsights.Core;

/// <summary>
/// Marks email content as untrusted data for models: wraps it in an &lt;email&gt; envelope and
/// escapes any email tag inside the content so it cannot close or fake the envelope.
/// </summary>
public static partial class UntrustedContent
{
    /// <summary>Escapes &lt;email ...&gt; and &lt;/email&gt; tags (any case or spacing) in untrusted text.</summary>
    public static string Neutralize(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : EmailTagStart().Replace(text, "&lt;");

    /// <summary>Masks sensitive numbers, then neutralizes email tags. For short fields like subject or sender name.</summary>
    public static string Sanitize(string? text) => Neutralize(SensitiveDataMasker.Mask(text));

    /// <summary>Wraps already-masked content in &lt;email id="..."&gt;...&lt;/email&gt;.</summary>
    public static string Wrap(string id, string? content) =>
        $"<email id=\"{EscapeAttribute(id)}\">\n{Neutralize(content)}\n</email>";

    private static string EscapeAttribute(string value) => value
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal);

    [GeneratedRegex(@"<(?=\s*/?\s*email\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmailTagStart();
}
