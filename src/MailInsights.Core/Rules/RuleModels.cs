namespace MailInsights.Core.Rules;

/// <summary>Who a trusted sender is. It says WHO sent an email (and drives spoofing detection), never WHAT it is.</summary>
public enum SenderKind
{
    Bank,
    Store,
    Education,
    Other,
}

/// <summary>What a rule looks at.</summary>
public enum RuleType
{
    /// <summary>The sender's domain or a subdomain of it (never a look-alike).</summary>
    SenderDomain,

    /// <summary>The exact sender address.</summary>
    SenderAddress,

    /// <summary>Whole words in the subject.</summary>
    SubjectContains,

    /// <summary>Whole words in the body.</summary>
    BodyContains,

    /// <summary>A regular expression on the subject (compiled with a timeout).</summary>
    SubjectRegex,
}

/// <summary>
/// One active rule of an active category. <see cref="Value"/> is user data and never leaves the engine: results name
/// rules by <see cref="Id"/>. An exclusion rule subtracts its weight from its category.
/// </summary>
public sealed record RuleDefinition(int Id, int CategoryId, RuleType Type, string Value, double Weight, bool IsExclusion = false);

/// <summary>A trusted domain (and its subdomains) and the organization that owns it.</summary>
public sealed record TrustedSenderDefinition(int Id, string Domain, string OrganizationName, SenderKind Kind);

/// <summary>The trusted sender as the classifier's system context describes it.</summary>
public sealed record TrustedSender(string Organization, SenderKind Kind);

/// <summary>
/// When the rules may decide. Confidence of a category = its score / max(total score, <see cref="MinEvidence"/>), so a
/// little evidence never reaches the threshold; the best category also needs <see cref="MinMargin"/> over the runner-up.
/// </summary>
public sealed record RuleSettings(double MinConfidence = 0.85, double MinMargin = 0.2, double MinEvidence = 3.0)
{
    public static RuleSettings Default { get; } = new();

    /// <summary>Field name -> error, empty when valid.</summary>
    public IReadOnlyDictionary<string, string> Validate()
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!(MinConfidence is > 0 and <= 1))
        {
            errors["minConfidence"] = "Must be greater than 0 and at most 1.";
        }

        if (!(MinMargin > 0) || !(MinMargin < MinConfidence))
        {
            errors["minMargin"] = "Must be greater than 0 and less than the minimum confidence.";
        }

        if (!(MinEvidence is > 0 and <= 100))
        {
            errors["minEvidence"] = "Must be greater than 0 and at most 100.";
        }

        return errors;
    }
}

/// <summary>Everything the rule engine needs, as loaded from the database (active rules only).</summary>
public sealed record RuleConfig(
    IReadOnlyList<RuleDefinition> Rules,
    IReadOnlyList<TrustedSenderDefinition> TrustedSenders,
    RuleSettings Settings)
{
    public static RuleConfig Empty { get; } = new([], [], RuleSettings.Default);
}
