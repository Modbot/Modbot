using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Modbot.Backups.Tools;

/// <summary>One run of an outside program: what it ended with, and the last thing it said.</summary>
/// <param name="ExitCode">The program's exit code. -1 when it was stopped.</param>
/// <param name="Problem">
/// The last line it wrote to standard error, trimmed and shortened, with the database password
/// taken out. Empty when it said nothing.
/// </param>
/// <param name="Output">What it wrote to standard output, when the caller did not read that itself.</param>
/// <param name="Errors">
/// The last few kilobytes of what it wrote to standard error, with the database password taken
/// out. For a caller that has to tell one kind of error from another; never logged as it is.
/// </param>
public sealed record ToolResult(int ExitCode, string Problem, string Output, string Errors = "")
{
    public bool Ok => ExitCode == 0;
}

/// <summary>What to run, and how to feed it.</summary>
/// <param name="Program">The full path of the program, from <see cref="BackupTools.Find"/>.</param>
/// <param name="Arguments">Each one passed as it is, never through a shell.</param>
/// <param name="Environment">Added to the program's environment. Every inherited <c>PG*</c> variable is removed first.</param>
/// <param name="WriteInput">Writes the program's standard input, then the input is closed. Null closes it at once.</param>
/// <param name="ReadOutput">
/// Reads the program's standard output. Null collects up to 64 KB of it as text.
/// </param>
/// <param name="StopAfterRead">
/// Stop the program once <paramref name="ReadOutput"/> returns, and count that as success: the
/// caller has what it wanted and the rest would be wasted work.
/// </param>
public sealed record ToolCall(
    string Program,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string>? Environment = null,
    Func<Stream, CancellationToken, Task>? WriteInput = null,
    Func<Stream, CancellationToken, Task>? ReadOutput = null,
    bool StopAfterRead = false);

/// <summary>
/// Finds and runs the outside programs a backup needs: <c>pg_dump</c>, <c>pg_restore</c>,
/// <c>age</c> and <c>age-keygen</c>.
/// </summary>
/// <remarks>
/// <para>
/// <strong>The database password only ever goes to the program's own environment.</strong> Never
/// on the command line, where anybody on the machine can read it in the process list, and never
/// in a log line: what the program writes to standard error is cut to its last line and has the
/// password taken out before anything else sees it.
/// </para>
/// <para>
/// A program is run at a lower priority than Modbot, so a long dump does not make the moderation
/// pages slow, and is stopped (with everything it started) when the run is cancelled or Modbot
/// shuts down.
/// </para>
/// </remarks>
public sealed partial class BackupTools
{
    public const string PgDump = "pg_dump";
    public const string PgRestore = "pg_restore";
    public const string Age = "age";
    public const string AgeKeygen = "age-keygen";

    private const int OutputLimit = 64 * 1024;
    private const int ProblemLimit = 300;

    private readonly ILogger<BackupTools> _log;
    private readonly Func<string, string?> _readEnvironment;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, IEnumerable<string>> _listDirectories;

    public BackupTools(ILogger<BackupTools> log)
        : this(log, Environment.GetEnvironmentVariable, File.Exists, ListDirectories)
    {
    }

