using System.Globalization;
using System.Text;
using Modbot.Companion.Dictation;

namespace Modbot.Companion.Clips;

/// <summary>Reads the sound out of a saved clip, as plain numbers the speech model can listen to.</summary>
public interface IClipSound
{
    /// <summary>
    /// The clip's sound as 16 kHz mono numbers, a block at a time, from the start to the end. Nothing
    /// when the clip has no sound. Throws when the file cannot be read.
    /// </summary>
    IEnumerable<float[]> Read(string clipPath, int sampleRate, CancellationToken ct);
}

/// <summary>The speech model, loaded once for a whole clip and let go of afterwards.</summary>
public interface IClipEngine : IDisposable
{
    /// <summary>The text for these samples, or an empty string when nothing was said. Throws on a failure.</summary>
    string Recognize(float[] samples);
}

/// <summary>Where a clip's engine comes from. Opening one loads the speech model, so it is asked for only when there is sound worth listening to.</summary>
public interface IClipRecognizer
{
    IClipEngine Open();
}

/// <summary>How writing out a clip's speech ended.</summary>
public enum ClipSpeechOutcome
{
    /// <summary>The words are in the text file beside the clip.</summary>
    Written,

    /// <summary>The clip has no sound, or nothing in it was loud enough or clear enough to be speech. No file was made.</summary>
    NothingSaid,

    /// <summary>The speech model is not on this PC. It is never downloaded for this; nothing was done.</summary>
    ModelMissing,

    /// <summary>The clip is gone from the folder.</summary>
    ClipMissing,

    /// <summary>The sound could not be read, or the engine failed. No file was made.</summary>
    Failed,
}

/// <param name="Outcome">How it ended.</param>
/// <param name="Path">The text file, when <see cref="ClipSpeechOutcome.Written"/>.</param>
public readonly record struct ClipSpeechResult(ClipSpeechOutcome Outcome, string? Path);

/// <summary>
/// After a clip is saved, writes out what was said in its sound as text, on this PC, in a file
/// beside the clip.
/// </summary>
/// <remarks>
/// <para><strong>Where the sound comes from.</strong> The clip that was just saved, read from the
/// disk, never the live sound of the game or the microphone. Nothing here runs while the recorder
/// is writing a clip, and it is never waited on: whoever saved the clip, or sends one, carries on
/// without it.</para>
/// <para><strong>What listens.</strong> The same speech model Dictate uses (<see cref="DictationModel"/>),
/// on this PC's processor. It is used only when it is already on the disk. This class never
/// downloads it: the download is Dictate's, behind its own tap. Without the model nothing happens
/// and nothing is said about it.</para>
/// <para><strong>What leaves the machine.</strong> Nothing. The sound goes from the file to the
/// engine in memory in short pieces and is dropped; the only thing written is the text.</para>
/// <para><strong>What is written.</strong> One file beside the clip, <see cref="TextPathFor"/>, a line
/// for each stretch of speech: where in the clip it starts, then the words. A clip with no speech
/// gets no file. The file goes when its clip does (<see cref="ClipLibrary.MakeRoom"/>).</para>
/// <para><strong>Gentle on the game.</strong> One clip at a time, on a thread of its own at a
/// lower priority than VRChat's.</para>
/// </remarks>
public sealed class ClipSpeech
{
    /// <summary>The ending of the text file: the clip's own name, then this.</summary>
    public const string TextEnding = ".speech.txt";

    private readonly IClipSound _sound;
    private readonly IClipRecognizer _recognizer;
    private readonly Func<bool> _modelPresent;
    private readonly Action<string, Exception?> _log;
    private readonly int _sampleRate;
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <param name="sound">Reads a clip's sound.</param>
    /// <param name="recognizer">The speech engine.</param>
    /// <param name="modelPresent">Whether the speech model is on the disk now.</param>
    /// <param name="log">One-line notes: what was written, or a failure.</param>
    /// <param name="sampleRate">The rate the model hears at.</param>
    public ClipSpeech(
        IClipSound sound,
        IClipRecognizer recognizer,
        Func<bool> modelPresent,
        Action<string, Exception?> log,
        int sampleRate = 16_000)
    {
        ArgumentNullException.ThrowIfNull(sound);
        ArgumentNullException.ThrowIfNull(recognizer);
        ArgumentNullException.ThrowIfNull(modelPresent);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);

