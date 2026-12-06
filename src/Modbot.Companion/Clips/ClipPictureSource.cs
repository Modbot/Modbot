namespace Modbot.Companion.Clips;

/// <summary>Where the pictures in a clip come from.</summary>
public enum ClipPictureSource
{
    /// <summary>
    /// Windows hands over VRChat's own window, so the picture is VRChat's whether or not anything
    /// covers it, and whichever screen it is on.
    /// </summary>
    WindowCapture,

    /// <summary>
    /// The older way: a copy of the screen VRChat is on, cut down to VRChat's window. It only has
    /// VRChat's picture while VRChat is the window in front.
    /// </summary>
    DesktopCopy,
}

/// <summary>Why the recorder is using the older way rather than VRChat's own window.</summary>
public enum OlderWayReason
{
    /// <summary>This Windows is older than version 1903, which cannot hand over one window.</summary>
    WindowsTooOld,

    /// <summary>Windows says it will not hand over a window on this PC.</summary>
    NotAllowed,

    /// <summary>Windows would not start handing over VRChat's window.</summary>
    CouldNotStart,

    /// <summary>Windows was asked and no picture of VRChat's window came.</summary>
    NoPictureCame,
}

/// <summary>Which way the pictures come, and when the recorder gives up on the better one.</summary>
/// <remarks>It reads nothing: the caller passes the numbers and answers it already has.</remarks>
public static class ClipPictureSourceRule
{
    /// <summary>Windows 10 version 1903, the first build that can hand over one window.</summary>
    public const int FirstBuildThatCanCapture = 18362;

    /// <summary>How long the first picture of VRChat's window is waited for before the older way is used.</summary>
    public static readonly TimeSpan HowLongToWaitForTheFirstPicture = TimeSpan.FromSeconds(5);

    /// <summary>Whether this Windows can hand over VRChat's window rather than the screen.</summary>
    public static bool CanCapture(int windowsBuild) => windowsBuild >= FirstBuildThatCanCapture;

    /// <summary>
    /// Why VRChat's own window cannot be used on this PC, or null when it can be tried.
    /// </summary>
    /// <param name="windowsBuild">The Windows build number.</param>
    /// <param name="windowsAllows">Whether Windows says it will hand over a window here.</param>
    public static OlderWayReason? WhyNotCapture(int windowsBuild, bool windowsAllows)
    {
        if (!CanCapture(windowsBuild))
            return OlderWayReason.WindowsTooOld;

        return windowsAllows ? null : OlderWayReason.NotAllowed;
    }

    /// <summary>
    /// Whether a window that is there and not minimised has had long enough to produce its first
    /// picture. Only a window with a picture to give is waited on, so a minimised one never runs
    /// this out.
    /// </summary>
    /// <param name="waited">How long a window with a picture to give has been waited on.</param>
    public static bool GaveUpWaiting(TimeSpan waited) => waited >= HowLongToWaitForTheFirstPicture;

    /// <summary>The sentence for the settings screen and the log: why the older way is in use.</summary>
    public static string Sentence(OlderWayReason reason) => reason switch
    {
        OlderWayReason.WindowsTooOld
            => "This version of Windows cannot record VRChat's window, so Clips is using the older way.",
        OlderWayReason.NotAllowed
            => "Windows will not record VRChat's window on this PC, so Clips is using the older way.",
        OlderWayReason.CouldNotStart
            => "Windows would not start recording VRChat's window, so Clips is using the older way.",
        _ => "No picture of VRChat's window came, so Clips is using the older way.",
    };
}

/// <summary>What the recorder knows about itself when someone asks why nothing is being kept.</summary>
/// <param name="IsRecording">Whether the thread is up and frames are going into a file.</param>
/// <param name="AnyPictureTaken">Whether one picture of VRChat's window has been captured this run.</param>
/// <param name="HasProblem">Whether the recorder has a sentence about something that went wrong.</param>
/// <param name="WindowFound">Whether Windows has handed over VRChat's window.</param>
/// <param name="WindowMinimised">Whether VRChat's window was minimised the last time it was looked at.</param>
/// <param name="PictureSource">Where the pictures come from, or null before that is decided.</param>
public readonly record struct RecorderFacts(
    bool IsRecording,
    bool AnyPictureTaken,
    bool HasProblem,
    bool WindowFound,
    bool WindowMinimised,
    ClipPictureSource? PictureSource);

