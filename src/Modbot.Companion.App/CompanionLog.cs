using System.Runtime.InteropServices;
using Modbot.Core;
using Modbot.Core.Logging;
using Serilog;
using Serilog.Events;

namespace Modbot.Companion.App;

/// <summary>
/// The client's own log: what it is doing, in detail, and why it stopped if it stopped.
/// </summary>
/// <remarks>
/// <para>
/// <strong>What this reads and writes.</strong> Nothing is read. Log lines are written to your
/// disk at <c>%APPDATA%\Modbot\logs\client-&lt;date&gt;.log</c>, one file a day, the last seven kept,
/// and echoed to the terminal the client was started from when there is one. The files never leave
/// the machine: Modbot never uploads its log file. What does leave, while "Send health to the server"
/// is on, is the fixed wording of the last few warnings and errors, with every value, name and path
/// taken out, and the name of the exception's type (<c>ErrorLineSink</c>),
/// inside the small health report each paired server gets. It exists so that when the client
/// misbehaves, the moderator -- or whoever they ask for help -- can open a text file and see what
/// happened, rather than watching a tray icon vanish.
/// </para>
/// <para>
/// The level is Verbose while the client is young. Each tick that read anything from VRChat's log
/// is recorded, and so is every exception with its full stack, because the failure this exists to
/// catch is the one where the client dies on the first log file it meets and there is nothing to
/// go on. <c>MODBOT_COMPANION_LOG_LEVEL</c> (Verbose, Debug, Information, Warning) turns it down.
/// </para>
/// <para>
/// <c>CONSOLE_LOG_MODE</c> changes the shape of the terminal output, and only the terminal output:
/// <c>serilog</c> (the default) for readable lines, <c>json</c> or <c>railway_json</c> for one JSON
/// object per line. See <see cref="ConsoleLogMode"/>. The files are always text.
/// </para>
/// <para>
/// The client is a windowed program, so it has no console of its own; it attaches to the one of
/// the process that started it, which is how <c>dotnet run</c> from a terminal shows output.
/// </para>
/// </remarks>
internal static class CompanionLog
{
    private const uint AttachParentProcess = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint processId);

    /// <summary>Where the log files are, once <see cref="Start"/> has run.</summary>
    public static string? Folder { get; private set; }

    /// <summary>The warnings and errors for the health report, kept while the client runs.</summary>
    public static ErrorLineSink ErrorLines { get; } = new();

    /// <param name="dataFolder">Modbot's own folder (<see cref="Modbot.Companion.Startup.DataFolder"/>).</param>
    public static string LogFolder(string dataFolder) => Path.Combine(dataFolder, "logs");

    /// <param name="dataFolder">Modbot's own folder (<see cref="Modbot.Companion.Startup.DataFolder"/>).</param>
    public static void Start(string dataFolder)
    {
        // Before anything touches System.Console, or the attached console is never picked up.
        if (OperatingSystem.IsWindows())
            AttachConsole(AttachParentProcess);

        var level = Environment.GetEnvironmentVariable("MODBOT_COMPANION_LOG_LEVEL") switch
        {
            { } text when Enum.TryParse<LogEventLevel>(text, ignoreCase: true, out var parsed) => parsed,
            _ => LogEventLevel.Verbose,
        };

        Folder = LogFolder(dataFolder);

        // The console shape is the same choice every Modbot program offers, so a client started
        // from a script that reads JSON gets JSON. The files are always text: they are opened by a
        // person, on their own machine, at an hour when they will not install jq.
        var consoleMode = ModbotConsoleLog.ReadMode();

        const string template = "{Timestamp:HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}";

        // The same floor the servers use, and it does nothing at the default: this client logs at
        // Verbose so that a moderator sending in a log sends everything. Somebody who turns it
        // down to Information is asking for the record rather than the detail, and four lines per
        // call from the HttpClient factory -- the cloud backup, the update check, a model download
        // -- is the detail.
        var config = new LoggerConfiguration()
            .MinimumLevel.Is(level);

        if (level > LogEventLevel.Debug)
            config.MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning);

        Log.Logger = config
            .Enrich.FromLogContext()
            .Enrich.WithProperty(ModbotConsoleLog.ServiceProperty, "Modbot.Companion")
            .Enrich.WithProperty(ModbotConsoleLog.VersionProperty, ModbotVersion.Release)
            .WriteTo.ModbotConsole(consoleMode, level)
            .WriteTo.File(
                Path.Combine(LogFolder(dataFolder), "companion-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                shared: true,
                flushToDiskInterval: TimeSpan.FromSeconds(1),
                outputTemplate: template)
            .WriteTo.Sink(ErrorLines, LogEventLevel.Warning)
            .CreateLogger();

        Log.Information(
            "Modbot Companion {Version} starting; log level {Level}; console {ConsoleMode}; log files in {Directory}",
            ModbotVersion.Release, level, consoleMode, LogFolder(dataFolder));
    }

    public static void Stop() => Log.CloseAndFlush();
}
