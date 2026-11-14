namespace MailInsights.Core.Cleaning;

/// <summary>
/// The sender and subject lines exactly as the agents show them inside the &lt;email&gt; envelope
/// ("From: Name &lt;address&gt;", "Subject: ..."). The prompt builder and the evidence validator both use these,
/// so evidence the model copies from a header line, label included, is checked against the same text it saw.
/// </summary>
public static class EmailHeaderLines
{
    public const string FromLabel = "From: ";
    public const string SubjectLabel = "Subject: ";

    /// <summary>"From: Name &lt;address&gt;", with numbers masked and email tags neutralized.</summary>
    public static string From(CleanEmail email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return FromLabel + UntrustedContent.Sanitize(email.From.ToString());
    }

    /// <summary>"Subject: ...", with email tags neutralized (the subject is already masked by the cleaner).</summary>
    public static string Subject(CleanEmail email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return SubjectLabel + UntrustedContent.Neutralize(email.Subject);
    }
}
