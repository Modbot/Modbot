using Modbot.Companion.Clips;

namespace Modbot.Companion.Tests.Clips;

/// <summary>
/// Writing out what was said in a saved clip as a text file beside it, on this PC.
/// </summary>
public class ClipSpeechTests
{
    private const int Rate = 16_000;

    [Fact]
    public async Task AfterAClipIsSavedItsSpeechComesOutAsTextOnThisPcAndIsSentNowhere()
    {
        // The acceptance case: a clip has just been saved, and the words in its sound end up as a
        // text file beside it, from the model on this PC.
        var folder = Scratch();
        var clip = Clip(folder, "The Black Cat_98874_2026-09-19 18-02-29");
        var sound = new FakeSound(Loud(5));
        var recognizer = new FakeRecognizer("you are being very rude");

        var result = await Speech(sound, recognizer).WriteAsync(clip, CancellationToken.None);

        Assert.Equal(ClipSpeechOutcome.Written, result.Outcome);
        Assert.Equal(ClipSpeech.TextPathFor(clip), result.Path);
        Assert.Equal(["0:00\tyou are being very rude"], File.ReadAllLines(result.Path!));

        // Beside the clip, in the same folder, and nothing else was left there.
        Assert.Equal(
            [Path.GetFileName(clip), Path.GetFileName(result.Path!)],
            Directory.EnumerateFiles(folder).Select(Path.GetFileName).Order().ToArray());

        // Sent nowhere: the only things it is given are a reader of the clip's sound, the engine
        // on this PC, a yes or no about the model and a note to write down. There is no address,
        // no client and no upload to hand anything to.
        var given = typeof(ClipSpeech).GetConstructors().Single().GetParameters().Select(p => p.ParameterType).ToArray();
        Assert.Equal(
            [typeof(IClipSound), typeof(IClipRecognizer), typeof(Func<bool>), typeof(Action<string, Exception?>), typeof(int)],
            given);
    }

    [Fact]
    public async Task EachStretchOfSpeechIsALineWithWhereItStartsThenTheWords()
    {
        // 40 seconds of voice with a pause just before the 29 second mark: the first piece ends in
        // the pause, so the second starts there.
        var folder = Scratch();
        var clip = Clip(folder, "a");
        var samples = Loud(40);
        Array.Clear(samples, 28 * Rate, Rate / 2);

        var recognizer = new FakeRecognizer("first words", "second words");

        var result = await Speech(new FakeSound(samples), recognizer).WriteAsync(clip, CancellationToken.None);

        Assert.Equal(ClipSpeechOutcome.Written, result.Outcome);
        Assert.Equal(["0:00\tfirst words", "0:28\tsecond words"], File.ReadAllLines(result.Path!));
    }

    [Fact]
    public void ALineIsMinutesAndSecondsOrHoursWhenTheClipIsThatLong()
    {
        Assert.Equal("0:00\thello", ClipSpeech.Line(TimeSpan.Zero, "hello"));
        Assert.Equal("1:05\thello", ClipSpeech.Line(TimeSpan.FromSeconds(65.9), "hello"));
        Assert.Equal("1:01:01\thello", ClipSpeech.Line(TimeSpan.FromSeconds(3661), "hello"));
    }

