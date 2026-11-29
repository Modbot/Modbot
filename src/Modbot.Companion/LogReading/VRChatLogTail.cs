using System.Text;

namespace Modbot.Companion.LogReading;

/// <summary>One line read from the log, and whether it is history or news.</summary>
/// <param name="IsReplay">
/// True for lines that were already in the file when Modbot started. They are read so the client
/// can work out which instance the moderator is currently in, and then <em>not</em> reported —
/// re-sending hours of old observations on every restart would be wrong.
/// </param>
public readonly record struct TailedLine(string Text, bool IsReplay);

/// <summary>What one pass read from one followed log.</summary>
/// <param name="File">The log's full path.</param>
/// <param name="Lines">The complete lines it gained since the last pass; often none.</param>
/// <param name="Grew">Whether lines were read from it in this pass, or it is longer than at the last one.</param>
/// <param name="IsNew">Whether this is the first pass that hands this log out.</param>
/// <param name="Launched">
/// Whether the file appeared while the folder was being watched: VRChat has just been started.
/// </param>
/// <param name="AtStartup">Whether it was already there, and followed, at the first look at the folder.</param>
public sealed record LogBatch(
    string File,
    IReadOnlyList<TailedLine> Lines,
    bool Grew,
    bool IsNew,
    bool Launched,
    bool AtStartup);

/// <summary>
/// Follows VRChat's output logs as they are written, one for each running client.
/// </summary>
/// <remarks>
/// <para><strong>What this reads, exactly.</strong> One folder — VRChat's own log folder, which on
/// Windows is <c>%USERPROFILE%\AppData\LocalLow\VRChat\VRChat</c> — and inside it, only files named
/// <c>output_log_*.txt</c>, which VRChat writes for its own diagnostics. You can open the same file
/// in Notepad and read every byte Modbot reads. Nothing else on the disk is touched: not Steam's
/// configuration, not VRChat's cache, not your documents.</para>
/// <para><strong>What it does with them.</strong> Hands each completed line to the parser. It keeps
/// a byte offset for each log so it does not re-read what it has already seen, and the offsets are
/// all the state there is. No copy of a log is made, and no line is written anywhere.</para>
/// <para><strong>What leaves the machine.</strong> Nothing, from here. Transmission happens much
/// later and only for the handful of recognised event types; see <c>CompanionEvent</c>.</para>
/// <para><strong>Several clients at once.</strong> Each running VRChat writes its own log, and they
/// take turns being the most recently written one. So every log that is being written is followed,
/// each from its own offset. An offset is never given up while the same folder is watched: a log
/// that goes quiet and grows again hours later carries on from where it was, and taking turns never
/// reads anything twice.</para>
/// <para><strong>Which logs are followed.</strong> At the first look: the most recently written
/// one, and any other written within <see cref="WrittenAboutTheSameTime"/> of it (two file times
/// compared with each other; no clock is read). Afterwards: a file that appears, which is VRChat
/// being started; and an older one the moment it is longer than it was at the first look. Whether a
/// followed log's client is still running is a question about time, and is answered by
/// <c>PresenceObserver</c>, not here.</para>
/// <para><strong>History is history, in each log.</strong> What was in a file at the first look is
/// handed out as replay, whenever that file comes to be read. What is written after it is news.</para>
/// <para><strong>Tolerating reality.</strong> VRChat may not be installed, may not be running, may
/// be mid-write, or may have restarted into a new log file. All four are ordinary states and none
/// of them is an error.</para>
/// </remarks>
public sealed class VRChatLogTail
{
    /// <summary>VRChat's own naming. Anything else in that folder is not read.</summary>
    public const string LogFilePattern = "output_log_*.txt";

    /// <summary>
    /// How much of a log is read in one pass. VRChat's log grows to hundreds of megabytes in a long
    /// session, and the first pass over one used to read all of it into a single array, a single
    /// string and a single split -- three copies of the file in memory at once. Now a pass takes
    /// this much and the next pass takes the next slice, from the offset the last one left behind.
    /// Each followed log gets this much in every pass, so a huge one never holds the others up.
    /// </summary>
    public const int DefaultMaxBytesPerPass = 8 * 1024 * 1024;

    /// <summary>
    /// How close two logs' write times are for both to have been in use at once. A running VRChat
    /// writes about every ten seconds.
    /// </summary>
    public static readonly TimeSpan WrittenAboutTheSameTime = TimeSpan.FromMinutes(2);

    private sealed class Followed
    {
        public long Position;

