using FluentAssertions;
using MailInsights.Core.Categories;
using MailInsights.Core.Rules;
using MailInsights.Data;
using MailInsights.Data.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MailInsights.Tests.Integration.Data;

/// <summary>Rule values become case-sensitive in the database (regexes depend on case); existing rules are kept.</summary>
[Trait("Category", "Integration")]
public sealed class RuleValueCaseMigrationTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mail-insights-mig-" + Guid.NewGuid().ToString("N"));

    public RuleValueCaseMigrationTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    [Fact]
    public async Task Existing_rules_survive_and_regexes_differing_only_in_case_can_both_be_stored()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DataSetup.Configure(options, Path.Combine(_folder, "old.db"));
        await using var db = new AppDbContext(options.Options);
        var migrations = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(migrations.Single(m => m.EndsWith("_CategoryRules", StringComparison.Ordinal)));
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Rules" ("CategoryId", "Type", "Value", "Weight", "IsExclusion", "IsActive", "Note", "CreatedAt", "UpdatedAt")
            VALUES (1, 'SubjectRegex', '^\d+$', 2, 0, 1, 'kept', '2026-12-03 00:00:00', '2026-12-03 00:00:00');
            """);

        await db.Database.MigrateAsync();

        var kept = await db.Rules.AsNoTracking().SingleAsync();
        kept.Value.Should().Be(@"^\d+$");
        kept.Note.Should().Be("kept");
        db.Rules.Add(new Rule { CategoryId = CategoryDefinition.OtherId, Type = RuleType.SubjectRegex, Value = @"^\D+$", Weight = 2 });
        await db.SaveChangesAsync();
        (await db.Rules.CountAsync()).Should().Be(2);
    }
}
