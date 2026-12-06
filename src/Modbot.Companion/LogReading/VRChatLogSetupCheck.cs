using System.Text;
using Modbot.Core.Time;

namespace Modbot.Companion.LogReading;

/// <summary>What a look at VRChat's log folder found.</summary>
public enum LogSetupResult
{
    /// <summary>The log folder is not there. VRChat has not run here yet, or the folder is somewhere else.</summary>
    NoFolder,

    /// <summary>The folder has no log in it.</summary>
    NoLog,

    /// <summary>The newest log has not been written for a while, so VRChat is not running.</summary>
    NotRunning,

    /// <summary>VRChat is running and has not written enough yet to tell.</summary>
    TooEarly,

    /// <summary>The log has lines Modbot understands, and the kind it reads.</summary>
    Fine,

    /// <summary>VRChat is writing, and none of what it wrote has the shape Modbot understands.</summary>
    LinesNotUnderstood,

    /// <summary>VRChat is writing lines Modbot understands, and none of the kind it reads.</summary>
    SettingsOff,
}

/// <summary>Whether a result is one to tell the moderator about.</summary>
public static class LogSetupResults
{
    public static bool IsProblem(this LogSetupResult result)
        => result is LogSetupResult.LinesNotUnderstood or LogSetupResult.SettingsOff;
}

/// <summary>
/// Checks, as soon as the client looks and again whenever VRChat starts, that VRChat is writing the
/// lines Modbot reads.
/// </summary>
/// <remarks>
/// <para><strong>What this reads.</strong> The first part of the newest log in VRChat's own log
/// folder, the same file <see cref="VRChatLogTail"/> follows, opened for reading and shared exactly
/// as the tail opens it. Nothing else on the disk is touched, and Steam's and VRChat's own
/// configuration are not: the settings are told from the log itself, because what matters is whether
/// the VRChat that is running is writing them, not whether a file says it should.
/// Nothing is stored or sent.</para>
/// <para><strong>What it decides.</strong> Whether the log has lines in VRChat's shape, and whether
/// any of them are <c>[Behaviour]</c> lines, which are the ones Modbot reads. Neither is a verdict
/// on a log that has only just begun: that is <see cref="LogSetupResult.TooEarly"/>, looked at again
/// when the file has grown.</para>
/// <para><strong>When it looks again.</strong> A verdict stands for as long as the same log is the
/// newest one. VRChat started again, with or without its settings changed, writes a new log, and
/// that is read afresh, so a moderator who fixes the settings is told it worked without asking.
/// The ten-minute warning in <c>LogHealth</c> stays as the backstop for everything that goes wrong
/// after this look.</para>
/// <para><strong>Not measured.</strong> That a VRChat without its logging settings writes no
/// <c>[Behaviour]</c> lines has not been checked against a real log from one; see the design spec,
/// section 2.2. A wrong verdict here is cleared by the live counters once a line is understood.</para>
/// </remarks>
public sealed class VRChatLogSetupCheck(IModbotClock clock, TimeSpan runningWithin)
{
    /// <summary>The most of a log's beginning that is read. Startup lines come first in the file.</summary>
    public const int HeadBytes = 1024 * 1024;

    /// <summary>
    /// How many lines a log needs before its lack of <c>[Behaviour]</c> lines means something. Measured
    /// on four real logs from a correctly set up VRChat: the first <c>[Behaviour]</c> line is line 43
    /// (byte 3930) in every one, so 1000 lines is more than twenty times what start-up needs.
    /// </summary>
    public const int LinesNeededToJudge = 1000;

    private const string BehaviourTag = "Behaviour";

    private string? _judgedFile;
    private long _lengthAtLastRead = -1;

    /// <summary>What the last look found.</summary>
    public LogSetupResult Result { get; private set; } = LogSetupResult.NoLog;

    /// <summary>Looks at the folder now, reading the newest log only if it has not been judged already.</summary>
    public LogSetupResult Look(string folder)
    {
        Result = Judge(folder);
        return Result;
    }

    private LogSetupResult Judge(string folder)
    {
        string newest;
        DateTime writtenAt;
        long length;
        try
        {
            if (!Directory.Exists(folder))
                return LogSetupResult.NoFolder;

            var info = new DirectoryInfo(folder)
                .EnumerateFiles(VRChatLogTail.LogFilePattern)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();

            if (info is null)
                return LogSetupResult.NoLog;

            newest = info.FullName;
            writtenAt = info.LastWriteTimeUtc;
            length = info.Length;
        }
        catch (IOException)
        {
            return Result;
        }
        catch (UnauthorizedAccessException)
        {
            return Result;
        }

        if (clock.UtcNow - new DateTimeOffset(writtenAt, TimeSpan.Zero) > runningWithin)
        {
            _judgedFile = null;
            _lengthAtLastRead = -1;
            return LogSetupResult.NotRunning;
        }

        if (string.Equals(newest, _judgedFile, StringComparison.OrdinalIgnoreCase))
        {
            // The same log: a standing verdict stands, and an early one waits for the file to grow.
            if (Result is not LogSetupResult.TooEarly || length == _lengthAtLastRead)
                return Result;
        }
        else
        {
            _judgedFile = newest;
        }

        _lengthAtLastRead = length;
        return Read(newest) ?? Result;
    }

    /// <summary>The verdict on the beginning of one log, or null when it could not be opened.</summary>
    private static LogSetupResult? Read(string path)
    {
        byte[] head;
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            head = new byte[(int)Math.Min(stream.Length, HeadBytes)];
            var filled = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            head = head[..filled];
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        // Only whole lines: the last one may still be being written.
        var lastNewline = Array.LastIndexOf(head, (byte)'\n');
        if (lastNewline < 0)
            return LogSetupResult.TooEarly;

        var lines = Encoding.UTF8.GetString(head, 0, lastNewline + 1)
            .TrimStart('﻿')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var understood = 0;
        var behaviour = 0;
        foreach (var raw in lines)
        {
            if (!VRChatLogLineParser.TryParse(raw.TrimEnd('\r'), out var line))
                continue;

            understood++;
            if (line.Tag == BehaviourTag)
                behaviour++;
        }

        if (behaviour > 0)
            return LogSetupResult.Fine;

        if (lines.Length < LinesNeededToJudge)
            return LogSetupResult.TooEarly;

        return understood == 0 ? LogSetupResult.LinesNotUnderstood : LogSetupResult.SettingsOff;
    }
}
