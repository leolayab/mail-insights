namespace MailInsights.Core.Categories;

/// <summary>
/// A user-defined category as the pipeline sees it. <see cref="Description"/> is what the classifier model reads.
/// Names and descriptions can reveal personal information: logs and telemetry use <see cref="Id"/> only.
/// </summary>
public sealed record CategoryDefinition(
    int Id,
    string Name,
    string Description,
    ExtractionType ExtractionType,
    bool IsSystem = false,
    int SortOrder = 0)
{
    /// <summary>The system fallback category: created by the migration, never deleted, renamed or archived.</summary>
    public const int OtherId = 1;

    public const string OtherName = "Other";

    public const int NameMaxLength = 50;

    public const int DescriptionMinLength = 20;

    public const int DescriptionMaxLength = 500;

    /// <summary>The description the migration gives the system category (editable afterwards).</summary>
    public const string OtherDescription =
        "Anything that fits no other category: personal mail, notifications, phishing and spam that match none of the categories above.";
}
