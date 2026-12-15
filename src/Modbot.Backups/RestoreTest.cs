using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modbot.Backups.Tools;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;
using Npgsql;

namespace Modbot.Backups;

/// <summary>What a full test restore found.</summary>
/// <param name="Passed">True when it restored and the counts matched, false when it did not, null when it could not be tried here.</param>
/// <param name="Result">In a few words: "restored, 193 tables, row counts match".</param>
public sealed record RestoreTestResult(bool? Passed, string Result);

/// <summary>
/// Restores a backup into a scratch database and compares it with the live one (plan, Decided 11).
/// </summary>
/// <remarks>
/// <para>
/// <c>pg_restore --list</c> proves a dump can be read; only restoring it proves it can be used. A
/// full restore takes as long as the dump and as much room again on the database server, so it is
/// made on the first backup and then every <see cref="Every"/>th, not every night.
/// </para>
/// <para>
/// It restores the unlocked dump still in the work folder, so no recovery key is needed: Modbot
/// never has the private half, and that is the point of it.
/// </para>
/// <para>
/// The scratch database is always dropped, also after a failure. One left by a run that was killed
/// halfway is dropped at the next start (<see cref="DropLeftoversAsync"/>). A database user that may
/// not create databases is "not possible here", which is recorded and is not a failure: the backup
/// itself is still made and checked.
/// </para>
/// </remarks>
public sealed class RestoreTest
{
    /// <summary>A test restore on the first backup, then on every seventh.</summary>
    public const int Every = 7;

    /// <summary>Every scratch database's name starts with this, and nothing else's does.</summary>
    internal const string ScratchPrefix = "modbot_restore_test_";

    /// <summary>
    /// Tables whose row counts must match the live database's. Ones that change by the minute
    /// (the fact log, the log) are left out: the dump is a moment ago, and the live table has moved.
    /// </summary>
    internal static readonly string[] CountedTables =
        ["settings", "protector_key", "data_protection_keys", "__EFMigrationsHistory", "modbot_user", "modbot_role"];

    private readonly ModbotContext _db;
    private readonly BackupTools _tools;
    private readonly IModbotClock _clock;
    private readonly ILogger<RestoreTest> _log;

    public RestoreTest(ModbotContext db, BackupTools tools, IModbotClock clock, ILogger<RestoreTest> log)
    {
        _db = db;
        _tools = tools;
        _clock = clock;
        _log = log;
    }

    /// <summary>
    /// Whether this run should make one: no good backup has had one yet, or <see cref="Every"/> - 1
    /// good backups have been made since the last that did.
    /// </summary>
    public async Task<bool> IsDueAsync(CancellationToken ct)
    {
        var lastTested = await _db.BackupRuns.AsNoTracking()
            .Where(r => r.Outcome == BackupOutcomes.Ok && r.RestoreTestResult != null)
            .MaxAsync(r => (DateTimeOffset?)r.StartedAt, ct).ConfigureAwait(false);

        if (lastTested is null)
            return true;

        var since = await _db.BackupRuns.AsNoTracking()
            .CountAsync(r => r.Outcome == BackupOutcomes.Ok && r.StartedAt > lastTested, ct).ConfigureAwait(false);

        return since >= Every - 1;
    }

