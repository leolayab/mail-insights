using MailInsights.Core.Rules;

namespace MailInsights.Data.Entities;

/// <summary>
/// A rule of one category. Lives only in the database: <see cref="Value"/> and <see cref="Note"/> are personal
/// configuration, never logged or sent to telemetry (rules are named by id). Deleted with its category row.
/// </summary>
public sealed class Rule
{
    public int Id { get; set; }

    public int CategoryId { get; set; }

    public Category? Category { get; set; }

    public RuleType Type { get; set; }

    /// <summary>Normalized by RuleValueValidator (domains and addresses lower-case).</summary>
    public required string Value { get; set; }

    /// <summary>Greater than 0.</summary>
    public double Weight { get; set; }

    /// <summary>Subtracts its weight from the category instead of adding it.</summary>
    public bool IsExclusion { get; set; }

    public bool IsActive { get; set; } = true;

    public string? Note { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime UpdatedAt { get; set; }

    public const int NoteMaxLength = 500;

    public RuleDefinition ToDefinition() => new(Id, CategoryId, Type, Value, Weight, IsExclusion);
}
