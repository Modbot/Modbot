using System.Runtime.Versioning;
using Modbot.Companion.Clips;
using Modbot.Companion.Listening;
using NAudio.Wave;

namespace Modbot.Companion.App;

/// <summary>
/// Writes out what was said in a clip that is already saved, as a text file beside it.
/// </summary>
/// <remarks>
/// <para><strong>What this reads.</strong> The one clip it is handed, which is a clip Modbot saved
/// into the clips folder on this PC, and its sound track only. Nothing else on the disk. It reads
/// no microphone and records no sound: this is the sound already in a saved clip, so it is not
/// one of the files the source guard holds to the sound-recording ban, and the speech engine is
/// still only ever reached through <c>DictationListening</c>.</para>
/// <para><strong>What is written.</strong> One small text file beside the clip, named after it
/// (<see cref="ClipTranscript.PathFor"/>), with what was said and where in the clip. Written to a
/// temporary name and moved into place, so a search of the folder never finds half of one. Nothing
/// is written when nothing was said, when the clip has no sound or when it cannot be read.</para>
/// <para><strong>What leaves the machine: nothing.</strong> The clip's sound is decoded in memory
/// by Windows, handed to the speech engine as numbers and dropped; the engine runs on this
/// processor. This file opens no socket and has no upload path to reach, and the text it writes
/// is a file on this PC like the clip itself. (What the host does with the text afterwards is in
/// <c>CompanionHost.ClipSpeech.cs</c>.) The speech model is the one Dictate downloaded; this
/// never fetches it.</para>
/// <para><strong>When.</strong> Only after a clip is saved, and not while the last few minutes are
/// being recorded (<see cref="ClipTranscriptQueue"/> decides when), on a thread of its own.</para>
/// </remarks>
internal static class ClipSpeech
{
    /// <summary>The rate the speech engine hears at, which is the rate the clip's sound is brought to.</summary>
    private const int SampleRate = 16_000;

    /// <summary>
    /// Writes out the speech in <paramref name="clipPath"/>. Returns the text's path, or null when
    /// nothing was written, with the reason in the log. Never throws.
    /// </summary>
    public static string? WriteOut(string clipPath, IPieceRecognizer recognizer, Action<string, Exception?> log)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clipPath);
        ArgumentNullException.ThrowIfNull(recognizer);
        ArgumentNullException.ThrowIfNull(log);

        if (!OperatingSystem.IsWindows())
        {
            log("Writing out a clip's speech only works on Windows.", null);
            return null;
        }

        try
        {
            if (!File.Exists(clipPath))
            {
                log("The clip is gone, so its speech is not written out.", null);
                return null;
            }

            var text = ClipTranscript.Build(Decode(clipPath), SampleRate, recognizer);
            if (text is null)
            {
                log("Nothing was said in the clip that could be written out.", null);
                return null;
            }

            var path = ClipTranscript.PathFor(clipPath);
            var partial = path + ".partial";

            File.WriteAllText(partial, text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(partial, path, overwrite: true);

            return path;
        }
        catch (Exception ex)
        {
            log("The speech in the clip could not be written out. The clip is not affected.", ex);
            return null;
        }
    }

    /// <summary>The clip's sound track as 16 kHz mono numbers, read by Windows and held in memory.</summary>
    [SupportedOSPlatform("windows")]
    private static float[] Decode(string clipPath)
    {
        using var reader = new MediaFoundationReader(
            clipPath, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true });

        var channels = reader.WaveFormat.Channels;
        var rate = reader.WaveFormat.SampleRate;
        var source = reader.ToSampleProvider();

        // Half a second at a time, a whole number of frames.
        var framesAtATime = Math.Max(1, rate / 2);
        var buffer = new float[framesAtATime * channels];
        var mono = new float[framesAtATime];

        var resampler = new Resampler(SampleRate);
        var heard = new List<float>();

        int read;
        while ((read = source.Read(buffer.AsSpan())) > 0)
        {
            var frames = read / channels;

            for (var frame = 0; frame < frames; frame++)
            {
                var total = 0f;
                for (var channel = 0; channel < channels; channel++)
                    total += buffer[(frame * channels) + channel];

                mono[frame] = total / channels;
            }

            resampler.Add(mono.AsSpan(0, frames), rate, heard);
        }

        return heard.ToArray();
    }
}
