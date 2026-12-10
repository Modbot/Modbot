using System.Collections.Concurrent;
using Avalonia.Threading;
using Modbot.Companion.Clips;
using Modbot.Companion.Dictation;
using Modbot.Companion.Ingest;
using Serilog;

namespace Modbot.Companion.App;

/// <summary>
/// Hands each clip the moderator saved to <see cref="ClipSpeech"/>, once the clip is on the disk
/// and the recorder is not keeping the last few minutes.
/// </summary>
/// <remarks>
/// <para>Nothing goes to an outside service. The speech model is the one Dictate downloaded
/// (<see cref="DictationModel"/>), and it is never fetched from here: a PC that has not got it
/// writes no text, and says so in the log. The sound is read from the clip on this PC, written out
/// by the speech engine on this processor, and the text goes into a file beside the clip. Only when
/// the moderator ticked <strong>Tell the group's Modbot when I save a clip</strong> is the text
/// also sent, to the group's own server (<see cref="TellServerClipTextAsync"/>).</para>
/// <para>Only the clips saved by Save a clip, from the Settings page, the overlay or the voice
/// command, which all end in <c>SaveClip</c>. A clip the group's Modbot asked for, for one action,
/// is a copy made to be sent and is not written out.</para>
/// </remarks>
internal sealed partial class CompanionHost
{
    private readonly ClipTranscriptQueue _clipTranscripts = new();

    /// <summary>Where the clip waiting for an answer is being saved, so its name can be made into a path.</summary>
    private string? _clipFolderAsked;

    /// <summary>What was told about each saved clip (when the moderator asked for that), by the clip's path, until its text is sent or dropped.</summary>
    private readonly ConcurrentDictionary<string, ClipReport> _clipReports = new(StringComparer.OrdinalIgnoreCase);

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
            _clipReports.TryRemove(clip, out _);
            _clipTranscripts.Finish();
            return;
        }

        var recognizer = SpeechListening();

        _ = CrashGuard.RunAsync("writing out a clip's speech", () => Task.Run(async () =>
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
                {
                    Log.Information("Clips: wrote out what was said in {Clip}", name);
                    await TellServerClipTextAsync(clip, written, name);
                }
            }
            finally
            {
                _clipReports.TryRemove(clip, out _);
                _clipTranscripts.Finish();
            }
        }));
    }

    /// <summary>
    /// Sends the text written beside a saved clip to the group's paired server, for the case file
    /// the clip may later be attached to.
    /// </summary>
    /// <remarks>
    /// <para><strong>Only with the box ticked</strong> (<strong>Tell the group's Modbot when I save a
    /// clip</strong>): a clip only has a fingerprint to send under when <c>TellServerAboutClipAsync</c>
    /// worked one out, and that runs only then. And only to the paired server whose group owns the
    /// instance, and not while reporting to it is paused or stopped
    /// (<see cref="ServerConnection.MayTellAboutClip"/>).</para>
    /// <para><strong>What is sent:</strong> the clip's fingerprint, the world and instance, and the
    /// words. <strong>What is not:</strong> the clip, any frame or sound of it, its file name and
    /// where it is on the disk. The words were written out on this PC; nothing was handed to an
    /// outside service to get them, and they go to the group's own server and nowhere else. This is
    /// the one upload of its own that clips design spec §6 allows. A failure is logged and not tried
    /// again; the text file beside the clip stays.</para>
    /// </remarks>
    private async Task TellServerClipTextAsync(string clipPath, string textPath, string name)
    {
        if (!_clipReports.TryGetValue(clipPath, out var report))
            return;

        var text = await File.ReadAllTextAsync(textPath);

        var pairings = await Dispatcher.UIThread.InvokeAsync(
            () => (_engine?.Connections ?? []).Where(c => c.MayTellAboutClip(report)).Select(c => c.Pairing).ToList());

        var client = new HttpClipTextClient(_http!);

        foreach (var pairing in pairings)
        {
            var result = await client.SendAsync(pairing, report, text, CancellationToken.None);
            Log.Information("Clips: sending the text of {Clip} to the group's server: {Result}", name, result);
        }
    }
}
