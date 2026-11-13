namespace MailInsights.Tests.Support;

/// <summary>A clock frozen at one UTC instant, so date checks are deterministic.</summary>
internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    /// <summary>The day the Phase 3 tests were written: after every email in the dataset.</summary>
    public static FixedTimeProvider Default { get; } = new(new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero));

    public override DateTimeOffset GetUtcNow() => utcNow;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
