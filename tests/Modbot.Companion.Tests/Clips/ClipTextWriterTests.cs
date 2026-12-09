using Modbot.Companion.Clips;

namespace Modbot.Companion.Tests.Clips;

/// <summary>
/// After a clip is saved, the speech in it is written out as text on this PC, beside the clip, and
/// nothing is sent anywhere.
/// </summary>
public class ClipTextWriterTests
{
    private const int Rate = ClipTextWriter.Rate;

    [Fact]
    public void NothingIsDoneWhenTheSpeechModelIsNotOnThisPc()
    {
        // The model is Dictate's, fetched only when somebody taps Dictate. A clip being saved never
        // starts a download, and never even reads the clip's sound when there is nothing to write it with.
        var clip = SavedClip();
        var reader = new FakeReader(Speech(10));
        var recognizer = new FakeRecognizer("hello");

        var outcome = Writer(modelPresent: false, reader, recognizer).Write(clip, TestContext.Current.CancellationToken);

        Assert.Equal(ClipTextOutcome.ModelMissing, outcome);
        Assert.Equal(0, reader.Reads);
        Assert.Equal(0, recognizer.Opened);
        Assert.False(File.Exists(ClipLibrary.TextPathFor(clip)));
    }

    [Fact]
    public void TheSpeechIsWrittenOutAsTextBesideTheClip()
    {
        var clip = SavedClip();
        var reader = new FakeReader(Speech(10));
        var recognizer = new FakeRecognizer("  they said a bad word  ");

        var outcome = Writer(modelPresent: true, reader, recognizer).Write(clip, TestContext.Current.CancellationToken);

        Assert.Equal(ClipTextOutcome.Written, outcome);
        Assert.Equal(clip[..^ClipLibrary.ClipExtension.Length] + ".txt", ClipLibrary.TextPathFor(clip));
        Assert.Equal(["0:00 they said a bad word"], File.ReadAllLines(ClipLibrary.TextPathFor(clip)));

        // The speech engine was loaded once and let go of.
        Assert.Equal(1, recognizer.Opened);
        Assert.Equal(1, recognizer.Disposed);
    }

