namespace MailInsights.Mail;

/// <summary>Mailbox addresses for display: never shown, logged or tagged in full.</summary>
public static class AccountAddress
{
    /// <summary>"leo.example@gmail.com" to "l***@gmail.com"; anything without a domain to "***".</summary>
    public static string Mask(string? address)
    {
        var text = address?.Trim() ?? string.Empty;
        var at = text.LastIndexOf('@');
        if (at <= 0 || at == text.Length - 1)
        {
            return "***";
        }

        return $"{text[0]}***@{text[(at + 1)..].ToLowerInvariant()}";
    }
}
