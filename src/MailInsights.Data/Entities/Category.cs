using MailInsights.Core.Categories;

namespace MailInsights.Data.Entities;

/// <summary>
/// A user-defined category. Lives only in the database: names and descriptions are personal configuration and are
/// never logged or sent to telemetry (ids only). Classifications point to it by id, so renaming never breaks history.
/// A category with classifications can only be archived (<see cref="IsActive"/> = false); an unused one can be
/// soft-deleted (<see cref="DeletedAt"/>), which hides it everywhere and frees its name.
/// </summary>
public sealed class Category
{
    public int Id { get; set; }

    public required string Name { get; set; }

    /// <summary>What the classifier model reads: what belongs in the category and what does not.</summary>
    public required string Description { get; set; }

    /// <summary>"#rrggbb".</summary>
    public string Color { get; set; } = DefaultColor;

    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;

    public ExtractionType ExtractionType { get; set; }

    /// <summary>True only for Other, the fallback: it cannot be deleted, renamed or archived.</summary>
    public bool IsSystem { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>UTC; set by a (soft) delete. Deleted categories are never shown, used or exported.</summary>
    public DateTime? DeletedAt { get; set; }

    public List<Rule> Rules { get; set; } = [];

    public const string DefaultColor = "#6b7280";

    public CategoryDefinition ToDefinition() =>
        new(Id, Name, Description, ExtractionType, IsSystem, SortOrder);
}
