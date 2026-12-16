using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modbot.Backups.Places;
using Modbot.Backups.Tools;
using Modbot.Core.Data;
using Modbot.Core.Data.Entities;
using Modbot.Core.Time;
using Npgsql;

namespace Modbot.Backups;

/// <summary>
/// Makes one backup: dump, check, lock, write, read back, record, prune.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Order matters, and each step is there for a reason.</strong>
/// </para>
/// <list type="number">
/// <item><description>A session advisory lock, so two Modbots on one database (a Railway deploy
/// overlapping two containers for a moment) never back up at once. The one that does not get it
/// writes nothing at all: the other is already making the backup.</description></item>
/// <item><description>pg_dump's version against the server's: an older pg_dump refuses a newer
/// server, and a sentence on Health is better than a half-valid file.</description></item>
/// <item><description>Free space in the work folder, from the last backup's size, so a full disk
/// is one plain sentence before anything is written rather than a dump that dies at 90%.</description></item>
/// <item><description><c>pg_dump -Fc --no-owner --no-acl</c> of the whole database, evidence
/// stored in PostgreSQL included (owner's answer to Q4), into the work folder.</description></item>
/// <item><description><c>pg_restore --list</c> on it: it must read, and name the tables a restore
/// cannot do without.</description></item>
/// <item><description>Locked with <c>age</c> to the recovery key's public half.</description></item>
/// <item><description>Written to each place, then read back and compared by size and SHA-256.</description></item>
/// <item><description>Only then are older backups pruned, newest N kept, never fewer than two.</description></item>
/// </list>
/// <para>
/// The unlocked dump only ever exists in the work folder, readable by Modbot's own user, and is
/// deleted at the end of every run, failed or not, and at every start.
/// </para>
/// </remarks>
public sealed partial class BackupRunner
{
    /// <summary>"MOD" "BKUP". Session-level, held on a connection of its own for the whole run.</summary>
    internal const long LockKey = 0x4D4F44_424B5550;

    /// <summary>A run longer than this is stopped and fails with a sentence (plan, Risks).</summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromHours(4);

    /// <summary>
    /// How much free space the work folder needs, as a multiple of the last backup's size. The
    /// unlocked dump and the locked copy are both there for a moment, plus room to grow.
    /// </summary>
    internal const double SpaceNeeded = 2.5;

    /// <summary>Tables a restore cannot do without. A dump that does not have them is not a backup.</summary>
    internal static readonly string[] KeyTables = ["settings", "protector_key", "data_protection_keys", "__EFMigrationsHistory"];

    private readonly ModbotContext _db;
    private readonly IModbotClock _clock;
    private readonly BackupTools _tools;
    private readonly BackupPaths _paths;
    private readonly BackupFiles _files;
    private readonly BackupRunState _state;
    private readonly ILogger<BackupRunner> _log;
    private readonly RestoreTest? _restoreTest;

    public BackupRunner(
        ModbotContext db,
        IModbotClock clock,
        BackupTools tools,
        BackupPaths paths,
        BackupFiles files,
        BackupRunState state,
        ILogger<BackupRunner> log,
        RestoreTest? restoreTest = null)
    {
        _db = db;
        _clock = clock;
        _tools = tools;
        _paths = paths;
        _files = files;
        _state = state;
        _log = log;
        _restoreTest = restoreTest;
    }

    /// <summary>
    /// Makes a backup now. Null when one is already running here or in another Modbot on the same
    /// database; otherwise the finished run, passed or failed.
    /// </summary>
    public async Task<BackupRun?> RunAsync(bool manual, CancellationToken ct)
    {
        if (!_state.TryStart())
            return null;

        try
        {
            var connectionString = _db.Database.GetConnectionString()
                                   ?? throw new InvalidOperationException("Modbot has no database connection string.");

            // A connection of its own: the lock is the session's, and the session must last the
            // whole run whatever the context's pool does in between.
            await using var lockConnection = new NpgsqlConnection(connectionString);
            await lockConnection.OpenAsync(ct).ConfigureAwait(false);

            if (!await TryLockAsync(lockConnection, ct).ConfigureAwait(false))
                return null;

            try
            {
                return await RunLockedAsync(manual, connectionString, ct).ConfigureAwait(false);
            }
            finally
            {
                await UnlockAsync(lockConnection).ConfigureAwait(false);
            }
        }
        finally
        {
            _state.Finish();
        }
    }