        _sound = sound;
        _recognizer = recognizer;
        _modelPresent = modelPresent;
        _log = log;
        _sampleRate = sampleRate;
    }

    /// <summary>Where the words of the clip at <paramref name="clipPath"/> are written: the clip's name with <see cref="TextEnding"/> in place of its ending.</summary>
    public static string TextPathFor(string clipPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clipPath);
        return Path.ChangeExtension(clipPath, null) + TextEnding;
    }

    /// <summary>
    /// Writes out the speech in a clip that has just been saved. Never throws for a clip it cannot
    /// read: that is <see cref="ClipSpeechOutcome.Failed"/>. Only a cancel throws.
    /// </summary>
    public async Task<ClipSpeechResult> WriteAsync(string clipPath, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clipPath);

        // Quietly: no model, no work, no word about it.
        if (!_modelPresent())
            return new ClipSpeechResult(ClipSpeechOutcome.ModelMissing, null);

        await _one.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            return await Task.Factory
                .StartNew(() => Write(clipPath, ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                .ConfigureAwait(false);
        }
        finally
        {
            _one.Release();
        }
    }

    private ClipSpeechResult Write(string clipPath, CancellationToken ct)
    {
        // This thread is the one made for the job, so lowering it touches nothing else.
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;

        if (!File.Exists(clipPath))
            return new ClipSpeechResult(ClipSpeechOutcome.ClipMissing, null);

        if (!_modelPresent())
            return new ClipSpeechResult(ClipSpeechOutcome.ModelMissing, null);

        var target = TextPathFor(clipPath);
        var temporary = target + ".tmp";
        IClipEngine? engine = null;

        try
        {
            var lines = new List<string>();
            long start = 0;

            foreach (var piece in ClipSpeechPieces.Cut(_sound.Read(clipPath, _sampleRate, ct), _sampleRate))
            {
                ct.ThrowIfCancellationRequested();

                var at = start;
                start += piece.Length;

                if (DictationController.IsQuiet(piece))
                    continue;

                engine ??= _recognizer.Open();

                var text = engine.Recognize(DictationController.Loudened(piece, out _)).Trim();
                if (text.Length > 0)
                    lines.Add(Line(TimeSpan.FromSeconds(at / (double)_sampleRate), text));
            }

            if (lines.Count == 0)
            {
                _log("no speech in a saved clip, so no text was written", null);
                return new ClipSpeechResult(ClipSpeechOutcome.NothingSaid, null);
            }

            File.WriteAllLines(temporary, lines, new UTF8Encoding(false));
            File.Move(temporary, target, overwrite: true);

            _log($"wrote {lines.Count} line(s) of speech from a saved clip", null);
            return new ClipSpeechResult(ClipSpeechOutcome.Written, target);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log("the speech in a saved clip could not be written out; the clip is not affected", ex);
            return new ClipSpeechResult(ClipSpeechOutcome.Failed, null);
        }
        finally
        {
            engine?.Dispose();
            DeleteQuietly(temporary);
        }
    }

    /// <summary>One line of the text file: where the stretch starts, a tab, the words.</summary>
    public static string Line(TimeSpan at, string text)
    {
        var whole = TimeSpan.FromSeconds(Math.Floor(at.TotalSeconds));
        var time = whole.TotalHours >= 1
            ? whole.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : whole.ToString(@"m\:ss", CultureInfo.InvariantCulture);

        return time + "\t" + text;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover half-written file is only ever overwritten by the next one.
        }
    }
}

/// <summary>
/// Cuts a clip's sound into pieces short enough for the speech model, at the quietest moment near
/// the end of each piece so a word is not split down the middle.
/// </summary>
public static class ClipSpeechPieces
{
    /// <summary>The longest a piece may be, in seconds.</summary>
    public const int LongestSeconds = 30;

    /// <summary>How far back from the longest point the quietest moment is looked for, in seconds.</summary>
    public const int LookBackSeconds = 3;

    /// <summary>The length of one moment weighed for loudness: a twentieth of a second.</summary>
    private const int MomentsPerSecond = 20;

    /// <summary>The blocks joined and cut into pieces of at most <see cref="LongestSeconds"/>, in order, every sample kept once.</summary>
    public static IEnumerable<float[]> Cut(IEnumerable<float[]> blocks, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);

        var longest = LongestSeconds * sampleRate;
        var held = new List<float>();

        foreach (var block in blocks)
        {
            held.AddRange(block);

            while (held.Count >= longest)
            {
                var at = QuietestPoint(held, longest, sampleRate);
                yield return held.GetRange(0, at).ToArray();
                held.RemoveRange(0, at);
            }
        }

        if (held.Count > 0)
            yield return held.ToArray();
    }

    /// <summary>The middle of the quietest moment among the last <see cref="LookBackSeconds"/> before <paramref name="longest"/>.</summary>
    private static int QuietestPoint(List<float> samples, int longest, int sampleRate)
    {
        var moment = Math.Max(1, sampleRate / MomentsPerSecond);
        var from = Math.Max(0, longest - (LookBackSeconds * sampleRate));
        var quietest = double.MaxValue;
        var point = longest;

        for (var at = from; at + moment <= longest; at += moment)
        {
            var total = 0.0;

            for (var i = at; i < at + moment; i++)
                total += Math.Abs(samples[i]);

            if (total < quietest)
            {
                quietest = total;
                point = at + (moment / 2);
            }
        }

        return Math.Clamp(point, 1, longest);
    }
}