    [Fact]
    public void NothingIsSentAnywhereAndNothingButTheTextFileIsAdded()
    {
        // The writer is handed a reader and a recognizer and nothing that reaches a network. What it
        // leaves behind is the clip as it was and one text file.
        var clip = SavedClip();
        var before = File.ReadAllBytes(clip);

        var writer = Writer(modelPresent: true, new FakeReader(Speech(5)), new FakeRecognizer("hello"));
        writer.Write(clip, TestContext.Current.CancellationToken);

        var names = Directory.GetFiles(Path.GetDirectoryName(clip)!).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal([Path.GetFileName(clip), Path.GetFileName(ClipLibrary.TextPathFor(clip))], names.Order().ToArray());
        Assert.Equal(before, File.ReadAllBytes(clip));

        foreach (var parameter in typeof(ClipTextWriter).GetConstructors().Single().GetParameters())
        {
            Assert.DoesNotContain("Http", parameter.ParameterType.Name, StringComparison.Ordinal);
            Assert.DoesNotContain("Uploader", parameter.ParameterType.Name, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void QuietPiecesAreSkippedAndTheRestKeepTheirTimes()
    {
        // The engine invents words for silence if asked, so it is not asked. A minute and ten
        // seconds is three pieces; nobody speaks in the middle one.
        var clip = SavedClip();
        var sound = new float[70 * Rate];
        Fill(sound, 0, 10, 0.3f);
        Fill(sound, 65, 70, 0.3f);

        var recognizer = new FakeRecognizer("first", "last");
        var outcome = Writer(modelPresent: true, new FakeReader(sound), recognizer).Write(clip, TestContext.Current.CancellationToken);

        Assert.Equal(ClipTextOutcome.Written, outcome);
        Assert.Equal(2, recognizer.PiecesHeard);
        Assert.Equal(["0:00 first", "0:59 last"], File.ReadAllLines(ClipLibrary.TextPathFor(clip)));
    }

    [Fact]
    public void ASoundWithNobodyInItWritesNoFileAndNeverLoadsTheEngine()
    {
        var clip = SavedClip();
        var recognizer = new FakeRecognizer("never");

        var outcome = Writer(modelPresent: true, new FakeReader(new float[20 * Rate]), recognizer).Write(clip, TestContext.Current.CancellationToken);

        Assert.Equal(ClipTextOutcome.NoSpeech, outcome);
        Assert.Equal(0, recognizer.Opened);
        Assert.False(File.Exists(ClipLibrary.TextPathFor(clip)));
    }

    [Fact]
    public void WordsTheEngineFoundNothingInWriteNoFile()
    {
        var clip = SavedClip();

        var outcome = Writer(modelPresent: true, new FakeReader(Speech(10)), new FakeRecognizer("   ")).Write(clip, TestContext.Current.CancellationToken);

        Assert.Equal(ClipTextOutcome.NoSpeech, outcome);
        Assert.False(File.Exists(ClipLibrary.TextPathFor(clip)));
    }

    [Fact]
    public void ASilentClipIsNotAnError()
    {
        var clip = SavedClip();

        var outcome = Writer(modelPresent: true, new FakeReader(null), new FakeRecognizer("never")).Write(clip, TestContext.Current.CancellationToken);

        Assert.Equal(ClipTextOutcome.NoSound, outcome);
        Assert.False(File.Exists(ClipLibrary.TextPathFor(clip)));
    }

    [Fact]
    public void ALongSoundIsCutIntoPiecesTheEngineCanTakeAtTheQuietestMoment()
    {
        // Ten minutes is the longest clip. Every piece is at most the limit, together they are the
        // whole sound once each, and the first cut falls in the one quiet gap before the limit.
        var sound = new float[10 * 60 * Rate];
        Array.Fill(sound, 0.5f);
        Fill(sound, 27.0, 27.2, 0f);

        var pieces = ClipTextWriter.Split(sound);

        Assert.All(pieces, piece => Assert.InRange(piece.Count, 1, ClipTextWriter.PieceSeconds * Rate));
        Assert.Equal(0, pieces[0].Start);
        Assert.Equal(sound.Length, pieces.Sum(piece => piece.Count));

        for (var i = 1; i < pieces.Count; i++)
            Assert.Equal(pieces[i - 1].Start + pieces[i - 1].Count, pieces[i].Start);

        Assert.InRange(pieces[0].Count, (int)(27.0 * Rate), (int)(27.2 * Rate));
    }

    [Fact]
    public void AShortSoundIsOnePiece()
    {
        var pieces = ClipTextWriter.Split(new float[12 * Rate]);

        Assert.Equal([(0, 12 * Rate)], pieces);
        Assert.Empty(ClipTextWriter.Split([]));
    }

    [Fact]
    public void AClipThatCannotBeReadIsALoggedFailureNeverAThrow()
    {
        var clip = SavedClip();
        var logged = new List<string>();
        var writer = new ClipTextWriter(
            () => true,
            new FakeReader(Speech(10)) { Throws = new IOException("gone") },
            () => new FakeRecognizer("hello"),
            (line, _) => logged.Add(line));

        var outcome = writer.Write(clip, TestContext.Current.CancellationToken);

        Assert.Equal(ClipTextOutcome.Failed, outcome);
        Assert.Single(logged);
        Assert.False(File.Exists(ClipLibrary.TextPathFor(clip)));
        Assert.True(File.Exists(clip));
    }

    [Fact]
    public void AnEngineThatFailsLeavesNoTextFileBehind()
    {
        var clip = SavedClip();
        var recognizer = new FakeRecognizer("hello") { Throws = new InvalidOperationException("no engine") };

        var outcome = Writer(modelPresent: true, new FakeReader(Speech(10)), recognizer).Write(clip, TestContext.Current.CancellationToken);

        Assert.Equal(ClipTextOutcome.Failed, outcome);
        Assert.Equal(1, recognizer.Disposed);
        Assert.False(File.Exists(ClipLibrary.TextPathFor(clip)));
    }

    [Fact]
    public void AClipDeletedWhileItsWordsWereBeingWrittenOutLeavesNoOrphanText()
    {
        var clip = SavedClip();
        var reader = new FakeReader(Speech(10)) { AfterRead = () => File.Delete(clip) };

        var outcome = Writer(modelPresent: true, reader, new FakeRecognizer("hello")).Write(clip, TestContext.Current.CancellationToken);

        Assert.Equal(ClipTextOutcome.Failed, outcome);
        Assert.False(File.Exists(ClipLibrary.TextPathFor(clip)));
    }

    [Fact]
    public void ACancelIsNotSwallowed()
    {
        var clip = SavedClip();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var reader = new FakeReader(Speech(10)) { Throws = new OperationCanceledException() };

        Assert.Throws<OperationCanceledException>(
            () => Writer(modelPresent: true, reader, new FakeRecognizer("hello")).Write(clip, stop.Token));
    }

    private static ClipTextWriter Writer(bool modelPresent, FakeReader reader, FakeRecognizer recognizer)
        => new(() => modelPresent, reader, () => recognizer.Open(), (_, _) => { });

    private static float[] Speech(int seconds)
    {
        var sound = new float[seconds * Rate];
        Array.Fill(sound, 0.3f);
        return sound;
    }

    private static void Fill(float[] sound, double fromSeconds, double toSeconds, float value)
        => Array.Fill(sound, value, (int)(fromSeconds * Rate), (int)((toSeconds - fromSeconds) * Rate));

    private static string SavedClip()
    {
        var folder = Path.Combine(Path.GetTempPath(), "modbot-clip-text-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(folder);

        var clip = Path.Combine(folder, "The Black Cat_98874_2026-09-19 18-02-29" + ClipLibrary.ClipExtension);
        File.WriteAllBytes(clip, [1, 2, 3, 4]);
        return clip;
    }

    private sealed class FakeReader(float[]? sound) : IClipSoundReader
    {
        public int Reads { get; private set; }

        public Exception? Throws { get; init; }

        public Action? AfterRead { get; init; }

        public float[]? Read(string clipPath, CancellationToken ct)
        {
            Reads++;

            if (Throws is not null)
                throw Throws;

            AfterRead?.Invoke();
            return sound;
        }
    }

    /// <summary>Answers each piece it is handed with the next text it was given, so a test says what was "said".</summary>
    private sealed class FakeRecognizer(params string[] texts) : IClipRecognizer
    {
        public int Opened { get; private set; }

        public int Disposed { get; private set; }

        public int PiecesHeard { get; private set; }

        public Exception? Throws { get; init; }

        public IClipRecognizer Open()
        {
            Opened++;
            return this;
        }

        public IReadOnlyList<string> RecognizeEach(IReadOnlyList<float[]> pieces)
        {
            if (Throws is not null)
                throw Throws;

            PiecesHeard = pieces.Count;
            return [.. pieces.Select((_, i) => texts[Math.Min(i, texts.Length - 1)])];
        }

        public void Dispose() => Disposed++;
    }
}
