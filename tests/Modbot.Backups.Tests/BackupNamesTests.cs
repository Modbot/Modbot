namespace Modbot.Backups.Tests;

public sealed class BackupNamesTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 15, 3, 0, 7, TimeSpan.Zero);

    [Fact]
    public void A_name_carries_the_time_and_the_migration()
    {
        var name = BackupNames.For(At, "20261215202851_AddBackups");

        Assert.Equal("modbot-backup-20261215-030007-20261215202851_AddBackups.dump.age", name);
        Assert.True(BackupNames.IsBackup(name));
        Assert.Equal(At, BackupNames.StartedAt(name));
    }

    [Fact]
    public void A_time_with_an_offset_is_named_in_utc()
        => Assert.Equal(
            BackupNames.For(At, "m"),
            BackupNames.For(At.ToOffset(TimeSpan.FromHours(5)), "m"));

    [Theory]
    [InlineData("sha256/ab/cd")]
    [InlineData("modbot-backup-20261215-030007-x.dump")]
    [InlineData("modbot-backup-20261215-030007-x.dump.age.part")]
    [InlineData("notes.txt")]
    [InlineData("../modbot-backup-20261215-030007-x.dump.age")]
    public void Anything_else_is_not_a_backup(string name) => Assert.False(BackupNames.IsBackup(name));

    [Fact]
    public void Odd_characters_in_a_migration_id_cannot_escape_the_name()
        => Assert.True(BackupNames.IsBackup(BackupNames.For(At, "../x y")));

    [Fact]
    public void Names_sort_oldest_first_and_others_are_left_out()
    {
        var older = BackupNames.For(At, "a");
        var newer = BackupNames.For(At.AddDays(1), "a");

        Assert.Equal([older, newer], BackupNames.OldestFirst([newer, "readme.txt", older]));
    }
}
