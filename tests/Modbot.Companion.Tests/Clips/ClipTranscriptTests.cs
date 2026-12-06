using Modbot.Companion.Clips;

namespace Modbot.Companion.Tests.Clips;

/// <summary>
/// The text written out beside a saved clip: where it goes, how the sound is cut into pieces, and
/// how the words are laid out. The speech engine is a fake here; nothing is read, written or sent.
/// </summary>
public class ClipTranscriptTests
{
    private const int Rate = 16_000;

    [Fact]
    public void TheTextSitsBesideTheClipWithTheSameNameEndingInTxt()
    {
        var clip = Path.Combine("clips", "The Black Cat_98874_2026-09-19 18-02-29.mp4");

        Assert.Equal(Path.Combine("clips", "The Black Cat_98874_2026-09-19 18-02-29.txt"), ClipTranscript.PathFor(clip));
    }

    [Fact]
    public void PiecesAreAtMostThirtySecondsAndJoinWithNoGap()
    {
        // 95 seconds with a quiet moment inside the last five seconds of each stretch, so the cuts
        // fall in different places than the 30-second marks.
        var samples = Sound((0, 27, 0.5f), (27, 27.3, 0f), (27.3, 55, 0.5f), (55, 57.2, 0f), (57.2, 95, 0.5f));

        var pieces = ClipTranscript.Pieces(samples, Rate);

        Assert.True(pieces.Count >= 4);
        Assert.Equal(0, pieces[0].Start);
        Assert.All(pieces, piece => Assert.InRange(piece.Length, 1, ClipTranscript.MostPieceSeconds * Rate));

        for (var index = 1; index < pieces.Count; index++)
            Assert.Equal(pieces[index - 1].Start + pieces[index - 1].Length, pieces[index].Start);

        Assert.Equal(samples.Length, pieces[^1].Start + pieces[^1].Length);
    }

    [Fact]
    public void ACutIsMadeInAQuietSpotRatherThanInTheMiddleOfSpeech()
    {
        var samples = Sound((0, 27, 0.5f), (27, 27.5, 0f), (27.5, 50, 0.5f));

        var pieces = ClipTranscript.Pieces(samples, Rate);

        var cut = pieces[0].Length;
        Assert.InRange(cut, 27 * Rate, (int)(27.5 * Rate));
    }

    [Fact]
    public void ASoundShorterThanOnePieceIsOnePiece()
    {
        var samples = Sound((0, 12, 0.5f));

        var pieces = ClipTranscript.Pieces(samples, Rate);

        Assert.Single(pieces);
        Assert.Equal(new ClipPiece(0, samples.Length), pieces[0]);
    }

    [Fact]
    public void QuietPiecesAreNeverGivenToTheSpeechEngine()
    {
        var samples = Sound((0, 20, 0.5f), (20, 70, 0f));
        var recognizer = new FakeRecognizer(count => Enumerable.Repeat("hello", count).ToList());

        var text = ClipTranscript.Build(samples, Rate, recognizer);

        Assert.Single(recognizer.Given);
        Assert.Equal("[0:00] hello" + Environment.NewLine, text);
    }

    [Fact]
    public void EachStretchOfSpeechIsALineLedByWhereItStarts()
    {
        var samples = Sound((0, 20, 0.5f), (20, 35, 0f), (35, 40, 0.5f));
        var said = new Queue<string>(["he said he would ban everyone", "  and left  "]);
        var recognizer = new FakeRecognizer(count => Enumerable.Range(0, count).Select(_ => said.Dequeue()).ToList());

        var text = ClipTranscript.Build(samples, Rate, recognizer);

        Assert.Equal(
            "[0:00] he said he would ban everyone" + Environment.NewLine + "[0:25] and left" + Environment.NewLine,
            text);
    }

    [Fact]
    public void ThereIsNoTextWhenNothingLoudWasSaid()
    {
        var recognizer = new FakeRecognizer(count => Enumerable.Repeat("hello", count).ToList());

        var text = ClipTranscript.Build(new float[Rate * 40], Rate, recognizer);

        Assert.Null(text);
        Assert.Empty(recognizer.Given);
    }

    [Fact]
    public void ThereIsNoTextWhenTheSpeechEngineHearsNoWords()
    {
        var samples = Sound((0, 20, 0.5f));
        var recognizer = new FakeRecognizer(count => Enumerable.Repeat("   ", count).ToList());

        Assert.Null(ClipTranscript.Build(samples, Rate, recognizer));
        Assert.Single(recognizer.Given);
    }

    [Fact]
    public void ASpeechEngineFailureIsNotHiddenSoNoHalfWrittenTextIsLeft()
    {
        var samples = Sound((0, 20, 0.5f));
        var recognizer = new FakeRecognizer(_ => throw new InvalidOperationException("the engine failed"));

        Assert.Throws<InvalidOperationException>(() => ClipTranscript.Build(samples, Rate, recognizer));
    }

    [Fact]
    public void AMomentIsMinutesAndSeconds()
    {
        Assert.Equal("0:00", ClipTranscript.Moment(0, Rate));
        Assert.Equal("1:25", ClipTranscript.Moment(85 * Rate, Rate));
        Assert.Equal("12:05", ClipTranscript.Moment((12 * 60 + 5) * Rate, Rate));
    }

    /// <summary>A sound built from stretches of one level, each given as start second, end second and level.</summary>
    private static float[] Sound(params (double From, double To, float Level)[] stretches)
    {
        var samples = new float[(int)(stretches[^1].To * Rate)];

        foreach (var (from, to, level) in stretches)
            Array.Fill(samples, level, (int)(from * Rate), (int)(to * Rate) - (int)(from * Rate));

        return samples;
    }

    private sealed class FakeRecognizer(Func<int, IReadOnlyList<string>> texts) : IPieceRecognizer
    {
        public List<float[]> Given { get; } = [];

        public IReadOnlyList<string> RecognizeAll(IReadOnlyList<float[]> pieces)
        {
            Given.AddRange(pieces);
            return texts(pieces.Count);
        }
    }
}
