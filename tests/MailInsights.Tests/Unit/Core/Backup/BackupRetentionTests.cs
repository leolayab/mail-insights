using FluentAssertions;
using MailInsights.Core.Backup;

namespace MailInsights.Tests.Unit.Core.Backup;

public sealed class BackupRetentionTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0);

    private static BackupFileInfo At(DateTime local, BackupKind kind = BackupKind.Manual, int sequence = 1)
    {
        var name = BackupFileName.Format(local, kind, sequence);
        BackupFileName.TryParse(name, out var info).Should().BeTrue();
        return info!;
    }

    private static IEnumerable<string> Names(IEnumerable<BackupFileInfo> backups) => backups.Select(b => b.FileName);

    [Fact]
    public void Keeps_everything_from_the_last_seven_days()
    {
        var backups = Enumerable.Range(0, 7).Select(d => At(Now.AddDays(-d))).ToList();

        BackupRetention.SelectForDeletion(backups, Now).Should().BeEmpty();
    }

    [Fact]
    public void Keeps_many_backups_in_one_day()
    {
        var backups = Enumerable.Range(0, 30).Select(m => At(Now.AddMinutes(-m))).ToList();

        BackupRetention.SelectForDeletion(backups, Now).Should().BeEmpty();
    }

    [Fact]
    public void Deletes_backups_older_than_seven_days_oldest_first()
    {
        var old1 = At(Now.AddDays(-30));
        var old2 = At(Now.AddDays(-7).AddSeconds(-1));
        var edge = At(Now.AddDays(-7));
        var recent = At(Now.AddHours(-1));

        var deleted = BackupRetention.SelectForDeletion([recent, edge, old2, old1], Now);

        Names(deleted).Should().Equal(old1.FileName, old2.FileName);
    }

    [Fact]
    public void Pre_migration_backups_follow_the_same_rule()
    {
        var oldPre = At(Now.AddDays(-8), BackupKind.PreMigration);
        var recentPre = At(Now.AddDays(-1), BackupKind.PreMigration);
        var newest = At(Now);

        Names(BackupRetention.SelectForDeletion([oldPre, recentPre, newest], Now)).Should().Equal(oldPre.FileName);
    }

    [Fact]
    public void Newest_backup_is_kept_even_when_older_than_seven_days()
    {
        var older = At(Now.AddDays(-40));
        var newest = At(Now.AddDays(-20));

        Names(BackupRetention.SelectForDeletion([newest, older], Now)).Should().Equal(older.FileName);
    }

    [Fact]
    public void A_single_old_backup_is_never_deleted()
    {
        BackupRetention.SelectForDeletion([At(Now.AddYears(-1))], Now).Should().BeEmpty();
        BackupRetention.SelectForDeletion([], Now).Should().BeEmpty();
    }

    [Fact]
    public void Newest_is_decided_by_sequence_within_the_same_second()
    {
        var stamp = Now.AddDays(-20);
        var first = At(stamp);
        var second = At(stamp, sequence: 2);

        Names(BackupRetention.SelectForDeletion([second, first], Now)).Should().Equal(first.FileName);
    }

    [Fact]
    public void A_clock_that_went_back_deletes_nothing_newer_than_now()
    {
        var future = At(Now.AddDays(3));
        var recent = At(Now.AddDays(-2));

        BackupRetention.SelectForDeletion([future, recent], Now).Should().BeEmpty();
    }

    [Fact]
    public void Retention_days_is_configurable()
    {
        var threeDays = At(Now.AddDays(-3));
        var newest = At(Now);

        Names(BackupRetention.SelectForDeletion([threeDays, newest], Now, days: 2)).Should().Equal(threeDays.FileName);
        var act = () => BackupRetention.SelectForDeletion([newest], Now, days: 0);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
