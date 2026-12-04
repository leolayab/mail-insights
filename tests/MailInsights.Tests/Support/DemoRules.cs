using MailInsights.Core.Rules;
using MailInsights.Data;

namespace MailInsights.Tests.Support;

/// <summary>
/// The demo rules (data/demo/demo-config.json) as a run loads them: seeded once into a temporary database with the
/// demo categories, read back through RuleConfigCache.LoadAsync, then the database is deleted.
/// </summary>
internal static class DemoRules
{
    private static readonly Lazy<RuleConfig> Loaded = new(() =>
    {
        using var temp = new TempDatabase(seedDemoRules: true);
        using var db = temp.CreateContext();
        return RuleConfigCache.LoadAsync(db, CancellationToken.None).GetAwaiter().GetResult();
    });

    public static RuleConfig Config => Loaded.Value;
}
