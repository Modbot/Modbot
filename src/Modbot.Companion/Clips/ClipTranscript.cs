using Modbot.Companion.Dictation;

namespace Modbot.Companion.Clips;

/// <summary>Writes a stretch of sound out as text, one piece at a time. Dictate's speech engine is the one that does.</summary>
public interface IPieceRecognizer
{
    /// <summary>
    /// The text for each of these 16 kHz mono pieces, in the same order, with an empty string where
    /// nothing was said. Throws on a failure.
    /// </summary>
    IReadOnlyList<string> RecognizeAll(IReadOnlyList<float[]> pieces);
}

/// <summary>One stretch of a clip's sound: where it starts and how long it is, in samples.</summary>
public readonly record struct ClipPiece(int Start, int Length);

/// <summary>
/// The text of what was said in a saved clip: how the sound is cut into pieces the speech engine
/// can take, and how the words are laid out in the text beside the clip.
/// </summary>
/// <remarks>
/// <para><strong>What this reads and writes: nothing.</strong> It is given the clip's sound as
/// numbers already in memory and hands back text. It opens no file, no microphone and no
/// connection, and it has no path to any of them. What leaves the machine from here: nothing. The
/// caller (<c>ClipSpeech</c>, in the app) is the one that reads the clip and writes the text, and it
/// is described there.</para>
/// <para><strong>The text sits beside the clip and is named after it.</strong>
/// <c>The Black Cat_98874_2026-09-19 18-02-29.mp4</c> gets
/// <c>The Black Cat_98874_2026-09-19 18-02-29.txt</c>, so the two stay together when somebody moves
/// them, and a search of the folder for a word finds the text that has it. One line for each stretch
/// of speech, led by where in the clip it starts: <c>[1:25] he said he would ban everyone</c>.</para>
/// <para><strong>Why pieces.</strong> The speech engine takes about a minute at most, and a clip is
/// minutes long, so the sound is cut into pieces of at most <see cref="MostPieceSeconds"/>. A cut
/// is made at the quietest moment in the last few seconds of a piece, because a cut in the middle
/// of a word loses the word.</para>
/// <para><strong>Quiet pieces are not written out.</strong> The engine makes up words for silence,
/// so a piece whose loudest moment is below Dictate's own quiet line
/// (<see cref="DictationController.QuietBelow"/>) is never given to it.</para>
/// </remarks>
public static class ClipTranscript
{
    /// <summary>What the text beside a clip ends in.</summary>
    public const string Extension = ".txt";

    /// <summary>The longest one piece may be, in seconds. Half of what Dictate allows in one recording.</summary>
    public const int MostPieceSeconds = 30;

    /// <summary>How far back from the end of a piece a quiet moment to cut at is looked for, in seconds.</summary>
    private const int LookBackSeconds = 5;

    /// <summary>How long a stretch is when its loudness is compared, in milliseconds.</summary>
    private const int StretchMilliseconds = 100;

    /// <summary>Where the text for <paramref name="clipPath"/> goes: the same name, ending in <see cref="Extension"/>.</summary>
    public static string PathFor(string clipPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clipPath);

        return Path.ChangeExtension(clipPath, Extension);
    }

    /// <summary>
    /// Cuts <paramref name="samples"/> into pieces of at most <see cref="MostPieceSeconds"/>, each
    /// ending at the quietest moment in the last few seconds it could have run to.
    /// </summary>
    public static IReadOnlyList<ClipPiece> Pieces(float[] samples, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);

        var most = MostPieceSeconds * sampleRate;
        var lookBack = LookBackSeconds * sampleRate;
        var stretch = Math.Max(1, sampleRate * StretchMilliseconds / 1_000);

        var pieces = new List<ClipPiece>();
        var start = 0;

        while (start < samples.Length)
        {
            var end = start + most;

            if (end >= samples.Length)
            {
                pieces.Add(new ClipPiece(start, samples.Length - start));
                break;
            }

            var cut = QuietestPoint(samples, end - lookBack, end, stretch);
            pieces.Add(new ClipPiece(start, cut - start));
            start = cut;
        }

        return pieces;
    }

    /// <summary>
    /// The text for a clip's sound, ready to be written beside it, or null when nothing in it was
    /// said loudly enough to write out.
    /// </summary>
    /// <param name="samples">The clip's sound, 16 kHz mono.</param>
    /// <param name="sampleRate">The rate <paramref name="samples"/> is at.</param>
    /// <param name="recognizer">Writes the pieces out as text.</param>
    public static string? Build(float[] samples, int sampleRate, IPieceRecognizer recognizer)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(recognizer);

        var heard = new List<ClipPiece>();
        var sound = new List<float[]>();

        foreach (var piece in Pieces(samples, sampleRate))
        {
            if (piece.Length < DictationController.FewestSamples || Peak(samples, piece) < DictationController.QuietBelow)
                continue;

            heard.Add(piece);
            sound.Add(samples.AsSpan(piece.Start, piece.Length).ToArray());
        }

        if (heard.Count == 0)
            return null;

        var texts = recognizer.RecognizeAll(sound);
        var lines = new List<string>();

        for (var index = 0; index < heard.Count && index < texts.Count; index++)
        {
            var text = texts[index]?.Trim();
            if (string.IsNullOrEmpty(text))
                continue;

            lines.Add($"[{Moment(heard[index].Start, sampleRate)}] {text}");
        }

        return lines.Count == 0 ? null : string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    /// <summary>How far into the clip a sample is, as <c>1:25</c>.</summary>
    public static string Moment(int sample, int sampleRate)
    {
        var seconds = sample / sampleRate;

        return $"{seconds / 60}:{seconds % 60:00}";
    }

    private static float Peak(float[] samples, ClipPiece piece)
    {
        var peak = 0f;

        for (var at = piece.Start; at < piece.Start + piece.Length; at++)
            peak = Math.Max(peak, Math.Abs(samples[at]));

        return peak;
    }

    /// <summary>The middle of the quietest stretch that starts between <paramref name="from"/> and <paramref name="to"/>.</summary>
    private static int QuietestPoint(float[] samples, int from, int to, int stretch)
    {
        var quietestAt = to;
        var quietest = double.MaxValue;

        for (var at = from; at + stretch <= to; at += stretch)
        {
            double energy = 0;
            for (var sample = at; sample < at + stretch; sample++)
                energy += samples[sample] * (double)samples[sample];

            if (energy < quietest)
            {
                quietest = energy;
                quietestAt = at + (stretch / 2);
            }
        }

        return quietestAt;
    }
}