    /// <summary>The seam the tests use, so finding a program can be tried without one installed.</summary>
    internal BackupTools(
        ILogger<BackupTools> log,
        Func<string, string?> readEnvironment,
        Func<string, bool> fileExists,
        Func<string, IEnumerable<string>> listDirectories)
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
        _readEnvironment = readEnvironment;
        _fileExists = fileExists;
        _listDirectories = listDirectories;
    }

    /// <summary>
    /// The full path of a program, or null when it is not installed.
    /// </summary>
    /// <remarks>
    /// The PostgreSQL programs are looked for in PostgreSQL's own version folders first, newest
    /// first, because the image installs them there and a newer <c>pg_dump</c> can back up an older
    /// server where an older one cannot. Then the path, which is where <c>age</c> is and where a
    /// developer's own install usually is.
    /// </remarks>
    public string? Find(string program)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(program);

        var windows = OperatingSystem.IsWindows();
        var name = windows ? program + ".exe" : program;

        if (program is PgDump or PgRestore)
        {
            var roots = windows
                ? new[] { @"C:\Program Files\PostgreSQL" }
                : new[] { "/usr/lib/postgresql" };

            foreach (var root in roots)
            {
                var versions = _listDirectories(root)
                    .Select(d => (Path: d, Major: int.TryParse(Path.GetFileName(d), out var m) ? m : -1))
                    .Where(v => v.Major > 0)
                    .OrderByDescending(v => v.Major);

                foreach (var version in versions)
                {
                    var candidate = Path.Combine(version.Path, "bin", name);
                    if (_fileExists(candidate))
                        return candidate;
                }
            }
        }

        var path = _readEnvironment("PATH") ?? string.Empty;

        foreach (var folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(folder.Trim('"'), name);
            if (_fileExists(candidate))
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// The environment that points a PostgreSQL program at the same database Modbot uses.
    /// </summary>
    /// <remarks>
    /// Built from the Npgsql connection string Modbot already made from <c>DATABASE_URL</c>, so the
    /// keyword form (compose) and the <c>postgres://</c> form (Railway) both arrive here already in
    /// one shape. <c>PGSSLMODE</c> follows the connection's own SSL setting, so a managed database
    /// that requires it gets it.
    /// </remarks>
    public static IReadOnlyDictionary<string, string> EnvironmentFor(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(builder.Host))
            environment["PGHOST"] = builder.Host;

        environment["PGPORT"] = builder.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (!string.IsNullOrWhiteSpace(builder.Username))
            environment["PGUSER"] = builder.Username;

        if (!string.IsNullOrEmpty(builder.Password))
            environment["PGPASSWORD"] = builder.Password;

        if (!string.IsNullOrWhiteSpace(builder.Database))
            environment["PGDATABASE"] = builder.Database;

        environment["PGSSLMODE"] = builder.SslMode switch
        {
            SslMode.Disable => "disable",
            SslMode.Allow => "allow",
            SslMode.Require => "require",
            SslMode.VerifyCA => "verify-ca",
            SslMode.VerifyFull => "verify-full",
            _ => "prefer",
        };

        if (!string.IsNullOrWhiteSpace(builder.RootCertificate))
            environment["PGSSLROOTCERT"] = builder.RootCertificate;

        if (builder.Timeout > 0)
            environment["PGCONNECT_TIMEOUT"] = builder.Timeout.ToString(System.Globalization.CultureInfo.InvariantCulture);

        environment["PGAPPNAME"] = "modbot-backup";

        return environment;
    }

    /// <summary>The same environment, pointed at another database on the same server.</summary>
    public static IReadOnlyDictionary<string, string> EnvironmentFor(string connectionString, string database)
    {
        var environment = new Dictionary<string, string>(EnvironmentFor(connectionString), StringComparer.Ordinal)
        {
            ["PGDATABASE"] = database,
        };

        return environment;
    }

    /// <summary>The major version in a program's <c>--version</c> line, or null.</summary>
    /// <example><c>pg_dump (PostgreSQL) 18.1 (Ubuntu 18.1-1.pgdg24.04+2)</c> is 18.</example>
    public static int? MajorOf(string versionLine)
    {
        if (string.IsNullOrWhiteSpace(versionLine))
            return null;

        var match = PostgresVersion().Match(versionLine);
        return match.Success && int.TryParse(match.Groups[1].Value, out var major) ? major : null;
    }

    /// <summary>The major version of the server, from <c>server_version_num</c> (160004 is 16).</summary>
    public static int MajorOfServer(int serverVersionNum) => serverVersionNum / 10000;

    /// <summary>
    /// The one sentence that stops a backup before it starts because the tool is too old, or null
    /// when it is fine.
    /// </summary>
    public static string? VersionProblem(int? toolMajor, int serverMajor)
    {
        if (toolMajor is null)
            return "Could not tell which version pg_dump is.";

        return toolMajor < serverMajor
            ? $"pg_dump is PostgreSQL {toolMajor} and the database is PostgreSQL {serverMajor}, so it cannot back it up. Update Modbot's image."
            : null;
    }

    /// <summary>
    /// Asks the server for its version and <c>pg_dump</c> for its own, and says why they do not
    /// fit, or null when they do.
    /// </summary>
    public async Task<string?> VersionProblemAsync(string pgDump, string connectionString, CancellationToken ct)
    {
        int serverMajor;

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("SHOW server_version_num", connection);
            var text = Convert.ToString(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
            serverMajor = MajorOfServer(int.Parse(text ?? "0", System.Globalization.CultureInfo.InvariantCulture));
        }

        return VersionProblem(await MajorOfAsync(pgDump, ct).ConfigureAwait(false), serverMajor);
    }

    /// <summary>Asks a PostgreSQL program for its major version.</summary>
    public async Task<int?> MajorOfAsync(string program, CancellationToken ct)
    {
        var result = await RunAsync(new ToolCall(program, ["--version"]), ct).ConfigureAwait(false);
        return result.Ok ? MajorOf(result.Output) : null;
    }

    /// <summary>
    /// Runs a program to the end, or until <paramref name="ct"/> is cancelled, when it is stopped
    /// with everything it started and the cancellation is thrown.
    /// </summary>
    public async Task<ToolResult> RunAsync(ToolCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);

        var start = new ProcessStartInfo
        {
            FileName = call.Program,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in call.Arguments)
            start.ArgumentList.Add(argument);

        // Nothing inherited may point the program somewhere else: a PGHOST or PGPASSFILE left in
        // the container's environment would quietly back up a different database.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("PG", StringComparison.Ordinal)).ToList())
            start.Environment.Remove(key);

        // Messages in English whatever the machine is set to, so the sentence on Health is one a
        // reader of the docs will recognise.
        start.Environment["LC_MESSAGES"] = "C";

        if (call.Environment is not null)
        {
            foreach (var (key, value) in call.Environment)
                start.Environment[key] = value;
        }

        var password = call.Environment is not null && call.Environment.TryGetValue("PGPASSWORD", out var p) ? p : null;

        using var process = new Process { StartInfo = start };

        if (!process.Start())
            throw new InvalidOperationException($"{Path.GetFileName(call.Program)} could not be started.");

        Lower(process);

        var stderr = new TailBuffer(8 * 1024);
        var stderrTask = PumpErrorsAsync(process.StandardError, stderr);

        string output = string.Empty;
        var stoppedEarly = false;

        try
        {
            var inputTask = Task.Run(async () =>
            {
                try
                {
                    if (call.WriteInput is not null)
                        await call.WriteInput(process.StandardInput.BaseStream, ct).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // The program closed its input early, which is its business.
                }
                finally
                {
                    try { process.StandardInput.Close(); } catch (IOException) { }
                }
            }, ct);

            if (call.ReadOutput is not null)
            {
                await call.ReadOutput(process.StandardOutput.BaseStream, ct).ConfigureAwait(false);

                if (call.StopAfterRead && !process.HasExited)
                {
                    stoppedEarly = true;
                    Stop(process);
                }
            }
            else
            {
                output = await ReadLimitedAsync(process.StandardOutput, ct).ConfigureAwait(false);
            }

            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            await inputTask.ConfigureAwait(false);
        }
        catch
        {
            // Cancelled, or reading failed: either way the program must not outlive the run.
            Stop(process);
            throw;
        }

        await stderrTask.ConfigureAwait(false);

        var exit = stoppedEarly ? 0 : process.ExitCode;
        var errors = stderr.ToString();
        var problem = ProblemOf(errors, password);

        if (!string.IsNullOrEmpty(password))
            errors = errors.Replace(password, "***", StringComparison.Ordinal);

        if (exit != 0)
            _log.LogDebug("{Program} ended with {ExitCode}: {Problem}", Path.GetFileName(call.Program), exit, problem);

        return new ToolResult(exit, problem, output, errors);
    }

    /// <summary>
    /// The last thing a program said, as one short line with the password taken out.
    /// </summary>
    internal static string ProblemOf(string stderr, string? password)
    {
        // The last line that says what went wrong. age ends every error with a line asking for
        // bug reports, which is no use on Health.
        var lines = stderr
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.Contains("report unexpected or unhelpful errors", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var line = lines.LastOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase))
                   ?? lines.LastOrDefault()
                   ?? string.Empty;

        if (!string.IsNullOrEmpty(password))
            line = line.Replace(password, "***", StringComparison.Ordinal);

        // pg_dump starts every line with its own name, which the sentence around it already says.
        line = ProgramPrefix().Replace(line, string.Empty);

        return line.Length <= ProblemLimit ? line : line[..ProblemLimit] + "…";
    }

    private static void Lower(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            // Not allowed here. It runs at Modbot's own priority, which is only slower for Modbot.
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
    }

    private static async Task PumpErrorsAsync(StreamReader reader, TailBuffer into)
    {
        var buffer = new char[4096];
        int read;

        try
        {
            while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                into.Append(buffer.AsSpan(0, read));
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // The program was stopped.
        }
    }

    private static async Task<string> ReadLimitedAsync(StreamReader reader, CancellationToken ct)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int read;

        while ((read = await reader.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (text.Length < OutputLimit)
                text.Append(buffer, 0, Math.Min(read, OutputLimit - text.Length));
        }

        return text.ToString();
    }

    private static IEnumerable<string> ListDirectories(string root)
    {
        try
        {
            return Directory.Exists(root) ? Directory.GetDirectories(root) : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"\(PostgreSQL\)\s+(\d+)")]
    private static partial Regex PostgresVersion();

    [GeneratedRegex(@"^(pg_dump|pg_restore|age|age-keygen):\s*(error:\s*)?", RegexOptions.IgnoreCase)]
    private static partial Regex ProgramPrefix();

    /// <summary>Keeps the last few kilobytes of what a program wrote, however much it wrote.</summary>
    private sealed class TailBuffer(int size)
    {
        private readonly StringBuilder _text = new();

        public void Append(ReadOnlySpan<char> chunk)
        {
            lock (_text)
            {
                _text.Append(chunk);
                if (_text.Length > size * 2)
                    _text.Remove(0, _text.Length - size);
            }
        }

        public override string ToString()
        {
            lock (_text)
                return _text.ToString();
        }
    }
}
