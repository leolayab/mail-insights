using MailInsights.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Tests.Support;

/// <summary>A migrated SQLite file in a temp folder, deleted on dispose.</summary>
internal sealed class TempDatabase : IDisposable
{
    /// <param name="seedDemoCategories">Seed the FICTIONAL demo categories (fixed ids); false leaves only Other.</param>
    /// <param name="seedDemoRules">Also seed the demo rules, trusted senders and settings (data/demo/demo-config.json).</param>
    public TempDatabase(bool seedDemoCategories = true, bool seedDemoRules = false)
    {
        Folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mail-insights-db-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        Path = System.IO.Path.Combine(Folder, "test.db");
        using var db = CreateContext();
        db.Database.Migrate();
        if (seedDemoRules)
        {
            MailInsights.Data.Config.DemoConfigSeeder.SeedAsync(db, RepoPaths.DemoConfigFile, TimeProvider.System, CancellationToken.None).GetAwaiter().GetResult();
        }
        else if (seedDemoCategories)
        {
            DemoCategorySeeder.SeedDemoAsync(db, DateTime.UtcNow, CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    public string Folder { get; }

    public string Path { get; }

    public AppDbContext CreateContext()
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        DataSetup.Configure(builder, Path);
        return new AppDbContext(builder.Options);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (IOException)
        {
            // Best effort on platforms that keep the file open a little longer.
        }
    }
}