    /// <summary>
    /// What a killed run can leave: the unlocked dump in the work folder, a test restore's scratch
    /// database, and a run row still saying "running". Only while holding the lock, because a run in another Modbot on the same database
    /// (a deploy overlapping two containers) is not a killed one.
    /// </summary>
    public async Task TidyAsync(CancellationToken ct)
    {
        var connectionString = _db.Database.GetConnectionString();
        if (connectionString is null)
            return;

        await using var lockConnection = new NpgsqlConnection(connectionString);
        await lockConnection.OpenAsync(ct).ConfigureAwait(false);

        if (!await TryLockAsync(lockConnection, ct).ConfigureAwait(false))
            return;

        try
        {
            ClearWorkFolder();

            if (_restoreTest is not null)
                await _restoreTest.DropLeftoversAsync(connectionString, ct).ConfigureAwait(false);

            var now = _clock.UtcNow;

            await _db.BackupRuns
                .Where(r => r.Outcome == BackupOutcomes.Running)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Outcome, BackupOutcomes.Failed)
                    .SetProperty(r => r.FinishedAt, now)
                    .SetProperty(r => r.Error, "Modbot stopped while the backup was being made."), ct)
                .ConfigureAwait(false);
        }
        finally
        {
            await UnlockAsync(lockConnection).ConfigureAwait(false);
        }
    }

    /// <summary>Deletes whatever a run left in the work folder. Called at start-up and around every run.</summary>
    public void ClearWorkFolder()
    {
        try
        {
            if (!Directory.Exists(_paths.WorkFolder))
                return;

            foreach (var file in Directory.EnumerateFiles(_paths.WorkFolder))
                File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning("Could not empty the backup work folder {Folder}: {Problem}", _paths.WorkFolder, e.Message);
        }
    }

    private async Task<BackupRun> RunLockedAsync(bool manual, string connectionString, CancellationToken ct)
    {
        var settings = await _db.GetSettingsAsync(ct).ConfigureAwait(false);

        var run = new BackupRun
        {
            StartedAt = _clock.UtcNow,
            Outcome = BackupOutcomes.Running,
            Manual = manual,
            AppVersion = Core.ModbotVersion.Release,
        };

        _db.BackupRuns.Add(run);
        await _db.SaveChangesAsync(ct).ConfigureAwait(false);

        ClearWorkFolder();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeLimit);

        var (places, placeProblem) = _files.PlacesFor(settings);

        try
        {
            var problem = placeProblem ?? await MakeAsync(run, settings, places, connectionString, limit.Token).ConfigureAwait(false);

            if (problem is null)
            {
                run.Outcome = BackupOutcomes.Ok;
            }
            else
            {
                run.Outcome = BackupOutcomes.Failed;
                run.Error = Short(problem);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            run.Outcome = BackupOutcomes.Failed;
            run.Error = $"The backup took longer than {TimeLimit.TotalHours:0} hours and was stopped.";
        }
        catch (OperationCanceledException)
        {
            run.Outcome = BackupOutcomes.Failed;
            run.Error = "Modbot stopped while the backup was being made.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NpgsqlException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            run.Outcome = BackupOutcomes.Failed;
            run.Error = Short(FirstLine(e.Message));
            _log.LogError(e, "The backup failed.");
        }
        finally
        {
            ClearWorkFolder();

            foreach (var place in places.OfType<IDisposable>())
                place.Dispose();
        }

        run.FinishedAt = _clock.UtcNow;

        // Saved whatever happened, even when Modbot is shutting down: a run left "running" would
        // say so on Health for ever.
        await _db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);

        if (run.Outcome == BackupOutcomes.Ok)
            _log.LogInformation("Backup {File} made, {Bytes} bytes, {Check}.", run.FileName, run.Bytes, run.CheckResult);
        else
            _log.LogWarning("Backup failed: {Error}", run.Error);

        return run;
    }

    /// <summary>Every step of a backup. Returns the problem in one sentence, or null when it passed.</summary>
    private async Task<string?> MakeAsync(
        BackupRun run, Settings settings, IReadOnlyList<IBackupPlace> places, string connectionString, CancellationToken ct)
    {
        if (settings.BackupsRecoveryPublicKey is not { } publicKey)
            return "There is no recovery key.";

        if (places.Count == 0)
            return "Backups have nowhere to go.";

        var pgDump = _tools.Find(BackupTools.PgDump);
        var pgRestore = _tools.Find(BackupTools.PgRestore);
        var age = _tools.Find(BackupTools.Age);

        if (pgDump is null || pgRestore is null || age is null)
            return $"{(pgDump is null ? "pg_dump" : pgRestore is null ? "pg_restore" : "age")} is not installed on this server.";

        if (await _tools.VersionProblemAsync(pgDump, connectionString, ct).ConfigureAwait(false) is { } versionProblem)
            return versionProblem;

        Directory.CreateDirectory(_paths.WorkFolder);

        if (await SpaceProblemAsync(ct).ConfigureAwait(false) is { } spaceProblem)
            return spaceProblem;

        run.MigrationId = await NewestMigrationAsync(ct).ConfigureAwait(false);
        run.FileName = BackupNames.For(run.StartedAt, run.MigrationId);

        var environment = BackupTools.EnvironmentFor(connectionString);
        var dump = Path.Combine(_paths.WorkFolder, $"run-{run.Id}.dump");
        var locked = Path.Combine(_paths.WorkFolder, run.FileName);

        // Made empty and owner-only first, so pg_dump writes into a file nobody else can read.
        await using (FolderPlace.OwnerOnly(dump)) { }

        var dumped = await _tools.RunAsync(
            new ToolCall(pgDump, ["--format=custom", "--no-owner", "--no-acl", "--file", dump], environment),
            ct).ConfigureAwait(false);

        if (!dumped.Ok)
            return "pg_dump failed: " + dumped.Problem;

        var tables = await ListCheckAsync(pgRestore, dump, connectionString, ct).ConfigureAwait(false);
        if (tables.Problem is not null)
            return tables.Problem;

        // On the unlocked dump, so no recovery key is needed (plan, Decided 11).
        if (_restoreTest is not null && await _restoreTest.IsDueAsync(ct).ConfigureAwait(false))
        {
            var test = await _restoreTest.RunAsync(dump, connectionString, ct).ConfigureAwait(false);
            run.RestoreTestResult = Short(test.Result, 300);
            run.RestoreTestPassed = test.Passed;

            if (test.Passed == false)
                return "The full test restore failed: " + test.Result;
        }

        await using (FolderPlace.OwnerOnly(locked)) { }

        var lockedResult = await _tools.RunAsync(
            new ToolCall(age, ["--encrypt", "--recipient", publicKey, "--output", locked, dump]),
            ct).ConfigureAwait(false);

        if (!lockedResult.Ok)
            return "age failed: " + lockedResult.Problem;

        // The unlocked copy goes as soon as the locked one exists.
        File.Delete(dump);

        var (hash, bytes) = await FolderPlace.HashAsync(locked, ct).ConfigureAwait(false);

        foreach (var place in places)
        {
            if (await place.PutAsync(run.FileName, locked, hash, bytes, ct).ConfigureAwait(false) is { } putProblem)
                return putProblem;
        }

        run.Place = places.Count > 1 ? BackupPlaces.Both : places[0].Kind;
        run.Bytes = bytes;
        run.CheckedAt = _clock.UtcNow;
        run.CheckResult = $"{tables.Count} tables, read back";

        await PruneAsync(places, settings.BackupsKeep, run.FileName, ct).ConfigureAwait(false);

        return null;
    }

    /// <summary>
    /// Keeps the newest <paramref name="keep"/> backups in each place (never fewer than two) and
    /// deletes the rest. Only names that are backups' are ever looked at, and the one just made is
    /// never deleted.
    /// </summary>
    internal async Task PruneAsync(IReadOnlyList<IBackupPlace> places, int keep, string justMade, CancellationToken ct)
    {
        keep = Math.Max(keep, Settings.MinBackupsKeep);

        foreach (var place in places)
        {
            try
            {
                var names = BackupNames.OldestFirst(await place.ListAsync(ct).ConfigureAwait(false)).ToList();

                foreach (var name in Prunable(names, keep, justMade))
                    await place.DeleteAsync(name, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Amazon.Runtime.AmazonServiceException)
            {
                // The backup is made and checked; an old one left over is a smaller problem than
                // calling the run failed.
                _log.LogWarning("Could not delete old backups from the {Place}: {Problem}", place.Kind, e.Message);
            }
        }
    }

    /// <summary>Which of these (oldest first) go: everything but the newest <paramref name="keep"/>, never the one just made.</summary>
    internal static IEnumerable<string> Prunable(IReadOnlyList<string> oldestFirst, int keep, string justMade)
    {
        keep = Math.Max(keep, Settings.MinBackupsKeep);

        return oldestFirst
            .Take(Math.Max(0, oldestFirst.Count - keep))
            .Where(n => !string.Equals(n, justMade, StringComparison.Ordinal));
    }

    private async Task<string?> SpaceProblemAsync(CancellationToken ct)
    {
        var last = await _db.BackupRuns.AsNoTracking()
            .Where(r => r.Outcome == BackupOutcomes.Ok && r.Bytes != null)
            .OrderByDescending(r => r.StartedAt)
            .Select(r => r.Bytes)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);

        if (last is not { } bytes || bytes <= 0)
            return null;

        try
        {
            var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_paths.WorkFolder))!).AvailableFreeSpace;
            return free < bytes * SpaceNeeded ? "Not enough room on the disk for the backup." : null;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// <c>pg_restore --list</c> on the dump: it must read, name the key tables, and have at least as
    /// many tables as the live database has outside its partitions.
    /// </summary>
    private async Task<(int Count, string? Problem)> ListCheckAsync(
        string pgRestore, string dump, string connectionString, CancellationToken ct)
    {
        // Read whole and kept only where a line names a table: a database with years of
        // partitions lists far more than the 64 KB a tool's output is otherwise cut to.
        var lines = new System.Text.StringBuilder();

        var listed = await _tools.RunAsync(
            new ToolCall(pgRestore, ["--list", dump], ReadOutput: async (stdout, token) =>
            {
                using var reader = new StreamReader(stdout);
                while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
                {
                    if (line.Contains(" TABLE ", StringComparison.Ordinal))
                        lines.AppendLine(line);
                }
            }),
            ct).ConfigureAwait(false);

        if (!listed.Ok)
            return (0, "The backup could not be read back: " + listed.Problem);

        var tables = TablesIn(lines.ToString());

        if (KeyTables.FirstOrDefault(t => !tables.Contains(t)) is { } missing)
            return (tables.Count, $"The backup has no {missing} table.");

        var live = await LiveTableCountAsync(connectionString, ct).ConfigureAwait(false);

        return tables.Count < live
            ? (tables.Count, $"The backup has {tables.Count} tables and the database has {live}.")
            : (tables.Count, null);
    }

    /// <summary>The table names in a <c>pg_restore --list</c>, without their data entries.</summary>
    internal static HashSet<string> TablesIn(string list)
    {
        var tables = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match match in TableLine().Matches(list))
            tables.Add(match.Groups[2].Value.Trim('"'));

        return tables;
    }

    private static async Task<int> LiveTableCountAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        await using var command = new NpgsqlCommand(
            """
            SELECT count(*)::int
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p')
              AND NOT c.relispartition
              AND n.nspname NOT IN ('pg_catalog', 'information_schema')
              AND n.nspname NOT LIKE 'pg_toast%'
            """,
            connection);

        return Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private async Task<string?> NewestMigrationAsync(CancellationToken ct)
        => (await _db.Database.GetAppliedMigrationsAsync(ct).ConfigureAwait(false)).LastOrDefault();

    private static async Task<bool> TryLockAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand($"SELECT pg_try_advisory_lock({LockKey})", connection);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
    }

    private static async Task UnlockAsync(NpgsqlConnection connection)
    {
        try
        {
            await using var command = new NpgsqlCommand($"SELECT pg_advisory_unlock({LockKey})", connection);
            await command.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (NpgsqlException)
        {
            // The connection is closing, which lets go of the lock anyway.
        }
    }

    private static string FirstLine(string text)
        => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? text;

    private static string Short(string text, int limit = 512) => text.Length <= limit ? text : text[..(limit - 1)] + "…";

    [GeneratedRegex(@"^\d+;\s+\d+\s+\d+\s+TABLE\s+(?!DATA\s)(\S+)\s+(\S+)", RegexOptions.Multiline)]
    private static partial Regex TableLine();
}