    /// <summary>Restores <paramref name="dump"/> into a scratch database, compares, and drops it.</summary>
    public async Task<RestoreTestResult> RunAsync(string dump, string connectionString, CancellationToken ct)
    {
        var pgRestore = _tools.Find(BackupTools.PgRestore);
        if (pgRestore is null)
            return new RestoreTestResult(false, "pg_restore is not installed on this server.");

        var scratch = ScratchPrefix + _clock.UtcNow.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

        try
        {
            if (!await TryCreateAsync(connectionString, scratch, ct).ConfigureAwait(false))
                return new RestoreTestResult(null, "Full restore test not possible here: the database user cannot make a database.");

            var restored = await _tools.RunAsync(
                new ToolCall(pgRestore, ["--no-owner", "--no-acl", "--dbname", scratch, dump],
                    BackupTools.EnvironmentFor(connectionString, scratch)),
                ct).ConfigureAwait(false);

            if (!restored.Ok && RealError(restored.Errors) is { } error)
                return new RestoreTestResult(false, "pg_restore failed: " + error);

            var scratchConnection = new NpgsqlConnectionStringBuilder(connectionString) { Database = scratch, Pooling = false }.ConnectionString;

            var liveTables = await TableCountAsync(connectionString, ct).ConfigureAwait(false);
            var restoredTables = await TableCountAsync(scratchConnection, ct).ConfigureAwait(false);

            if (restoredTables != liveTables)
                return new RestoreTestResult(false, $"restored {restoredTables} tables of {liveTables}");

            foreach (var table in CountedTables)
            {
                var live = await RowCountAsync(connectionString, table, ct).ConfigureAwait(false);
                var back = await RowCountAsync(scratchConnection, table, ct).ConfigureAwait(false);

                if (live != back)
                    return new RestoreTestResult(false, $"restored {restoredTables} tables, {table} has {back} rows of {live}");
            }

            return new RestoreTestResult(true, $"restored, {restoredTables} tables, row counts match");
        }
        finally
        {
            await DropAsync(connectionString, scratch).ConfigureAwait(false);
        }
    }

    /// <summary>Drops every scratch database a killed run left behind.</summary>
    public async Task DropLeftoversAsync(string connectionString, CancellationToken ct)
    {
        var names = new List<string>();

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                "SELECT datname FROM pg_database WHERE datname LIKE @prefix", connection);
            command.Parameters.AddWithValue("prefix", ScratchPrefix + "%");

            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                names.Add(reader.GetString(0));
        }

        foreach (var name in names)
            await DropAsync(connectionString, name).ConfigureAwait(false);
    }

    /// <summary>
    /// The first error pg_restore reported that matters, or null. pg_restore 18 sets
    /// <c>transaction_timeout</c>, which a server older than 17 does not know; it says so, carries
    /// on, and the restore is whole, so that one is not counted.
    /// </summary>
    internal static string? RealError(string errors)
        => errors
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.Contains("error:", StringComparison.OrdinalIgnoreCase))
            .Where(l => !l.Contains("transaction_timeout", StringComparison.Ordinal))
            .Select(l => l.Replace("pg_restore: error: ", string.Empty, StringComparison.Ordinal))
            .Select(l => l.Length <= 200 ? l : l[..200] + "…")
            .FirstOrDefault();

    private static async Task<bool> TryCreateAsync(string connectionString, string scratch, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        try
        {
            // The name is made here from a fixed prefix and digits, never from anything typed.
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{scratch}\"", connection);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            return false;
        }
    }

    private async Task DropAsync(string connectionString, string scratch)
    {
        if (!scratch.StartsWith(ScratchPrefix, StringComparison.Ordinal))
            return;

        try
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(CancellationToken.None).ConfigureAwait(false);

            // FORCE: a connection the restore left open must not keep the scratch database alive.
            await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{scratch}\" WITH (FORCE)", connection);
            await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (NpgsqlException e)
        {
            _log.LogWarning("Could not drop the test restore's database {Database}: {Problem}", scratch, e.Message);
        }
    }

    private static async Task<int> TableCountAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        await using var command = new NpgsqlCommand(
            """
            SELECT count(*)::int
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p')
              AND n.nspname NOT IN ('pg_catalog', 'information_schema')
              AND n.nspname NOT LIKE 'pg_toast%'
            """,
            connection);

        return Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private static async Task<long?> RowCountAsync(string connectionString, string table, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        await using (var exists = new NpgsqlCommand("SELECT to_regclass(@name) IS NOT NULL", connection))
        {
            exists.Parameters.AddWithValue("name", $"public.\"{table}\"");
            if (await exists.ExecuteScalarAsync(ct).ConfigureAwait(false) is not true)
                return null;
        }

        // The name is one of CountedTables, never anything typed.
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM public.\"{table}\"", connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }
}
