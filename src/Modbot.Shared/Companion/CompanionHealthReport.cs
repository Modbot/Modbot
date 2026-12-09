using System.Text.Json.Serialization;

namespace Modbot.Shared.Companion;

/// <summary>
/// How a paired companion says it is doing, kept where both the companion and the server read it
/// so the two cannot drift (companion health on the site, 2026-12-06).
/// </summary>
/// <remarks>
/// <para>
/// Sent to <c>POST /api/v{n}/companion/health</c> with the device token, about once a minute and
/// again when a state changes. The server answers <c>204</c>. The version and platform are not in
/// the body: the server already reads them from the request.
/// </para>
/// <para>
/// <strong>States are words, never sentences.</strong> The site turns each word into a label, so a
/// reworded label never needs a companion update. A word a newer companion invents is kept and
/// shown as it is. The words the server knows are in <see cref="CompanionHealthWords"/>.
/// </para>
/// <para>
/// <strong>What is never in it:</strong> tokens, pairing codes, anything from VRChat's log or the
/// companion's own log file, names or ids of people, worlds or instances, microphone or folder
/// names, paths, the computer's name, the free-text detail of any status, and exception messages.
/// </para>
/// <para>
/// <strong>Pause.</strong> Nothing is sent for a server while it is paused. Just before the pause
/// the companion sends one last report with <see cref="Paused"/> set, and the site shows
/// "Paused" from that report and never counts the companion as quiet.
/// </para>
/// </remarks>
/// <param name="SentAt">The companion's own clock, a hint at most. The server stamps its own time and never uses this one for "quiet".</param>
/// <param name="Paused">The last report before the moderator paused this server.</param>
/// <param name="TurnedOff">The last report before the moderator turned health reporting off.</param>
/// <param name="Closing">The last report of a clean exit, so a closed PC is told apart from a vanished one.</param>
/// <param name="LogReading">One of <see cref="CompanionHealthWords.LogReadings"/>.</param>
/// <param name="Clips">One of <see cref="CompanionHealthWords.ClipStates"/>.</param>
/// <param name="Microphone">One of <see cref="CompanionHealthWords.MicrophoneStates"/>.</param>
/// <param name="MicrophoneMissing">The saved microphone is not plugged in.</param>
/// <param name="Overlay">One of <see cref="CompanionHealthWords.OverlayStates"/>: the state word only, never the detail text.</param>
/// <param name="LiveLink">One of <see cref="CompanionHealthWords.LiveLinkStates"/>.</param>
/// <param name="Waiting">How many events are waiting to be sent.</param>
/// <param name="Errors">Warnings and errors the companion logged since the last report, in reduced form.</param>
public sealed record CompanionHealthReport(
    [property: JsonPropertyName("sentAt")] DateTimeOffset? SentAt,
    [property: JsonPropertyName("paused")] bool Paused,
    [property: JsonPropertyName("turnedOff")] bool TurnedOff,
    [property: JsonPropertyName("closing")] bool Closing,
    [property: JsonPropertyName("logReading")] string? LogReading,
    [property: JsonPropertyName("clips")] string? Clips,
    [property: JsonPropertyName("microphone")] string? Microphone,
    [property: JsonPropertyName("microphoneMissing")] bool MicrophoneMissing,
    [property: JsonPropertyName("overlay")] string? Overlay,
    [property: JsonPropertyName("liveLink")] string? LiveLink,
    [property: JsonPropertyName("waiting")] int Waiting,
    [property: JsonPropertyName("errors")] IReadOnlyList<CompanionHealthError>? Errors);

/// <summary>
/// One warning or error from the companion's own log, reduced at the source: the fixed wording
/// before values were filled in, and nothing about the exception except its type name.
/// </summary>
/// <param name="At">When it was logged, on the companion's clock.</param>
/// <param name="Level">One of <see cref="CompanionHealthWords.ErrorLevels"/>.</param>
/// <param name="Area">The log's own area tag, such as clips or overlay. At most 32 characters.</param>
/// <param name="What">The wording with the placeholders removed. At most 120 characters.</param>
/// <param name="Kind">The exception's type name, when there was one. At most 64 characters.</param>
/// <param name="Times">How many times in a row the same line came up.</param>
public sealed record CompanionHealthError(
    [property: JsonPropertyName("at")] DateTimeOffset At,
    [property: JsonPropertyName("level")] string? Level,
    [property: JsonPropertyName("area")] string? Area,
    [property: JsonPropertyName("what")] string? What,
    [property: JsonPropertyName("kind")] string? Kind,
    [property: JsonPropertyName("times")] int Times);

/// <summary>The words a report may use, and the limits the server holds it to.</summary>
public static class CompanionHealthWords
{
    public static readonly IReadOnlyList<string> LogReadings = ["idle", "healthy", "quiet", "notUnderstood"];

    public static readonly IReadOnlyList<string> ClipStates =
    [
        "off", "waiting", "recording", "recordingOlderWay", "minimised", "noWindow",
        "nothingRecordedYet", "folderUnusable", "notOnThisMachine", "failed",
    ];

    public static readonly IReadOnlyList<string> MicrophoneStates =
        ["off", "notOnThisMachine", "getting", "noModel", "waiting", "listening", "noMicrophone"];

    public static readonly IReadOnlyList<string> OverlayStates = ["off", "on", "couldNotStart", "notSetUp"];

    public static readonly IReadOnlyList<string> LiveLinkStates = ["off", "connecting", "live", "polling", "stopped"];

    public const string Warning = "warning";

    public const string Error = "error";

    public static readonly IReadOnlyList<string> ErrorLevels = [Warning, Error];

    /// <summary>The longest a state word is kept.</summary>
    public const int MaxWord = 32;

    public const int MaxArea = 32;

    public const int MaxWhat = 120;

    public const int MaxKind = 64;

    /// <summary>The most error lines one report may carry; more are dropped.</summary>
    public const int MaxErrorsPerReport = 20;

    /// <summary>The largest body the server reads.</summary>
    public const int MaxBodyBytes = 8 * 1024;
}
