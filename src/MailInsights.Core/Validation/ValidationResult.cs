namespace MailInsights.Core.Validation;

public enum IssueSeverity
{
    Error,
    Warning,
}

/// <summary>One finding about an extraction. Holds only a code and a field name, never evidence text.</summary>
public sealed record ValidationIssue(string Code, string Field, IssueSeverity Severity);

/// <summary><see cref="IsValid"/> is false when any issue is an error; warnings alone keep it valid.</summary>
public sealed record ValidationResult(bool IsValid, IReadOnlyList<ValidationIssue> Issues)
{
    public static ValidationResult From(IReadOnlyList<ValidationIssue> issues) =>
        new(issues.All(i => i.Severity != IssueSeverity.Error), issues);
}

public static class ValidationCodes
{
    /// <summary>The normalized evidence is not in the normalized email subject or text.</summary>
    public const string EvidenceNotFound = "EvidenceNotFound";

    /// <summary>The value differs from what deterministic parsing reads in its evidence.</summary>
    public const string ValueMismatch = "ValueMismatch";

    /// <summary>
    /// The evidence exists but does not state the value: a currency with no marker or pattern, a type without
    /// statement/alert wording, or a period without a readable month or quarter.
    /// </summary>
    public const string ValueNotConfirmed = "ValueNotConfirmed";

    /// <summary>A required field is null.</summary>
    public const string MissingField = "MissingField";

    /// <summary>The value is out of range (amount &lt;= 0, unknown currency, date out of window, bad period or type).</summary>
    public const string InvalidValue = "InvalidValue";

    /// <summary>Warning: the amount evidence has no total keyword, so it may be a subtotal.</summary>
    public const string TotalNotConfirmed = "TotalNotConfirmed";
}
