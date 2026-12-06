using Modbot.Companion.Clips;

namespace Modbot.Companion.App;

/// <summary>
/// Hands the part that answers clip requests the recorder as it is now. The recorder comes and goes
/// as Clips is switched on and off, so this asks for it each time instead of holding one.
/// </summary>
/// <remarks>
/// It does nothing the recorder does not already do for the moderator's own clips: it lists the
/// recordings being written and asks for one to be closed and moved. It touches no screen and no
/// window.
/// </remarks>
internal sealed class RecorderClipSource(Func<ScreenRecording?> recorder) : IClipSource
{
    public bool IsRecording => recorder() is { IsRecording: true, AnyPictureTaken: true };

    public string? WhyNotRecording => recorder() switch
    {
        null => "Clips is not running",
        { IsRecording: true, AnyPictureTaken: true } => null,
        { IsRecording: false, LastProblem: not null } => "Clips is not running",
        { WindowFound: false } => "VRChat's window was not found",
        { IsRecording: false } => "Clips is not running",
        { WindowMinimised: true } => "VRChat is minimised",
        _ => "VRChat's window has not been in front yet, so nothing has been recorded",
    };

    public long BitsPerSecond => ScreenRecording.BitsPerSecond;

    public IReadOnlyList<RecordingSpan> Spans() => recorder()?.Spans() ?? [];

    public Task<SavedRecording?> CopyAsync(string rollingPath, string destination, CancellationToken ct) =>
        recorder() is { } current
            ? current.CopyAsync(rollingPath, destination, ct)
            : Task.FromResult<SavedRecording?>(null);
}
