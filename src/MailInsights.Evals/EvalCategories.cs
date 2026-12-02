using MailInsights.Core.Categories;
using MailInsights.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Evals;

/// <summary>
/// Evals run on the FICTIONAL demo set only: it is seeded into a temporary SQLite database (migrated like the real one)
/// and loaded back as the pipeline would load it, then the database is deleted. Labels and reports use category
/// names; results map the pipeline's category ids back to names here.
/// </summary>
public static class EvalCategories
{
    public static async Task<CategorySet> LoadDemoAsync(CancellationToken ct)
    {
        var folder = Path.Combine(Path.GetTempPath(), "mail-insights-evals-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>();
            DataSetup.Configure(options, Path.Combine(folder, "evals.db"));
            var db = new AppDbContext(options.Options);
            await using (db.ConfigureAwait(false))
            {
                await db.Database.MigrateAsync(ct).ConfigureAwait(false);
                await DemoCategorySeeder.SeedDemoAsync(db, DateTime.UtcNow, ct).ConfigureAwait(false);
                return await db.LoadActiveSetAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: a temp folder left behind holds only the demo set.
            }
        }
    }

    /// <summary>The category's name, or "#id" for an id that is not in the set.</summary>
    public static string NameOf(CategorySet categories, int id)
    {
        ArgumentNullException.ThrowIfNull(categories);
        return categories.Find(id)?.Name ?? "#" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Report order: the demo set's display order first, then any other name alphabetically.</summary>
    public static IReadOnlyList<string> Ordered(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var known = DemoCategories.Set.Active.Select(c => c.Name).ToList();
        return known
            .Concat(names.Where(n => !known.Contains(n, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            .ToList();
    }

    /// <summary>Every label must name a category of the set; a typo would otherwise count as a silent miss.</summary>
    public static void RequireKnown(CategorySet categories, IEnumerable<string> labelCategories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        ArgumentNullException.ThrowIfNull(labelCategories);
        var unknown = labelCategories.Where(n => categories.FindByName(n) is null).Distinct(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
        {
            throw new InvalidDataException($"Labels use categories that are not in the demo set: {string.Join(", ", unknown)}");
        }
    }
}
