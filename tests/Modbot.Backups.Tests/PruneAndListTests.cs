namespace Modbot.Backups.Tests;

public sealed class PruneAndListTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 3, 0, 0, TimeSpan.Zero);

    private static List<string> Days(int count)
        => [.. Enumerable.Range(0, count).Select(d => BackupNames.For(At.AddDays(d), "m"))];

    [Fact]
    public void The_newest_n_are_kept()
    {
        var names = Days(16);

        var gone = BackupRunner.Prunable(names, 14, names[^1]).ToList();

        Assert.Equal(names.Take(2), gone);
    }

    [Fact]
    public void Never_fewer_than_two_are_kept()
    {
        var names = Days(5);

        Assert.Equal(names.Take(3), BackupRunner.Prunable(names, 1, names[^1]));
        Assert.Equal(names.Take(3), BackupRunner.Prunable(names, 0, names[^1]));
    }

    [Fact]
    public void Nothing_goes_while_there_are_fewer_than_n()
        => Assert.Empty(BackupRunner.Prunable(Days(3), 14, Days(3)[^1]));

    [Fact]
    public void The_backup_just_made_is_never_deleted()
    {
        // A clock that went backwards names the new backup older than the others.
        var names = Days(4);
        var justMade = names[0];

        Assert.DoesNotContain(justMade, BackupRunner.Prunable(names, 2, justMade));
    }

    [Fact]
    public void The_tables_are_read_from_a_restore_list_without_their_data_lines()
    {
        const string list = """
            ;
            ; Archive created at 2026-12-15 03:00:01 UTC
            ;
            215; 1259 16385 TABLE public settings modbot
            216; 1259 16390 TABLE public __EFMigrationsHistory modbot
            217; 1259 16391 TABLE public "protector_key" modbot
            3443; 0 16385 TABLE DATA public settings modbot
            3444; 0 16386 TABLE DATA public modbot_event_2026_12 modbot
            220; 1259 16400 SEQUENCE public backup_run_id_seq modbot
            221; 1259 16401 TABLE public modbot_event_2026_12 modbot
            """;

        var tables = BackupRunner.TablesIn(list);

        Assert.True(tables.SetEquals(["settings", "__EFMigrationsHistory", "protector_key", "modbot_event_2026_12"]));
    }
}
