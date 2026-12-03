using System.Globalization;

namespace MailInsights.Core.Categories;

/// <summary>
/// Immutable snapshot of the ACTIVE categories, in display order (SortOrder, then Id). Taken once per run, so editing
/// categories during a run only affects the next one. Always contains exactly one system category (Other). Ids are
/// unique; names are not enforced here (the API rejects duplicates), so a hand-edited database can never block a run.
/// </summary>
public sealed class CategorySet
{
    private readonly Dictionary<int, CategoryDefinition> _byId;

    public CategorySet(IEnumerable<CategoryDefinition> activeCategories)
    {
        ArgumentNullException.ThrowIfNull(activeCategories);
        Active = activeCategories
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Id)
            .ToList();

        var systems = Active.Where(c => c.IsSystem).ToList();
        if (systems.Count != 1)
        {
            throw new ArgumentException("A category set needs exactly one system category (Other).", nameof(activeCategories));
        }

        _byId = new Dictionary<int, CategoryDefinition>();
        foreach (var category in Active)
        {
            if (!_byId.TryAdd(category.Id, category))
            {
                throw new ArgumentException($"Duplicate category id {category.Id}.", nameof(activeCategories));
            }
        }

        Other = systems[0];
    }

    /// <summary>Active categories in display order.</summary>
    public IReadOnlyList<CategoryDefinition> Active { get; }

    /// <summary>The system fallback category.</summary>
    public CategoryDefinition Other { get; }

    /// <summary>True when at least one active category exists besides Other (runs need one).</summary>
    public bool HasUserCategories => Active.Count > 1;

    public CategoryDefinition? Find(int id) => _byId.GetValueOrDefault(id);

    public bool IsActive(int id) => _byId.ContainsKey(id);

    /// <summary>The first active category (display order) with this name, compared like <see cref="CategoryDefinition.SameName"/>.</summary>
    public CategoryDefinition? FindByName(string? name) =>
        name is null ? null : Active.FirstOrDefault(c => CategoryDefinition.SameName(c.Name, name));

    public ExtractionType ExtractionOf(int id) => Find(id)?.ExtractionType ?? ExtractionType.None;

    /// <summary>The model's answer is an id as text ("4"). Only an active id resolves; anything else is null.</summary>
    public CategoryDefinition? Resolve(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)
            || !int.TryParse(modelId.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }

        return Find(id);
    }

    /// <summary>Position in display order (for stable tie-breaking).</summary>
    public int IndexOf(int id)
    {
        for (var i = 0; i < Active.Count; i++)
        {
            if (Active[i].Id == id)
            {
                return i;
            }
        }

        return int.MaxValue;
    }
}
