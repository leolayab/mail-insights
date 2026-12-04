using MailInsights.Core.Rules;
using MailInsights.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace MailInsights.Data;

/// <summary>
/// In-memory copy of the active rules, trusted senders and settings, shared by every run (a singleton). Any write to
/// rules, trusted senders, settings or categories calls <see cref="Invalidate"/> after it is committed; the next read
/// loads again. A load that races with an invalidation is used once but never cached.
/// </summary>
public sealed class RuleConfigCache
{
    private long _version;
    private int _loads;
    private Holder? _holder;

    /// <summary>How many times the configuration was read from the database (for tests).</summary>
    public int Loads => Volatile.Read(ref _loads);

    public void Invalidate()
    {
        Interlocked.Increment(ref _version);
        Volatile.Write(ref _holder, null);
    }

    public async Task<RuleConfig> GetAsync(AppDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var version = Interlocked.Read(ref _version);
        if (Volatile.Read(ref _holder) is { } holder && holder.Version == version)
        {
            return holder.Config;
        }

        var config = await LoadAsync(db, ct).ConfigureAwait(false);
        Interlocked.Increment(ref _loads);
        if (Interlocked.Read(ref _version) == version)
        {
            Volatile.Write(ref _holder, new Holder(version, config));
        }

        return config;
    }

    /// <summary>Active rules of active, non-deleted categories; every trusted sender; the settings row.</summary>
    public static async Task<RuleConfig> LoadAsync(AppDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rules = await db.Rules.AsNoTracking()
            .Where(r => r.IsActive && r.Category!.IsActive && r.Category.DeletedAt == null)
            .OrderBy(r => r.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var trusted = await db.TrustedSenders.AsNoTracking().OrderBy(t => t.Id).ToListAsync(ct).ConfigureAwait(false);
        var settings = await db.ClassificationSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Id == ClassificationSettings.SingletonId, ct).ConfigureAwait(false)
            ?? new ClassificationSettings();
        return new RuleConfig(
            rules.Select(r => r.ToDefinition()).ToList(),
            trusted.Select(t => t.ToDefinition()).ToList(),
            settings.ToSettings());
    }

    private sealed record Holder(long Version, RuleConfig Config);
}
