using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modbot.Backups.Tools;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Security;
using Modbot.TestSupport;

namespace Modbot.Backups.Tests;

/// <summary>
/// A whole backup run against a real database, where pg_dump, pg_restore and age are installed
/// (the image has them; CI's runner has the PostgreSQL client, and these skip without age).
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class BackupRunnerTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 15, 3, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture _fixture;
    private readonly string _root = Directory.CreateTempSubdirectory("modbot-backup-run").FullName;
    private readonly BackupTools _tools = new(NullLogger<BackupTools>.Instance);
    private string _connectionString = string.Empty;

    public BackupRunnerTests(PostgresFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
        => _connectionString = await _fixture.CreateMigratedDatabaseAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        Directory.Delete(_root, recursive: true);
        await TestDatabases.DropAsync(_fixture.ConnectionString, _connectionString);
    }

    private sealed class PlainProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;

        public string? Unprotect(string? ciphertext) => ciphertext;
    }

    private ModbotContext NewContext()
        => new(new DbContextOptionsBuilder<ModbotContext>().UseNpgsql(_connectionString).Options);

    private (BackupRunner Runner, BackupPaths Paths, FakeClock Clock) Runner(ModbotContext db, FakeClock? clock = null)
    {
        clock ??= new FakeClock(Start);
        var paths = BackupPaths.Under(_root);
        var runner = new BackupRunner(
            db, clock, _tools, paths, new BackupFiles(db, new PlainProtector(), paths), new BackupRunState(),
            NullLogger<BackupRunner>.Instance);
        return (runner, paths, clock);
    }

    private void SkipWithoutTools()
        => Assert.SkipWhen(
            _tools.Find(BackupTools.PgDump) is null || _tools.Find(BackupTools.PgRestore) is null
            || _tools.Find(BackupTools.Age) is null || _tools.Find(BackupTools.AgeKeygen) is null,
            "pg_dump, pg_restore and age are not all installed here.");

    private async Task<RecoveryKeyPair> TurnOnAsync(ModbotContext db, int keep = 14, CancellationToken ct = default)
    {
        var (pair, problem) = await new RecoveryKeys(_tools).MakeAsync(ct);
        Assert.Null(problem);

        var settings = await db.GetSettingsAsync(ct);
        settings.BackupsOn = true;
        settings.BackupsRecoveryPublicKey = pair!.PublicKey;
        settings.BackupsRecoveryKeySavedAt = Start;
        settings.BackupsWhere = BackupPlaces.Folder;
        settings.BackupsKeep = keep;
        await db.SaveChangesAsync(ct);

        return pair;
    }

    [Fact]
    public async Task A_run_writes_a_locked_backup_that_the_recovery_key_opens()
    {
        SkipWithoutTools();
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();
        var pair = await TurnOnAsync(db, ct: ct);
        var (runner, paths, _) = Runner(db);

        var run = await runner.RunAsync(manual: true, ct);

        Assert.NotNull(run);
        Assert.Equal(BackupOutcomes.Ok, run.Outcome);
        Assert.NotNull(run.CheckedAt);
        Assert.Equal(BackupPlaces.Folder, run.Place);
        Assert.StartsWith("modbot-backup-20261215-030000-", run.FileName, StringComparison.Ordinal);
        Assert.NotNull(run.MigrationId);

        var file = Path.Combine(paths.DefaultFolder, run.FileName!);
        Assert.True(File.Exists(file));
        Assert.Equal(new FileInfo(file).Length, run.Bytes);

        // Locked: the file does not start like a dump, and the key opens it.
        var start = new byte[5];
        await using (var stream = File.OpenRead(file))
            await stream.ReadExactlyAsync(start, ct);
        Assert.NotEqual("PGDMP"u8.ToArray(), start);

        Assert.True(await new RecoveryKeys(_tools).OpensAsync(pair.PrivateKey, file, ct));

        // Nothing unlocked is left behind.
        Assert.Empty(Directory.EnumerateFiles(paths.WorkFolder));
    }

    [Fact]
    public async Task Without_a_recovery_key_the_run_fails_in_one_sentence_and_leaves_nothing()
    {
        SkipWithoutTools();
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();
        await TurnOnAsync(db, ct: ct);

        var settings = await db.GetSettingsAsync(ct);
        settings.BackupsRecoveryPublicKey = null;
        await db.SaveChangesAsync(ct);

        var (runner, paths, _) = Runner(db);
        var run = await runner.RunAsync(manual: false, ct);

        Assert.Equal(BackupOutcomes.Failed, run!.Outcome);
        Assert.Equal("There is no recovery key.", run.Error);
        Assert.Null(run.CheckedAt);
        Assert.False(Directory.Exists(paths.WorkFolder) && Directory.EnumerateFiles(paths.WorkFolder).Any());
    }

    [Fact]
    public async Task A_bad_recovery_key_fails_the_run_and_the_unlocked_dump_is_deleted()
    {
        SkipWithoutTools();
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();
        await TurnOnAsync(db, ct: ct);

        var settings = await db.GetSettingsAsync(ct);
        settings.BackupsRecoveryPublicKey = "age1notarealkey";
        await db.SaveChangesAsync(ct);

        var (runner, paths, _) = Runner(db);
        var run = await runner.RunAsync(manual: false, ct);

        Assert.Equal(BackupOutcomes.Failed, run!.Outcome);
        Assert.StartsWith("age failed", run.Error, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(paths.WorkFolder));
        Assert.False(Directory.Exists(paths.DefaultFolder) && Directory.EnumerateFiles(paths.DefaultFolder).Any());
    }

    [Fact]
    public async Task Older_backups_are_pruned_to_the_newest_n_after_a_good_run()
    {
        SkipWithoutTools();
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();
        await TurnOnAsync(db, keep: 2, ct: ct);

        var clock = new FakeClock(Start);
        var (runner, paths, _) = Runner(db, clock);

        // Something that is not a backup sits in the folder too and must survive.
        Directory.CreateDirectory(paths.DefaultFolder);
        await File.WriteAllTextAsync(Path.Combine(paths.DefaultFolder, "notes.txt"), "mine", ct);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(BackupOutcomes.Ok, (await runner.RunAsync(manual: false, ct))!.Outcome);
            clock.Advance(TimeSpan.FromDays(1));
        }

        var left = Directory.EnumerateFiles(paths.DefaultFolder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(3, left.Count);
        Assert.Contains("notes.txt", left);
        Assert.DoesNotContain(left, n => n!.Contains("20261215-030000", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_second_run_while_one_is_going_does_not_start()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();
        var state = new BackupRunState();
        Assert.True(state.TryStart());

        var paths = BackupPaths.Under(_root);
        var runner = new BackupRunner(
            db, new FakeClock(Start), _tools, paths, new BackupFiles(db, new PlainProtector(), paths), state,
            NullLogger<BackupRunner>.Instance);

        Assert.Null(await runner.RunAsync(manual: true, ct));
        Assert.Equal(0, await db.BackupRuns.CountAsync(ct));
    }

    [Fact]
    public async Task Another_modbot_holding_the_lock_means_no_run_and_no_row()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();

        await using var other = new Npgsql.NpgsqlConnection(_connectionString);
        await other.OpenAsync(ct);
        await using (var command = new Npgsql.NpgsqlCommand($"SELECT pg_advisory_lock({BackupRunner.LockKey})", other))
            await command.ExecuteScalarAsync(ct);

        var (runner, _, _) = Runner(db);

        Assert.Null(await runner.RunAsync(manual: true, ct));
        Assert.Equal(0, await db.BackupRuns.CountAsync(ct));
    }

    [Fact]
    public async Task A_cut_short_dump_is_refused_by_the_list_check()
    {
        SkipWithoutTools();
        var ct = TestContext.Current.CancellationToken;

        var dump = Path.Combine(_root, "whole.dump");
        var cut = Path.Combine(_root, "cut.dump");

        var made = await _tools.RunAsync(
            new ToolCall(_tools.Find(BackupTools.PgDump)!, ["--format=custom", "--no-owner", "--no-acl", "--file", dump],
                BackupTools.EnvironmentFor(_connectionString)),
            ct);
        Assert.True(made.Ok, made.Problem);

        var bytes = await File.ReadAllBytesAsync(dump, ct);
        await File.WriteAllBytesAsync(cut, bytes[..(bytes.Length / 3)], ct);

        var listed = await _tools.RunAsync(new ToolCall(_tools.Find(BackupTools.PgRestore)!, ["--list", cut]), ct);
        var whole = await _tools.RunAsync(new ToolCall(_tools.Find(BackupTools.PgRestore)!, ["--list", dump]), ct);

        Assert.True(whole.Ok);
        Assert.False(listed.Ok && BackupRunner.TablesIn(listed.Output).Count == BackupRunner.TablesIn(whole.Output).Count);
    }
}
