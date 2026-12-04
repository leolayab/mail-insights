using FluentAssertions;
using MailInsights.Core.Backup;

namespace MailInsights.Tests.Unit.Core.Backup;

public sealed class BackupFileNameTests
{
    private static readonly TimeZoneInfo Bogota = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");

    [Fact]
    public void Name_is_the_execution_time_in_the_app_time_zone()
    {
        var instant = new DateTimeOffset(2026, 12, 4, 19, 35, 12, 678, TimeSpan.Zero);

        BackupFileName.Format(instant, Bogota, BackupKind.Manual).Should().Be("mailinsights-backup-2026-12-04_14-35-12.zip");
    }

    [Fact]
    public void Name_crosses_midnight_in_the_app_time_zone()
    {
        var instant = new DateTimeOffset(2026, 12, 5, 2, 0, 0, TimeSpan.Zero);

        BackupFileName.Format(instant, Bogota, BackupKind.Manual).Should().Be("mailinsights-backup-2026-12-04_21-00-00.zip");
    }

    [Theory]
    [InlineData("2026-07-01T10:00:00Z", "mailinsights-backup-2026-07-01_12-00-00.zip")] // summer, UTC+2
    [InlineData("2026-12-01T10:00:00Z", "mailinsights-backup-2026-12-01_11-00-00.zip")] // winter, UTC+1
    public void Name_follows_daylight_saving_time(string utc, string expected)
    {
        BackupFileName.Format(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture), Madrid, BackupKind.Manual)
            .Should().Be(expected);
    }

    [Fact]
    public void Name_has_no_characters_invalid_on_windows()
    {
        var name = BackupFileName.Format(DateTimeOffset.UtcNow, Bogota, BackupKind.PreMigration, 3);

        name.IndexOfAny([':', '\\', '/', '*', '?', '"', '<', '>', '|']).Should().Be(-1);
    }

    [Fact]
    public void Pre_migration_and_sequence_suffixes()
    {
        var local = new DateTime(2026, 12, 4, 14, 35, 12);

        BackupFileName.Format(local, BackupKind.PreMigration).Should().Be("mailinsights-backup-2026-12-04_14-35-12-premigration.zip");
        BackupFileName.Format(local, BackupKind.Manual, 2).Should().Be("mailinsights-backup-2026-12-04_14-35-12-2.zip");
        BackupFileName.Format(local, BackupKind.PreMigration, 12).Should().Be("mailinsights-backup-2026-12-04_14-35-12-premigration-12.zip");
    }

    [Fact]
    public void Sequence_starts_at_one()
    {
        var act = () => BackupFileName.Format(new DateTime(2026, 12, 4), BackupKind.Manual, 0);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(BackupKind.Manual, 1)]
    [InlineData(BackupKind.Manual, 2)]
    [InlineData(BackupKind.PreMigration, 1)]
    [InlineData(BackupKind.PreMigration, 10)]
    public void Formatted_names_parse_back(BackupKind kind, int sequence)
    {
        var local = new DateTime(2026, 12, 4, 14, 35, 12);
        var name = BackupFileName.Format(local, kind, sequence);

        BackupFileName.TryParse(name, out var info).Should().BeTrue();
        info.Should().Be(new BackupFileInfo(name, local, kind, sequence));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("notes.txt")]
    [InlineData("mailinsights-backup-2026-12-04_14-35-12.zip.tmp")]
    [InlineData("mailinsights-backup-2026-12-04_14-35-12.ZIP")]
    [InlineData("mailinsights-backup-2026-13-04_14-35-12.zip")]
    [InlineData("mailinsights-backup-2026-02-30_14-35-12.zip")]
    [InlineData("mailinsights-backup-2026-12-04_24-00-00.zip")]
    [InlineData("mailinsights-backup-2026-12-04_14-35-12-1.zip")]
    [InlineData("mailinsights-backup-2026-12-04_14-35-12-02.zip")]
    [InlineData("mailinsights-backup-2026-12-04_14-35-12-2-premigration.zip")]
    [InlineData("mailinsights-backup-2026-12-04.zip")]
    [InlineData("pre-restore-2026-12-04_14-35-12")]
    [InlineData("other-mailinsights-backup-2026-12-04_14-35-12.zip")]
    public void Anything_else_is_not_a_backup(string? name)
    {
        BackupFileName.TryParse(name, out var info).Should().BeFalse();
        info.Should().BeNull();
    }

    [Fact]
    public void Names_sort_chronologically()
    {
        var names = new[]
        {
            BackupFileName.Format(new DateTime(2026, 12, 4, 9, 0, 0), BackupKind.Manual),
            BackupFileName.Format(new DateTime(2026, 11, 30, 23, 59, 59), BackupKind.Manual),
            BackupFileName.Format(new DateTime(2026, 12, 4, 10, 0, 0), BackupKind.Manual),
        };

        names.Order(StringComparer.Ordinal).Should().Equal(names[1], names[0], names[2]);
    }
}
