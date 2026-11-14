namespace MailInsights.Core.Cleaning;

/// <summary>
/// The email exactly as the agents see it inside the &lt;email&gt; envelope: "From: Name &lt;address&gt;",
/// "Subject: ..." and the body. Each part gets a second masking pass with <see cref="SensitiveDataMasker"/>
/// (the cleaner's account rule only catches a number on the same line as its label) and email tags neutralized.
/// The prompt builder and the evidence validator both use these, so evidence is checked against the same text
/// the model saw and no unmasked number ever reaches a provider.
/// </summary>
public static class ModelFacingEmail
{
    public const string FromLabel = "From: ";
    public const string SubjectLabel = "Subject: ";

    /// <summary>"From: Name &lt;address&gt;", masked and neutralized.</summary>
    public static string From(CleanEmail email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return FromLabel + UntrustedContent.Sanitize(email.From.ToString());
    }

    /// <summary>"Subject: ...", masked and neutralized.</summary>
    public static string Subject(CleanEmail email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return SubjectLabel + UntrustedContent.Sanitize(email.Subject);
    }

    /// <summary>The cleaned body, masked and neutralized.</summary>
    public static string Body(CleanEmail email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return UntrustedContent.Sanitize(email.Text);
    }
}
