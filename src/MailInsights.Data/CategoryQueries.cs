using MailInsights.Core.Categories;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Data;

public static class CategoryQueries
{
    /// <summary>Categories that are not soft-deleted (active and archived).</summary>
    public static IQueryable<Category> Visible(this DbSet<Category> categories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        return categories.Where(c => c.DeletedAt == null);
    }

    /// <summary>A snapshot of the active categories for one run (or one request).</summary>
    public static async Task<CategorySet> LoadActiveSetAsync(this AppDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var active = await db.Categories
            .AsNoTracking()
            .Where(c => c.DeletedAt == null && c.IsActive)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return new CategorySet(active.Select(c => c.ToDefinition()));
    }
}

/// <summary>
/// Puts the FICTIONAL demo categories in a database. Used by tests and evals on temporary databases, and by the
/// "Start from template" choice (without fixed ids). Never called automatically on a real database.
/// </summary>
public static class DemoCategorySeeder
{
    /// <summary>
    /// Seeds the demo set with the fixed ids of <see cref="DemoCategories"/> into a freshly migrated database
    /// (tests and evals only), and records the setup choice as Template.
    /// </summary>
    public static async Task SeedDemoAsync(AppDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        db.Categories.AddRange(Build(nowUtc, withFixedIds: true));
        await MarkOtherLastAsync(db, ct).ConfigureAwait(false);
        await RecordChoiceAsync(db, CategorySetupChoice.Template, nowUtc, ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The template categories (no rules), ids assigned by the database.</summary>
    public static IReadOnlyList<Category> Build(DateTime nowUtc, bool withFixedIds = false) =>
        DemoCategories.Template
            .Select((c, i) => new Category
            {
                Id = withFixedIds ? c.Id : 0,
                Name = c.Name,
                Description = c.Description,
                Color = c.Color,
                SortOrder = i,
                IsActive = true,
                ExtractionType = c.ExtractionType,
                CreatedAt = nowUtc,
                UpdatedAt = nowUtc,
            })
            .ToList();

    /// <summary>Other goes after the template categories in display order.</summary>
    public static async Task MarkOtherLastAsync(AppDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var other = await db.Categories.SingleAsync(c => c.IsSystem, ct).ConfigureAwait(false);
        other.SortOrder = DemoCategories.Template.Count;
    }

    public static async Task RecordChoiceAsync(AppDbContext db, CategorySetupChoice choice, DateTime nowUtc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var state = await db.AppStates.SingleAsync(s => s.Id == AppState.SingletonId, ct).ConfigureAwait(false);
        state.CategorySetupChoice = choice;
        state.CategorySetupAt = nowUtc;
    }
}
