using Modbot.Companion.Clips;
using Modbot.Companion.Dictation;
using Serilog;

namespace Modbot.Companion.App;

/// <summary>
/// Hands each clip the moderator saved to <see cref="ClipSpeech"/>, once the clip is on the disk
/// and the recorder is not keeping the last few minutes.
/// </summary>
/// <remarks>
/// <para>What leaves the machine: nothing. The speech model is the one Dictate downloaded
/// (<see cref="DictationModel"/>), and it is never fetched from here: a PC that has not got it
/// writes no text, and says so in the log. The sound is read from the clip on this PC, written out
/// by the speech engine on this processor, and the text goes into a file beside the clip.</para>
/// <para>Only the clips saved by Save a clip, from the Settings page, the overlay or the voice
/// command, which all end in <c>SaveClip</c>. A clip the group's Modbot asked for, for one action,
/// is a copy made to be sent and is not written out.</para>
/// </remarks>
internal sealed partial class CompanionHost
{
    private readonly ClipTranscriptQueue _clipTranscripts = new();

    /// <summary>Where the clip waiting for an answer is being saved, so its name can be made into a path.</summary>
    private string? _clipFolderAsked;

    /// <summary>
    /// Takes the next saved clip whose speech is waiting to be written out, when it may be, and
    /// writes it out on a thread of its own. Run on every render; it does nothing at all while the
    /// recorder is up, while another clip is being written out or while none is waiting.
    /// </summary>
    private void WriteOutClipSpeech(ClipRecordingState recorder)
    {
        if (_clipTranscripts.TakeNext(recorder) is not { } clip)
            return;

        var name = Path.GetFileName(clip);

        if (!DictationModel.Default.IsPresent(DictationModel.DictationFolder(_directory)))
        {
            Log.Information("Clips: there is no speech model on this PC, so {Clip} has no text", name);
            _clipTranscripts.Finish();
            return;
        }

        var recognizer = SpeechListening();

        _ = CrashGuard.RunAsync("writing out a clip's speech", () => Task.Run(() =>
        {
            try
            {
                var written = ClipSpeech.WriteOut(
                    clip,
                    recognizer,
                    (line, ex) =>
                    {
                        if (ex is null)
                            Log.Information("Clips: {Line} ({Clip})", line, name);
                        else
                            Log.Warning(ex, "Clips: {Line} ({Clip})", line, name);
                    });

                if (written is not null)
                    Log.Information("Clips: wrote out what was said in {Clip}", name);
            }
            finally
            {
                _clipTranscripts.Finish();
            }
        }));
    }
}
