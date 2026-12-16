using Modbot.Core.Data.Entities;

namespace Modbot.Backups.Tests;

/// <summary>The five states of the Last backup line, and when each is a problem for the health email.</summary>
public sealed class BackupStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static Settings On(bool on = true) => new()
    {
        BackupsOn = on,
        BackupsOnSince = Now.AddDays(-30),
        BackupsEvery = BackupPeriods.Day,
        BackupsWhere = BackupPlaces.Automatic,
    };

    private static BackupRun Good(TimeSpan ago) => new()
    {
        StartedAt = Now - ago,
        Outcome = BackupOutcomes.Ok,
        Bytes = 412L * 1024 * 1024,
        CheckedAt = Now - ago,
    };

    private static BackupRun Failed(TimeSpan ago, string error = "pg_dump failed: connection refused") => new()
    {
        StartedAt = Now - ago,
        Outcome = BackupOutcomes.Failed,
        Error = error,
    };

    [Fact]
    public void Off_is_shown_and_never_a_problem()
    {
        var status = BackupStatus.From(On(false), null, Failed(TimeSpan.FromHours(1)), Now);

        Assert.Equal(BackupStates.Off, status.State);
        Assert.False(status.Problem);
    }

    [Fact]
    public void A_recent_good_backup_is_ok()
    {
        var good = Good(TimeSpan.FromHours(3));
        var status = BackupStatus.From(On(), good, good, Now);

        Assert.Equal(BackupStates.Ok, status.State);
        Assert.Equal(412L * 1024 * 1024, status.LastGoodBytes);
        Assert.False(status.Problem);
    }

    [Fact]
    public void A_folder_only_backup_is_on_the_same_disk()
    {
        var good = Good(TimeSpan.FromHours(3));

        Assert.True(BackupStatus.From(On(), good, good, Now).SameDisk);
    }

    [Fact]
    public void A_daily_backup_older_than_a_day_and_a_half_is_old_and_a_problem()
    {
        var good = Good(TimeSpan.FromHours(37));
        var status = BackupStatus.From(On(), good, good, Now);

        Assert.Equal(BackupStates.Old, status.State);
        Assert.True(status.Problem);
        Assert.StartsWith("The last good backup was", status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_weekly_backup_six_days_old_is_fine()
    {
        var settings = On();
        settings.BackupsEvery = BackupPeriods.Week;
        var good = Good(TimeSpan.FromDays(6));

        Assert.Equal(BackupStates.Ok, BackupStatus.From(settings, good, good, Now).State);
    }

    [Fact]
    public void A_failure_after_the_last_good_backup_is_failed_with_its_sentence()
    {
        var status = BackupStatus.From(On(), Good(TimeSpan.FromHours(30)), Failed(TimeSpan.FromHours(6)), Now);

        Assert.Equal(BackupStates.Failed, status.State);
        Assert.Equal("pg_dump failed: connection refused", status.Error);
        Assert.True(status.Problem);
        Assert.Contains("The last good one was", status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failure_before_a_newer_good_backup_is_over()
    {
        var good = Good(TimeSpan.FromHours(1));
        var status = BackupStatus.From(On(), good, good, Now);

        Assert.Equal(BackupStates.Ok, status.State);
        Assert.Null(status.Error);
    }

    [Fact]
    public void None_yet_is_quiet_at_first_and_a_problem_once_it_is_as_late_as_a_missed_one()
    {
        var fresh = On();
        fresh.BackupsOnSince = Now.AddHours(-2);

        Assert.Equal(BackupStates.NoneYet, BackupStatus.From(fresh, null, null, Now).State);
        Assert.False(BackupStatus.From(fresh, null, null, Now).Problem);

        var late = BackupStatus.From(On(), null, null, Now);
        Assert.Equal(BackupStates.NoneYet, late.State);
        Assert.True(late.Problem);
    }
}
