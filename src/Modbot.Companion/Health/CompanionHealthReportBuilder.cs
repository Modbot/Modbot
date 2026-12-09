using Modbot.Companion.Clips;
using Modbot.Companion.Listening;
using Modbot.Companion.Pipeline;
using Modbot.Companion.Presentation;
using Modbot.Shared.Companion;

namespace Modbot.Companion.Health;

/// <summary>
/// Turns what the window shows into the report sent to a server (companion health, issue #5). Pure:
/// a snapshot in, a report out.
/// </summary>
/// <remarks>
/// Every state becomes a word from <see cref="CompanionHealthWords"/>, chosen here, so no sentence,
/// path, microphone name or folder name from the snapshot can reach the wire. The free-text
/// <c>Detail</c>, <c>LastProblem</c> and <c>Warnings</c> of the snapshot are never read.
/// </remarks>
public static class CompanionHealthReportBuilder
{
    /// <param name="snapshot">What the window shows now.</param>
    /// <param name="live">The server's own <c>Live</c> word from the window's row for it (Off, Connecting, Live, Polling or Stopped).</param>
    /// <param name="waiting">Events waiting to be sent to this server.</param>
    /// <param name="errors">Warning and error lines not yet sent to this server.</param>
    /// <param name="now">The companion's own clock.</param>
    /// <param name="paused">This is the last report before the moderator pauses this server.</param>
    /// <param name="turnedOff">The moderator turned the health switch off; this is the last report.</param>
    /// <param name="closing">The companion is closing normally.</param>
    public static CompanionHealthReport Build(
        CompanionAppSnapshot snapshot,
        string? live,
        int waiting,
        IReadOnlyList<CompanionHealthError> errors,
        DateTimeOffset now,
        bool paused = false,
        bool turnedOff = false,
        bool closing = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(errors);

        return new CompanionHealthReport(
            now,
            paused,
            turnedOff,
            closing,
            LogReading(snapshot.LogStatus),
            snapshot.Clips is { } clips ? Clip(clips.State) : "off",
            snapshot.Listening is { } listening ? Microphone(listening.State) : "off",
            snapshot.Listening?.MicrophoneMissing ?? false,
            OverlayWord(snapshot.Overlay),
            closing ? "stopped" : LiveLink(live),
            Math.Max(0, waiting),
            [.. errors.Take(CompanionHealthWords.MaxErrorsPerReport)]);
    }

    public static string LogReading(LogHealthStatus status) => status switch
    {
        LogHealthStatus.Idle => "idle",
        LogHealthStatus.Healthy => "healthy",
        LogHealthStatus.Quiet => "quiet",
        LogHealthStatus.NotUnderstood => "notUnderstood",
        _ => "idle",
    };

    public static string Clip(ClipRecordingState state) => state switch
    {
        ClipRecordingState.Off => "off",
        ClipRecordingState.Waiting => "waiting",
        ClipRecordingState.Recording => "recording",
        ClipRecordingState.NotOnThisMachine => "notOnThisMachine",
        ClipRecordingState.FolderUnusable => "folderUnusable",
        ClipRecordingState.NoWindow => "noWindow",
        ClipRecordingState.NothingRecordedYet => "nothingRecordedYet",
        ClipRecordingState.VRChatMinimised => "minimised",
        ClipRecordingState.MinimisedNothingRecordedYet => "minimised",
        ClipRecordingState.RecordingOlderWay => "recordingOlderWay",
        ClipRecordingState.Failed => "failed",
        _ => "off",
    };

    public static string Microphone(ListeningState state) => state switch
    {
        ListeningState.Off => "off",
        ListeningState.NotOnThisMachine => "notOnThisMachine",
        ListeningState.Getting => "getting",
        ListeningState.NoModel => "noModel",
        ListeningState.Waiting => "waiting",
        ListeningState.Listening => "listening",
        ListeningState.NoMicrophone => "noMicrophone",
        _ => "off",
    };

    /// <summary>The window's live-link word in lower case, or "off" when it is not one the server knows.</summary>
    public static string LiveLink(string? live)
    {
        var word = live?.ToLowerInvariant();
        return word is not null && CompanionHealthWords.LiveLinkStates.Contains(word) ? word : "off";
    }

    /// <summary>The state word only, never the free-text detail.</summary>
    public static string OverlayWord(OverlayStatus? overlay)
    {
        if (overlay is null)
            return "notSetUp";

        if (overlay.State == OverlayStatus.CouldNotStartState)
            return "couldNotStart";

        if (overlay.State == "not set up")
            return "notSetUp";

        return overlay.On ? "on" : "off";
    }
}
