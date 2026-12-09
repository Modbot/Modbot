using Modbot.Companion.Dictation;

namespace Modbot.Companion.Clips;

/// <summary>Hands over the sound of a saved clip as 16 kHz mono numbers, in memory.</summary>
public interface IClipSoundReader
{
    /// <summary>The clip's sound, or null when the clip has none. Throws on a failure.</summary>
    float[]? Read(string clipPath, CancellationToken ct);
}

/// <summary>Writes pieces of sound out as text, with the speech engine loaded once for all of them.</summary>
public interface IClipRecognizer : IDisposable
{
    /// <summary>The text of each piece, in the same order; an empty string where nothing was said. Throws on a failure.</summary>
    IReadOnlyList<string> RecognizeEach(IReadOnlyList<float[]> pieces);
}

/// <summary>What <see cref="ClipTextWriter.Write"/> ended up doing.</summary>
public enum ClipTextOutcome
{
    /// <summary>The speech model is not on this PC, so nothing was done. It is never fetched from here.</summary>
    ModelMissing,

    /// <summary>The clip has no sound.</summary>
    NoSound,

    /// <summary>There was sound but nobody could be heard in it, so no text file was written.</summary>
    NoSpeech,

    /// <summary>The text file was written beside the clip.</summary>
    Written,

    /// <summary>Something went wrong; the clip is untouched and no text file was left behind.</summary>
    Failed,
}

/// <summary>
/// After a clip is saved, writes the speech in its sound out as a plain text file beside it.
/// </summary>
/// <remarks>
/// <para><strong>What this reads and writes.</strong> It reads the one clip it is handed, through
/// <see cref="IClipSoundReader"/>, and writes one text file next to it with the same name and a
/// <c>.txt</c> ending: a line for each stretch of speech, with the minute and second it starts at.
/// It reads nothing else on the disk and writes nothing anywhere else. The speech model is the one
/// Dictate already downloaded; if it is not on this PC nothing is done, and nothing is fetched.</para>
/// <para><strong>What leaves the machine: nothing.</strong> The sound is turned into text on this PC
/// by the same speech engine Dictate uses. No sound, no text and no file name is sent anywhere by
/// this file; it has no way to reach the network. The text stays in the file beside the clip.</para>
/// <para><strong>Never while recording.</strong> This runs only after the clip file exists and is
/// finished, and the caller runs it on its own background task, away from the recorder.</para>
/// <para><strong>Pieces.</strong> The speech engine takes short pieces, so the sound is cut into
/// pieces of at most <see cref="PieceSeconds"/>, each cut made at the quietest moment near the end
/// of its piece so a word is not split. A piece nobody could be heard in is skipped, because the
/// engine invents words for silence if asked.</para>
/// </remarks>
public sealed class ClipTextWriter
{
    /// <summary>The rate the sound is handed over at and the engine hears at.</summary>
    public const int Rate = 16_000;

    /// <summary>The longest one piece is, in seconds.</summary>
    public const int PieceSeconds = 30;

    /// <summary>How far back from a piece's end the quietest moment is looked for, in seconds.</summary>
    public const int LookBackSeconds = 5;

    /// <summary>A tenth of a second: the stretch whose loudness is compared when choosing where to cut.</summary>
    public const int BlockSamples = Rate / 10;

    private readonly Func<bool> _modelPresent;
    private readonly IClipSoundReader _reader;
    private readonly Func<IClipRecognizer> _openRecognizer;
    private readonly Action<string, Exception?> _log;

    /// <param name="modelPresent">Whether the speech model is on this PC. Asked first, every time.</param>
    /// <param name="reader">Reads a clip's sound.</param>
    /// <param name="openRecognizer">Loads the speech engine. Only called when there is speech to write out; the result is disposed.</param>
    /// <param name="log">One-line notes.</param>
    public ClipTextWriter(
        Func<bool> modelPresent,
        IClipSoundReader reader,
        Func<IClipRecognizer> openRecognizer,
        Action<string, Exception?> log)
    {
        _modelPresent = modelPresent ?? throw new ArgumentNullException(nameof(modelPresent));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _openRecognizer = openRecognizer ?? throw new ArgumentNullException(nameof(openRecognizer));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>
    /// Writes the speech in <paramref name="clipPath"/> out as text beside it. Never throws except
    /// for a cancel: a failure comes back as <see cref="ClipTextOutcome.Failed"/>.
    /// </summary>
    public ClipTextOutcome Write(string clipPath, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clipPath);

        try
        {
            if (!_modelPresent())
                return ClipTextOutcome.ModelMissing;

            var sound = _reader.Read(clipPath, ct);
            if (sound is null || sound.Length < DictationController.FewestSamples)
                return ClipTextOutcome.NoSound;

            var starts = new List<int>();
            var pieces = new List<float[]>();

            foreach (var (start, count) in Split(sound))
            {
                var piece = sound.AsSpan(start, count).ToArray();
                if (count < DictationController.FewestSamples || DictationController.IsQuiet(piece))
                    continue;

                starts.Add(start);
                pieces.Add(DictationController.Loudened(piece, out _));
            }

            if (pieces.Count == 0)
                return ClipTextOutcome.NoSpeech;

            IReadOnlyList<string> texts;
            using (var recognizer = _openRecognizer())
                texts = recognizer.RecognizeEach(pieces);

            var lines = new List<string>();
            for (var i = 0; i < pieces.Count && i < texts.Count; i++)
            {
                var text = texts[i].Trim();
                if (text.Length > 0)
                    lines.Add($"{Stamp(starts[i])} {text}");
            }

            if (lines.Count == 0)
                return ClipTextOutcome.NoSpeech;

            // The clip may have been deleted to make room while the words were being written out.
            if (!File.Exists(clipPath))
                return ClipTextOutcome.Failed;

            File.WriteAllLines(ClipLibrary.TextPathFor(clipPath), lines);
            return ClipTextOutcome.Written;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log("could not write a saved clip's speech out as text; the clip is untouched", ex);
            return ClipTextOutcome.Failed;
        }
    }

    /// <summary>
    /// Cuts <paramref name="length"/> samples into pieces of at most <see cref="PieceSeconds"/>,
    /// each cut at the quietest tenth of a second in the last <see cref="LookBackSeconds"/> of its
    /// piece. The pieces cover every sample, in order, once.
    /// </summary>
    public static IReadOnlyList<(int Start, int Count)> Split(float[] sound)
    {
        ArgumentNullException.ThrowIfNull(sound);

        const int most = PieceSeconds * Rate;
        const int lookBack = LookBackSeconds * Rate;

        var pieces = new List<(int, int)>();
        var start = 0;

        while (start < sound.Length)
        {
            if (sound.Length - start <= most)
            {
                pieces.Add((start, sound.Length - start));
                break;
            }

            var end = start + most;
            var cut = end;
            var quietest = double.MaxValue;

            for (var at = end - lookBack; at + BlockSamples <= end; at += BlockSamples)
            {
                var energy = 0.0;
                for (var i = at; i < at + BlockSamples; i++)
                    energy += (double)sound[i] * sound[i];

                if (energy <= quietest)
                {
                    quietest = energy;
                    cut = at + (BlockSamples / 2);
                }
            }

            pieces.Add((start, cut - start));
            start = cut;
        }

        return pieces;
    }

    /// <summary>Minutes and seconds into the clip: <c>1:05</c>.</summary>
    private static string Stamp(int sample)
    {
        var seconds = sample / Rate;
        return $"{seconds / 60}:{seconds % 60:00}";
    }
}
