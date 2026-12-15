using Modbot.Core.Data.Entities;

namespace Modbot.Backups.Tests;

public sealed class BackupScheduleTests
{
    private static DateTimeOffset Utc(int day, int hour, int minute = 0)
        => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void The_first_backup_is_due_at_once()
        => Assert.True(BackupSchedule.IsDue(Utc(15, 1), BackupPeriods.Day, 3, lastGood: null, lastFailed: null));

    [Fact]
    public void A_daily_backup_is_not_due_again_before_the_hour_next_day()
    {
        var last = Utc(15, 3, 5);

        Assert.False(BackupSchedule.IsDue(Utc(15, 22), BackupPeriods.Day, 3, last, null));
        Assert.False(BackupSchedule.IsDue(Utc(16, 2, 59), BackupPeriods.Day, 3, last, null));
        Assert.True(BackupSchedule.IsDue(Utc(16, 3, 2), BackupPeriods.Day, 3, last, null));
    }

    [Fact]
    public void The_time_does_not_creep_later_each_day()
    {
        // Made at 03:58 because the hourly wake came late; tomorrow is still due from 03:00.
        Assert.Equal(Utc(16, 3), BackupSchedule.NextDue(Utc(15, 3, 58), Utc(15, 4), BackupPeriods.Day, 3));
    }

    [Fact]
    public void A_modbot_that_was_down_at_the_hour_catches_up_when_it_starts()
    {
        var last = Utc(13, 3, 1);

        // Down through the 14th and 15th, back at 01:00 on the 16th, before the hour: still due.
        Assert.True(BackupSchedule.IsDue(Utc(16, 1), BackupPeriods.Day, 3, last, null));
    }

    [Fact]
    public void A_weekly_backup_is_due_seven_days_on_at_the_hour()
    {
        var last = Utc(1, 3, 2);

        Assert.False(BackupSchedule.IsDue(Utc(8, 2), BackupPeriods.Week, 3, last, null));
        Assert.True(BackupSchedule.IsDue(Utc(8, 3), BackupPeriods.Week, 3, last, null));
    }

    [Fact]
    public void A_backup_made_by_hand_before_the_hour_counts_for_the_slot_before()
    {
        // Back up now at 01:00 belongs to yesterday's 03:00 slot, so today's 03:00 still runs.
        Assert.Equal(Utc(15, 3), BackupSchedule.NextDue(Utc(15, 1), Utc(15, 1), BackupPeriods.Day, 3));
    }

    [Fact]
    public void A_failed_run_is_not_tried_again_for_three_hours()
    {
        var last = Utc(14, 3);
        var failed = Utc(15, 3);

        Assert.False(BackupSchedule.IsDue(Utc(15, 4), BackupPeriods.Day, 3, last, failed));
        Assert.False(BackupSchedule.IsDue(Utc(15, 5, 59), BackupPeriods.Day, 3, last, failed));
        Assert.True(BackupSchedule.IsDue(Utc(15, 6), BackupPeriods.Day, 3, last, failed));
    }

    [Fact]
    public void A_failure_older_than_the_last_good_backup_does_not_hold_anything_back()
        => Assert.True(BackupSchedule.IsDue(Utc(16, 3, 1), BackupPeriods.Day, 3, Utc(15, 3, 1), Utc(15, 2)));

    [Fact]
    public void The_slot_is_that_day_at_the_hour_or_the_day_before()
    {
        Assert.Equal(Utc(15, 3), BackupSchedule.SlotOf(Utc(15, 3), 3));
        Assert.Equal(Utc(15, 3), BackupSchedule.SlotOf(Utc(15, 23, 59), 3));
        Assert.Equal(Utc(14, 3), BackupSchedule.SlotOf(Utc(15, 2, 59), 3));
        Assert.Equal(Utc(15, 0), BackupSchedule.SlotOf(Utc(15, 0, 1), 0));
    }
}