/// <summary>The words for why a clip cannot be sent or saved, said the same everywhere.</summary>
/// <remarks>
/// It reads nothing and sends nothing: it picks a sentence from what the recorder already knows.
/// The order matters. A recorder that has not taken a picture has not opened its encoder either, so
/// it is not "recording" yet, and a window that was minimised from the start must be reported as
/// minimised rather than as a recorder that is not running.
/// </remarks>
public static class ClipWhyNotRecording
{
    /// <summary>The sentence for a missing recorder, or one that has stopped.</summary>
    public const string NotRunning = "Clips is not running";

    /// <summary>The sentence for a window Windows has not handed over.</summary>
    public const string WindowNotFound = "VRChat's window was not found";

    /// <summary>The sentence for a minimised window.</summary>
    public const string Minimised = "VRChat is minimised";

    /// <summary>The sentence for the older way, before VRChat has been in front.</summary>
    public const string NotInFrontYet = "VRChat's window has not been in front yet, so nothing has been recorded";

    /// <summary>The sentence for the window capture, before the first picture.</summary>
    public const string NoPictureYet = "No picture of VRChat's window has arrived yet";

    /// <summary>The reason nothing can be sent, or null when a clip can be.</summary>
    /// <param name="recorder">What the recorder knows, or null when there is no recorder.</param>
    public static string? For(RecorderFacts? recorder)
    {
        if (recorder is not { } facts)
            return NotRunning;

        if (facts.IsRecording && facts.AnyPictureTaken)
            return null;

        if (!facts.IsRecording && facts.HasProblem)
            return NotRunning;

        if (!facts.WindowFound)
            return WindowNotFound;

        if (facts.WindowMinimised)
            return Minimised;

        if (!facts.IsRecording)
            return NotRunning;

        return facts.PictureSource is ClipPictureSource.DesktopCopy
            ? NotInFrontYet
            : NoPictureYet;
    }
}

/// <summary>The once-a-minute line in the client's own log about how recording is going.</summary>
/// <remarks>
/// A clip that turns out black looks exactly like one that turned out fine until somebody opens
/// it. This line says which way the pictures are coming, whether any arrived in the last minute and
/// where VRChat's window is, so the cause can be read off the log rather than guessed.
/// </remarks>
public static class ClipLogText
{
    /// <summary>What the recorder was doing over the last minute.</summary>
    /// <param name="Source">Where the pictures come from, or null before that is decided.</param>
    /// <param name="PicturesThisMinute">How many pictures arrived since the last line.</param>
    /// <param name="PicturesCopied">How many pictures have been copied in all.</param>
    /// <param name="FramesHeld">How many frames repeated the last picture.</param>
    /// <param name="FramesWritten">How many frames have gone into a file.</param>
    /// <param name="WindowFound">Whether VRChat's window is there.</param>
    /// <param name="InFront">Whether VRChat is the window in front.</param>
    /// <param name="Minimised">Whether VRChat's window is minimised.</param>
    /// <param name="Width">How wide VRChat's picture is.</param>
    /// <param name="Height">How tall VRChat's picture is.</param>
    /// <param name="Left">Where its picture starts from the left of the desktop.</param>
    /// <param name="Top">Where its picture starts from the top of the desktop.</param>
    public readonly record struct Minute(
        ClipPictureSource? Source,
        long PicturesThisMinute,
        long PicturesCopied,
        long FramesHeld,
        long FramesWritten,
        bool WindowFound,
        bool InFront,
        bool Minimised,
        int Width,
        int Height,
        int Left,
        int Top);

    /// <summary>The line for that minute.</summary>
    public static string For(Minute minute)
    {
        var source = minute.Source switch
        {
            ClipPictureSource.WindowCapture => "VRChat's window",
            ClipPictureSource.DesktopCopy => "the older way, a copy of the screen",
            _ => "not chosen yet",
        };

        var arriving = minute.PicturesThisMinute > 0
            ? $"pictures are arriving ({minute.PicturesThisMinute} in the last minute)"
            : "no pictures arrived in the last minute";

        return $"Keeping the last few minutes: source {source}, {arriving}. "
            + $"{minute.PicturesCopied} pictures copied, {minute.FramesHeld} held, "
            + $"{minute.FramesWritten} written. VRChat's window "
            + (minute.WindowFound ? "is there" : "is not there")
            + (minute.Minimised ? ", minimised" : minute.InFront ? ", in front" : ", not in front")
            + $", {minute.Width}×{minute.Height} at ({minute.Left}, {minute.Top})";
    }
}
