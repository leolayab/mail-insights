using MailInsights.Core.Categories;
using MailInsights.Data.Entities;

namespace MailInsights.Api.Categories;

/// <summary>A category as the dashboard sees it. Times are UTC.</summary>
/// <param name="ClassificationCount">Emails classified in it now or before a review correction (history).</param>
public sealed record CategoryDto(
    int Id,
    string Name,
    string Description,
    string Color,
    int SortOrder,
    bool IsActive,
    ExtractionType ExtractionType,
    bool IsSystem,
    int ClassificationCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Create (name and description required) or update (omitted fields keep their value) a category.
/// The description is what the AI reads: say what belongs in the category and what does not (20 to 500 characters).
/// </summary>
public sealed record CategoryRequest(string? Name, string? Description, string? Color, ExtractionType? ExtractionType);

/// <summary>Every category id that is not deleted (active, archived and Other), in the new display order.</summary>
public sealed record CategoryOrderRequest(IReadOnlyList<int>? Ids);

/// <param name="Required">True until a setup choice is made while only Other exists: the dashboard asks how to start.</param>
/// <param name="CanRun">At least one active category besides Other exists; runs are refused (409) otherwise.</param>
public sealed record CategorySetupDto(bool Required, CategorySetupChoice? Choice, bool CanRun);

/// <summary>Empty: only record the choice. Template: create the generic categories (no rules).</summary>
public sealed record CategorySetupRequest(CategorySetupChoice? Mode);
