using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modbot.Backups.Tools;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.TestSupport;
using Npgsql;

namespace Modbot.Backups.Tests;

/// <summary>The full test restore: when it runs, what it finds, and that it never leaves a scratch database.</summary>
[Collection(nameof(PostgresCollection))]
public sealed class RestoreTestTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 3, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture _fixture;
    private readonly BackupTools _tools = new(NullLogger<BackupTools>.Instance);
    private readonly string _root = Directory.CreateTempSubdirectory("modbot-restore-test").FullName;
    private string _connectionString = string.Empty;

    public RestoreTestTests(PostgresFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
        => _connectionString = await _fixture.CreateMigratedDatabaseAsync(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        Directory.Delete(_root, recursive: true);
        await TestDatabases.DropAsync(_fixture.ConnectionString, _connectionString);
    }

    private ModbotContext NewContext()
        => new(new DbContextOptionsBuilder<ModbotContext>().UseNpgsql(_connectionString).Options);

    private RestoreTest Test(ModbotContext db) => new(db, _tools, new FakeClock(Now), NullLogger<RestoreTest>.Instance);

    private async Task<List<string>> ScratchDatabasesAsync(CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT datname FROM pg_database WHERE datname LIKE 'modbot_restore_test_%'", connection);
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            names.Add(reader.GetString(0));
        return names;
    }

    [Fact]
    public void The_transaction_timeout_line_from_a_newer_pg_restore_is_not_an_error()
    {
        const string olderServer = """
            pg_restore: error: could not execute query: ERROR:  unrecognized configuration parameter "transaction_timeout"
            Command was: SET transaction_timeout = 0;
            pg_restore: warning: errors ignored on restore: 1
            """;

        Assert.Null(RestoreTest.RealError(olderServer));
        Assert.Equal(
            "could not execute query: ERROR:  relation \"x\" already exists",
            RestoreTest.RealError(olderServer + "\npg_restore: error: could not execute query: ERROR:  relation \"x\" already exists\n"));
    }

    [Fact]
    public async Task The_first_good_backup_and_then_every_seventh_is_tested()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();

        Assert.True(await Test(db).IsDueAsync(ct));

        db.BackupRuns.Add(new BackupRun { StartedAt = Now.AddDays(-10), Outcome = BackupOutcomes.Ok, RestoreTestResult = "restored", RestoreTestPassed = true });
        for (var day = 9; day >= 5; day--)
            db.BackupRuns.Add(new BackupRun { StartedAt = Now.AddDays(-day), Outcome = BackupOutcomes.Ok });
        db.BackupRuns.Add(new BackupRun { StartedAt = Now.AddDays(-4), Outcome = BackupOutcomes.Failed, Error = "x" });
        await db.SaveChangesAsync(ct);

        // Five good ones since the tested one: the next is the sixth, not yet the seventh.
        Assert.False(await Test(db).IsDueAsync(ct));

        db.BackupRuns.Add(new BackupRun { StartedAt = Now.AddDays(-3), Outcome = BackupOutcomes.Ok });
        await db.SaveChangesAsync(ct);

        Assert.True(await Test(db).IsDueAsync(ct));
    }

    [Fact]
    public async Task A_dump_restores_with_matching_counts_and_the_scratch_database_is_dropped()
    {
        Assert.SkipWhen(_tools.Find(BackupTools.PgDump) is null || _tools.Find(BackupTools.PgRestore) is null, "pg_dump and pg_restore are not installed here.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();

        var dump = Path.Combine(_root, "whole.dump");
        var made = await _tools.RunAsync(
            new ToolCall(_tools.Find(BackupTools.PgDump)!, ["--format=custom", "--no-owner", "--no-acl", "--file", dump], BackupTools.EnvironmentFor(_connectionString)),
            ct);
        Assert.True(made.Ok, made.Problem);

        var result = await Test(db).RunAsync(dump, _connectionString, ct);

        Assert.True(result.Passed, result.Result);
        Assert.StartsWith("restored, ", result.Result, StringComparison.Ordinal);
        Assert.EndsWith("row counts match", result.Result, StringComparison.Ordinal);
        Assert.Empty(await ScratchDatabasesAsync(ct));
    }

    [Fact]
    public async Task A_dump_that_cannot_be_restored_fails_and_still_leaves_nothing()
    {
        Assert.SkipWhen(_tools.Find(BackupTools.PgRestore) is null, "pg_restore is not installed here.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();

        var broken = Path.Combine(_root, "broken.dump");
        await File.WriteAllBytesAsync(broken, [.. "PGDMP"u8, .. new byte[500]], ct);

        var result = await Test(db).RunAsync(broken, _connectionString, ct);

        Assert.False(result.Passed);
        Assert.Empty(await ScratchDatabasesAsync(ct));
    }

    [Fact]
    public async Task Scratch_databases_left_by_a_killed_run_are_dropped()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext();

        await using (var connection = new NpgsqlConnection(_connectionString))
        {
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("CREATE DATABASE modbot_restore_test_20261201030000", connection);
            await command.ExecuteNonQueryAsync(ct);
        }

        await Test(db).DropLeftoversAsync(_connectionString, ct);

        Assert.Empty(await ScratchDatabasesAsync(ct));
    }
}