        /// <summary>Where history stops: lines starting before this are replay. Null until measured.</summary>
        public long? HistoryEnd;

        /// <summary>How long the file was at the last pass that could open it.</summary>
        public long SeenLength;

        public bool IsFollowed;
        public bool HandedOut;
        public bool Launched;
        public bool AtStartup;
    }

    private string _directory;
    private readonly int _maxBytesPerPass;
    private readonly Func<string, bool> _heldByWriter;
    private readonly Dictionary<string, Followed> _logs = new(StringComparer.OrdinalIgnoreCase);

    private string? _currentFile;
    private bool _primed;

    /// <param name="directory">The folder to watch.</param>
    /// <param name="maxBytesPerPass">How much of each log one pass reads.</param>
    /// <param name="heldByWriter">
    /// Whether some program still has a file open for writing. Only tests pass one.
    /// </param>
    public VRChatLogTail(
        string directory,
        int maxBytesPerPass = DefaultMaxBytesPerPass,
        Func<string, bool>? heldByWriter = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytesPerPass, 1);
        _directory = directory;
        _maxBytesPerPass = maxBytesPerPass;
        _heldByWriter = heldByWriter ?? HeldOpenForWriting;
    }

    /// <summary>
    /// The most recently written log, or <c>null</c> when there is none. With several clients
    /// running this changes from pass to pass, so nothing about a session may hang on it.
    /// </summary>
    public string? CurrentFile => _currentFile;

    /// <summary>The folder being watched.</summary>
    public string Folder => _directory;

    /// <summary>Goes up each time the folder changes, so a reader knows to forget every log.</summary>
    public int Redirections { get; private set; }

    /// <summary>
    /// Watches a different folder from the next pass on, as if the program had been started
    /// pointing there: whatever log is already sitting in it is history, not events.
    /// </summary>
    public void Redirect(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        _directory = directory;
        _currentFile = null;
        _logs.Clear();
        _primed = false;
        Redirections++;
    }

    /// <summary>How many lines have been handed out. Feeds the "have I stopped understanding the
    /// log" health check, which is the only thing standing between a format change and weeks of
    /// silently missing history.</summary>
    public long LinesRead { get; private set; }

    /// <summary>
    /// Whether some program still has this log open for writing, which is a VRChat still running.
    /// False when that cannot be told, which is always the case outside Windows.
    /// </summary>
    public bool IsHeldByWriter(string file) => _heldByWriter(file);

    /// <summary>Every new line of every followed log, one log after another. See <see cref="ReadLogs"/>.</summary>
    public IReadOnlyList<TailedLine> ReadPending() => [.. ReadLogs().SelectMany(batch => batch.Lines)];

    /// <summary>
    /// Returns, for each followed log, every complete line written since the last call, in the
    /// order of the file names (which VRChat makes from the time it started). Never throws for the
    /// ordinary failures — a missing folder, a file being replaced underneath it, a locked handle —
    /// because a client that dies when VRChat restarts reports nothing for the rest of the evening.
    /// </summary>
    public IReadOnlyList<LogBatch> ReadLogs()
    {
        if (ListLogs() is not { } found)
            return [];

        // Whether this is the first look at the folder at all. It flips even when the folder is
        // empty: if VRChat was not running when Modbot started, the log it writes when it does
        // start is current events, not history, and must not be discarded as replay.
        var firstPass = !_primed;
        _primed = true;

        if (found.Count == 0)
            return [];

        var newest = found[0];
        foreach (var candidate in found)
        {
            if (candidate.WrittenAt > newest.WrittenAt)
                newest = candidate;
        }

        _currentFile = newest.Path;

        var batches = new List<LogBatch>();
        foreach (var (path, writtenAt) in found.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            var recent = newest.WrittenAt - writtenAt <= WrittenAboutTheSameTime;

            if (!_logs.TryGetValue(path, out var log))
            {
                log = new Followed();
                _logs[path] = log;

                // A file that appears while the folder is watched means VRChat was started, and
                // its contents are current. One that appears already long out of date was put
                // there, not written there, and is history like any other old file.
                if (!firstPass && recent)
                {
                    log.Launched = true;
                    log.IsFollowed = true;
                    log.HistoryEnd = 0;
                }
            }

            if (firstPass && recent)
            {
                log.IsFollowed = true;
                log.AtStartup = true;
            }

            if (string.Equals(path, newest.Path, StringComparison.OrdinalIgnoreCase))
                log.IsFollowed = true;

            var (lines, grew) = Read(path, log);
            if (!log.IsFollowed)
                continue;

            batches.Add(new LogBatch(path, lines, grew, !log.HandedOut, log.Launched, log.AtStartup));
            log.HandedOut = true;
        }

        return batches;
    }

    /// <summary>
    /// Measures one log and, once it is followed, reads its next slice. A log that is not followed
    /// yet becomes followed here when it has grown past what it held at the first look.
    /// </summary>
    private (IReadOnlyList<TailedLine> Lines, bool Grew) Read(string path, Followed log)
    {
        byte[] chunk;
        bool longer;
        try
        {
            // FileShare.ReadWrite | Delete: VRChat holds this file open for writing and may delete
            // or replace it at any moment. Anything stricter would fail on a running game.
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            var length = stream.Length;
            log.HistoryEnd ??= length;

            if (length < (log.IsFollowed ? log.Position : log.HistoryEnd))
            {
                // Truncated or rotated in place. Keeping the old offset would skip everything
                // written afterwards, silently, which is the failure mode this whole subsystem is
                // built to avoid.
                log.Position = 0;
                log.HistoryEnd = 0;
                log.SeenLength = 0;
            }

            // Not "has bytes still to hand out": a VRChat that crashed half-way through a line
            // leaves those behind for ever, and its log must not pass for one being written.
            longer = length > log.SeenLength;
            log.SeenLength = length;

            if (!log.IsFollowed)
            {
                if (length <= log.HistoryEnd)
                    return ([], false);

                log.IsFollowed = true;
            }

            stream.Position = log.Position;
            var available = length - log.Position;
            if (available <= 0)
                return ([], false);

            var pending = (int)Math.Min(available, _maxBytesPerPass);
            chunk = new byte[pending];
            var filled = stream.ReadAtLeast(chunk, pending, throwOnEndOfStream: false);
            if (filled < pending)
                chunk = chunk[..filled];
        }
        catch (IOException)
        {
            return ([], false);
        }
        catch (UnauthorizedAccessException)
        {
            return ([], false);
        }

        // Stop at the last newline. What follows it is either a half-written line or a multi-byte
        // character VRChat has not finished writing; either way it is not ours yet, and the offset
        // is left behind it so the next pass picks it up whole.
        var lastNewline = Array.LastIndexOf(chunk, (byte)'\n');
        if (lastNewline < 0)
            return ([], longer);

        var complete = lastNewline + 1;

        // Every line that starts inside the history is history, a line VRChat was half-way through
        // included; the first one that starts after it is news.
        var historyBytes = (log.HistoryEnd ?? 0) - log.Position;
        var replayBytes = 0;
        if (historyBytes >= complete)
        {
            replayBytes = complete;
        }
        else if (historyBytes > 0)
        {
            var from = (int)historyBytes - 1;
            replayBytes = Array.IndexOf(chunk, (byte)'\n', from, complete - from) + 1;
        }

        log.Position += complete;

        var result = new List<TailedLine>();
        AddLines(result, chunk.AsSpan(0, replayBytes), replay: true);
        AddLines(result, chunk.AsSpan(replayBytes, complete - replayBytes), replay: false);

        LinesRead += result.Count;
        return (result, true);
    }

    private static void AddLines(List<TailedLine> into, ReadOnlySpan<byte> bytes, bool replay)
    {
        if (bytes.IsEmpty)
            return;

        // A byte-order mark, if the file has one, would otherwise ride along on the first line and
        // stop it matching any known shape.
        var text = Encoding.UTF8.GetString(bytes).TrimStart('﻿');

        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            into.Add(new TailedLine(line.TrimEnd('\r'), replay));
    }

    /// <summary>
    /// The logs in the folder and when each was last written, or null when the folder could not be
    /// listed this time.
    /// </summary>
    private List<(string Path, DateTime WrittenAt)>? ListLogs()
    {
        try
        {
            return [.. Directory.EnumerateFiles(_directory, LogFilePattern)
                .Select(path => (path, File.GetLastWriteTimeUtc(path)))];
        }
        catch (DirectoryNotFoundException)
        {
            // VRChat has never run on this machine, or is not installed. Ordinary, not an error,
            // and the same as an empty folder as far as history goes.
            return [];
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Windows refuses to open a file without sharing writes while somebody has it open for
    /// writing, which makes the refusal the answer. The handle is closed at once. Linux (VRChat
    /// under Proton) has no such rule, so there the answer is always "cannot tell".
    /// </summary>
    private static bool HeldOpenForWriting(string path)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
