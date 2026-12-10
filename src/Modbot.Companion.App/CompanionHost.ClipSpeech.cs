using Modbot.Companion.Clips;
using Modbot.Companion.Dictation;
using Serilog;

namespace Modbot.Companion.App;

/// <summary>
/// Owns writing out the speech of a saved clip as text, on this PC.
/// </summary>
/// <remarks>
/// <para>What this reads: the clip that was just saved, from the clips folder on the disk, through
/// <see cref="ClipSpeech"/>. It reads the Dictate speech model only when it is already on the disk,
/// and never downloads it. Nothing here runs while a clip is being recorded or saved; it starts after
/// the clip is on the disk and is never waited on.</para>
/// <para>What leaves the machine: nothing. The sound is read from the file and dropped, and the only
/// thing written is a text file beside the clip.</para>
/// </remarks>
internal sealed partial class CompanionHost
{
    private ClipSpeech? _clipSpeech;

    /// <summary>
    /// Starts writing out the speech of the clip named <paramref name="clipName"/> in
    /// <paramref name="clipsFolder"/>. Returns at once; the work is on a thread of its own.
    /// </summary>
    private void WriteOutClipSpeech(string clipsFolder, string clipName)
    {
        var model = DictationModel.Default;

        // Quietly: without the Dictate model on the disk there is nothing to listen with.
        if (!model.IsPresent(DictationModel.DictationFolder(_directory)))
            return;

        var speech = _clipSpeech ??= new ClipSpeech(
            new WindowsClipSound(),
            SpeechListening(),
            () => model.IsPresent(DictationModel.DictationFolder(_directory)),
            LogClipSpeech);

        var clipPath = Path.Combine(clipsFolder, clipName);

        _ = CrashGuard.RunAsync("writing out the speech of a clip", () => speech.WriteAsync(clipPath, _clipTestStop.Token));
    }

    private static void LogClipSpeech(string line, Exception? ex)
    {
        if (ex is null)
            Log.Information("Clip speech: {Line}", line);
        else
            Log.Warning(ex, "Clip speech: {Line}", line);
    }
}