    [Fact]
    public async Task NoFileIsMadeWhenNothingCameBack()
    {
        var folder = Scratch();
        var clip = Clip(folder, "a");

        var result = await Speech(new FakeSound(Loud(3)), new FakeRecognizer("   ")).WriteAsync(clip, CancellationToken.None);

        Assert.Equal(ClipSpeechOutcome.NothingSaid, result.Outcome);
        Assert.Null(result.Path);
        Assert.False(File.Exists(ClipSpeech.TextPathFor(clip)));
        Assert.Equal([Path.GetFileName(clip)], Directory.EnumerateFiles(folder).Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public async Task ASilentClipOpensNoEngineAndMakesNoFile()
    {
        var folder = Scratch();
        var clip = Clip(folder, "a");
        var recognizer = new FakeRecognizer("never");

        var result = await Speech(new FakeSound(new float[5 * Rate]), recognizer).WriteAsync(clip, CancellationToken.None);

        Assert.Equal(ClipSpeechOutcome.NothingSaid, result.Outcome);
        Assert.Equal(0, recognizer.Opened);
        Assert.False(File.Exists(ClipSpeech.TextPathFor(clip)));
    }

    [Fact]
    public async Task AClipWithNoSoundAtAllMakesNoFile()
    {
        var folder = Scratch();
        var clip = Clip(folder, "a");
        var recognizer = new FakeRecognizer("never");

        var result = await Speech(new FakeSound(), recognizer).WriteAsync(clip, CancellationToken.None);

        Assert.Equal(ClipSpeechOutcome.NothingSaid, result.Outcome);
        Assert.Equal(0, recognizer.Opened);
    }

    [Fact]
    public async Task WithoutTheSpeechModelNothingIsOpenedOrRead()
    {
        // Dictate's model is never downloaded for this: without it on the disk, nothing happens.
        var folder = Scratch();
        var clip = Clip(folder, "a");
        var sound = new FakeSound(Loud(5));
        var recognizer = new FakeRecognizer("never");

        var result = await Speech(sound, recognizer, modelPresent: false).WriteAsync(clip, CancellationToken.None);

        Assert.Equal(ClipSpeechOutcome.ModelMissing, result.Outcome);
        Assert.Equal(0, sound.Reads);
        Assert.Equal(0, recognizer.Opened);
        Assert.False(File.Exists(ClipSpeech.TextPathFor(clip)));
    }

    [Fact]
    public async Task TheEngineIsOpenedOnceForAWholeClipAndLetGoOfAfterwards()
    {
        // Loading the model is the slow part, so it is loaded once for all the pieces of a clip,
        // and not kept for the next one.
        var folder = Scratch();
        var clip = Clip(folder, "a");
        var recognizer = new FakeRecognizer("one", "two");

        await Speech(new FakeSound(Loud(70)), recognizer).WriteAsync(clip, CancellationToken.None);

        Assert.Equal(1, recognizer.Opened);
        Assert.True(recognizer.Recognized >= 3);
        Assert.Equal(1, recognizer.Disposed);
    }

    [Fact]
    public async Task AFailingEngineIsAFailureWithNoFileAndNoHalfWrittenOne()
    {
        var folder = Scratch();
        var clip = Clip(folder, "a");
        var recognizer = new FakeRecognizer { Throws = true };
        var notes = new List<(string Line, Exception? Failure)>();

        var result = await new ClipSpeech(new FakeSound(Loud(3)), recognizer, () => true, (l, e) => notes.Add((l, e)))
            .WriteAsync(clip, CancellationToken.None);

        Assert.Equal(ClipSpeechOutcome.Failed, result.Outcome);
        Assert.Null(result.Path);
        Assert.Equal(1, recognizer.Disposed);
        Assert.Equal([Path.GetFileName(clip)], Directory.EnumerateFiles(folder).Select(Path.GetFileName).ToArray());
        Assert.Contains(notes, n => n.Failure is not null);
    }

    [Fact]
    public async Task ASoundThatCannotBeReadIsAFailureAndTheClipIsLeftAlone()
    {
        var folder = Scratch();
        var clip = Clip(folder, "a");

        var result = await Speech(new FakeSound { Throws = true }, new FakeRecognizer("never")).WriteAsync(clip, CancellationToken.None);

        Assert.Equal(ClipSpeechOutcome.Failed, result.Outcome);
        Assert.True(File.Exists(clip));
        Assert.Equal([Path.GetFileName(clip)], Directory.EnumerateFiles(folder).Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public async Task AClipThatIsGoneIsNotRead()
    {
        var folder = Scratch();
        var sound = new FakeSound(Loud(5));
        var recognizer = new FakeRecognizer("never");

        var result = await Speech(sound, recognizer)
            .WriteAsync(Path.Combine(folder, "gone" + ClipLibrary.ClipExtension), CancellationToken.None);

        Assert.Equal(ClipSpeechOutcome.ClipMissing, result.Outcome);
        Assert.Equal(0, sound.Reads);
        Assert.Equal(0, recognizer.Opened);
    }

    [Fact]
    public async Task ACancelStopsItAndLeavesNoFile()
    {
        var folder = Scratch();
        var clip = Clip(folder, "a");
        using var stop = new CancellationTokenSource();
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Speech(new FakeSound(Loud(5)), new FakeRecognizer("never")).WriteAsync(clip, stop.Token));

        Assert.False(File.Exists(ClipSpeech.TextPathFor(clip)));
    }

    [Fact]
    public void TheTextFileIsTheClipsNameWithItsOwnEnding()
    {
        Assert.Equal(
            Path.Combine("folder", "The Black Cat_98874_2026-09-19 18-02-29.speech.txt"),
            ClipSpeech.TextPathFor(Path.Combine("folder", "The Black Cat_98874_2026-09-19 18-02-29.mp4")));
    }

    [Fact]
    public void CuttingKeepsEverySampleOnceAndInOrder()
    {
        var samples = new float[(75 * Rate) + 123];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = i;

        var pieces = ClipSpeechPieces.Cut(Blocks(samples, 4_321), Rate).ToList();

        Assert.Equal(samples, pieces.SelectMany(p => p).ToArray());
    }

    [Fact]
    public void NoPieceIsLongerThanThirtySeconds()
    {
        var pieces = ClipSpeechPieces.Cut(Blocks(Loud(200), 10_000), Rate).ToList();

        Assert.All(pieces, p => Assert.True(p.Length <= ClipSpeechPieces.LongestSeconds * Rate));
        Assert.True(pieces.Count >= 7);
    }

    [Fact]
    public void ACutIsMadeAtTheQuietGapRatherThanTheLastPossibleMoment()
    {
        // A pause a second and a half before the thirty second mark: the piece ends there, so no
        // word is split down the middle.
        var samples = Loud(45);
        Array.Clear(samples, (int)(28.5 * Rate), Rate / 4);

        var first = ClipSpeechPieces.Cut(Blocks(samples, 8_000), Rate).First();

        Assert.InRange(first.Length, (int)(28.5 * Rate), (int)(28.75 * Rate));
    }

    [Fact]
    public void AShortClipIsOnePieceAndNoSoundIsNoPieces()
    {
        Assert.Single(ClipSpeechPieces.Cut(Blocks(Loud(10), 3_000), Rate));
        Assert.Empty(ClipSpeechPieces.Cut([], Rate));
    }

    private static ClipSpeech Speech(FakeSound sound, FakeRecognizer recognizer, bool modelPresent = true)
        => new(sound, recognizer, () => modelPresent, (_, _) => { });

    /// <summary>A moment of steady sound, loud enough to count as speech.</summary>
    private static float[] Loud(int seconds)
    {
        var samples = new float[seconds * Rate];
        Array.Fill(samples, 0.5f);
        return samples;
    }

    private static IEnumerable<float[]> Blocks(float[] samples, int size)
    {
        for (var at = 0; at < samples.Length; at += size)
            yield return samples[at..Math.Min(samples.Length, at + size)];
    }

    private static string Scratch()
    {
        var folder = Path.Combine(Path.GetTempPath(), "modbot-clip-speech-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string Clip(string folder, string name)
    {
        var path = Path.Combine(folder, name + ClipLibrary.ClipExtension);
        File.WriteAllBytes(path, new byte[100]);
        return path;
    }

    private sealed class FakeSound : IClipSound
    {
        private readonly float[]? _samples;

        public FakeSound(float[]? samples = null) => _samples = samples;

        public bool Throws { get; init; }

        public int Reads { get; private set; }

        public IEnumerable<float[]> Read(string clipPath, int sampleRate, CancellationToken ct)
        {
            Reads++;

            if (Throws)
                throw new IOException("The clip could not be read.");

            if (_samples is not null)
            {
                foreach (var block in Blocks(_samples, 5_000))
                    yield return block;
            }
        }
    }

    private sealed class FakeRecognizer : IClipRecognizer
    {
        private readonly string[] _words;

        public FakeRecognizer(params string[] words) => _words = words;

        public bool Throws { get; init; }

        public int Opened { get; private set; }

        public int Recognized { get; private set; }

        public int Disposed { get; private set; }

        public IClipEngine Open()
        {
            Opened++;
            return new Engine(this);
        }

        private sealed class Engine(FakeRecognizer owner) : IClipEngine
        {
            public string Recognize(float[] samples)
            {
                if (owner.Throws)
                    throw new InvalidOperationException("The engine failed.");

                // The words in the order given, the last ones again if there are more pieces.
                var words = owner._words[Math.Min(owner.Recognized, owner._words.Length - 1)];
                owner.Recognized++;
                return words;
            }

            public void Dispose() => owner.Disposed++;
        }
    }
}
