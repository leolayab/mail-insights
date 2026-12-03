using FluentAssertions;
using MailInsights.Core.Rules;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Tests.Integration.Data;

/// <summary>The CategoryRules migration creates the tables and the default settings, and no rules of any kind.</summary>
[Trait("Category", "Integration")]
public sealed class CategoryRulesMigrationTests
{
    [Fact]
    public async Task A_migrated_database_has_default_settings_and_no_rules_or_trusted_senders()
    {
        using var temp = new TempDatabase(seedDemoCategories: false);
        await using var db = temp.CreateContext();

        (await db.Rules.CountAsync()).Should().Be(0);
        (await db.TrustedSenders.CountAsync()).Should().Be(0);
        (await db.ClassificationSettings.SingleAsync()).ToSettings().Should().Be(RuleSettings.Default);
        (await db.Categories.CountAsync()).Should().Be(1, "only the system category Other");
    }
}
