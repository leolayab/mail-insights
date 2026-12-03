using MailInsights.Core.Categories;
using MailInsights.Core.Rules;
using MailInsights.Data;
using MailInsights.Data.Config;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Evals;

/// <summary>
/// Evals run on the FICTIONAL demo set only: the demo categories and the demo rules (data/demo/demo-config.json) are
/// seeded into a temporary SQLite database (migrated like the real one) and loaded back as a run would load them, then
/// the database is deleted. Labels and reports use category
/// names; results map the pipeline's category ids back to names here.
/// </summary>
public static class EvalCategories
{
    /// <param name="fixturePath">The demo configuration (rules, trusted senders, settings), data/demo/demo-config.json.</param>
    public static async Task<DemoSet> LoadDemoAsync(string fixturePath, CancellationToken ct)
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
                await DemoConfigSeeder.SeedAsync(db, fixturePath, TimeProvider.System, ct).ConfigureAwait(false);
                return new DemoSet(await db.LoadActiveSetAsync(ct).ConfigureAwait(false), await RuleConfigCache.LoadAsync(db, ct).ConfigureAwait(false));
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

/// <summary>The demo categories and rules as a run sees them.</summary>
public sealed record DemoSet(CategorySet Categories, RuleConfig Rules);
