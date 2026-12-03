using MailInsights.Core.Categories;
using MailInsights.Core.Rules;

namespace MailInsights.Data.Config;

/// <summary>
/// A configuration backup: categories (with their rules), trusted senders and settings. Categories and rules are
/// matched by NAME and value, never by id, so a file moves between databases. A real export is personal data: it
/// belongs in a git-ignored *.mailinsights-config.json file only.
/// </summary>
public sealed record ConfigDocument(
    string? Format,
    int Version,
    DateTimeOffset? ExportedAt,
    ConfigSettings? Settings,
    IReadOnlyList<ConfigCategory>? Categories,
    IReadOnlyList<ConfigTrustedSender>? TrustedSenders)
{
    public const string FormatName = "mailinsights-config";
    public const int CurrentVersion = 1;
}

public sealed record ConfigSettings(double MinConfidence, double MinMargin, double MinEvidence);

/// <summary>
/// Omitted fields keep the existing value when the category exists (merge or replace); a new category needs a
/// description. The system category is the entry with IsSystem = true or the name of the existing system category.
/// </summary>
public sealed record ConfigCategory(
    string Name,
    string? Description = null,
    string? Color = null,
    int? SortOrder = null,
    bool? IsActive = null,
    ExtractionType? ExtractionType = null,
    bool? IsSystem = null,
    IReadOnlyList<ConfigRule>? Rules = null);

public sealed record ConfigRule(RuleType Type, string Value, double Weight, bool IsExclusion = false, bool IsActive = true, string? Note = null);

public sealed record ConfigTrustedSender(string Domain, string OrganizationName, SenderKind Kind);

public enum ImportMode
{
    /// <summary>The file becomes the configuration: missing categories are archived (or deleted when unused), rules and trusted senders are replaced.</summary>
    Replace,

    /// <summary>The file is added: categories and trusted senders are updated or created, rules are added or updated; nothing is removed.</summary>
    Merge,
}

/// <summary>What an import changed (counts only: never names or values).</summary>
public sealed record ImportSummary(
    int CategoriesCreated,
    int CategoriesUpdated,
    int CategoriesArchived,
    int CategoriesDeleted,
    int RulesCreated,
    int RulesUpdated,
    int RulesDeleted,
    int TrustedSendersCreated,
    int TrustedSendersUpdated,
    int TrustedSendersDeleted,
    bool SettingsUpdated);
