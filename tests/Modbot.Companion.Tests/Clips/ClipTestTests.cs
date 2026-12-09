using Modbot.Companion.Clips;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.Clips;

/// <summary>
/// The test clip behind "Clips ready": take the recording out, cut a few seconds, play them back.
/// Fakes stand in for the recorder, the cutter and playback; the files are real ones in a folder of
/// the test's own. Written, not run.
/// </summary>
public sealed class ClipTestTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "modbot-clip-test-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new(Noon);
    private readonly FakeSource _source = new();
    private readonly FakeCutter _cutter = new();
    private readonly FakePlayback _playback = new();

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private ClipTest Test() => new(_source, _cutter, _playback, _clock, _folder);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ARecordingThatCutsAndPlays_Passes_AndLeavesNoFileBehind()
    {
        var test = Test();

        await test.RunAsync(Ct);

        Assert.Equal(ClipTestState.Passed, test.State);
        Assert.True(test.Passed);
        Assert.Null(test.Failure);
        Assert.Equal(ClipTest.CutLength, _cutter.LastEnd);
        Assert.Equal(TimeSpan.Zero, _cutter.LastStart);
        Assert.Equal(1, _playback.Plays);
        Assert.Empty(Directory.EnumerateFiles(_folder));
    }

    [Fact]
    public async Task ARecordingShorterThanTheCut_IsCutToItsLength()
    {
        _source.Live[0] = new RecordingSpan("live-1", Noon, TimeSpan.FromSeconds(6));
        _source.FinishedLength = TimeSpan.FromSeconds(2);

        await Test().RunAsync(Ct);

        Assert.Equal(TimeSpan.FromSeconds(2), _cutter.LastEnd);
    }

    [Fact]
    public async Task WithNothingRecordedYet_ItFails_AndTakesNothingOutOfTheRecorder()
    {
        _source.Live.Clear();
        var test = Test();

        await test.RunAsync(Ct);

        Assert.Equal(ClipTestState.Failed, test.State);
        Assert.Equal("Nothing has been recorded yet", test.Failure);
        Assert.Equal(0, _source.Copies);
    }

    [Fact]
    public async Task ARecordingThatCannotBeTakenOut_Fails()
    {
        _source.NothingToCopy = true;
        var test = Test();

        await test.RunAsync(Ct);

        Assert.Equal(ClipTestState.Failed, test.State);
        Assert.Equal(0, _cutter.Calls);
    }

    [Fact]
    public async Task ACutThatFails_Fails_WithItsWords_AndNeverPlays()
    {
        _cutter.Result = new ClipCut(false, default, default, 0, "The recording has no picture.");
        var test = Test();

        await test.RunAsync(Ct);

        Assert.Equal(ClipTestState.Failed, test.State);
        Assert.Equal("The recording has no picture.", test.Failure);
        Assert.Equal(0, _playback.Plays);
        Assert.Empty(Directory.EnumerateFiles(_folder));
    }

    [Fact]
    public async Task APlaybackThatFails_Fails_WithItsWords()
    {
        _playback.Result = new ClipPlay(false, "The clip played no sound.");
        var test = Test();

        await test.RunAsync(Ct);

        Assert.Equal(ClipTestState.Failed, test.State);
        Assert.Equal("The clip played no sound.", test.Failure);
        Assert.Empty(Directory.EnumerateFiles(_folder));
    }

    [Fact]
    public async Task ACutThatThrows_Fails_InsteadOfThrowing()
    {
        _cutter.Throws = true;
        var test = Test();

        await test.RunAsync(Ct);

        Assert.Equal(ClipTestState.Failed, test.State);
    }

    [Fact]
    public async Task RunIfDue_RunsOnceTheRecorderKeeps_AndNotAgainOncePassed()
    {
        var test = Test();

        await test.RunIfDueAsync(keeping: false, Ct);
        Assert.Equal(0, _playback.Plays);

        await test.RunIfDueAsync(keeping: true, Ct);
        Assert.True(test.Passed);

        _source.Live.Add(new RecordingSpan("live-2", Noon, TimeSpan.FromSeconds(30)));
        await test.RunIfDueAsync(keeping: true, Ct);
        Assert.Equal(1, _playback.Plays);
    }

    [Fact]
    public async Task RunIfDue_WaitsForAFewSecondsOfRecording()
    {
        _source.Live[0] = new RecordingSpan("live-1", Noon, TimeSpan.FromSeconds(2));

        await Test().RunIfDueAsync(keeping: true, Ct);

        Assert.Equal(0, _source.Copies);
    }

    [Fact]
    public async Task AfterAFailure_RunIfDue_WaitsFiveMinutes_ThenTriesAgain()
    {
        _playback.Result = new ClipPlay(false, "The clip played no picture.");
        var test = Test();

        await test.RunIfDueAsync(keeping: true, Ct);
        Assert.Equal(ClipTestState.Failed, test.State);

        _source.Live.Add(new RecordingSpan("live-2", Noon, TimeSpan.FromSeconds(30)));
        _clock.Advance(ClipTest.RetryAfter - TimeSpan.FromSeconds(1));
        await test.RunIfDueAsync(keeping: true, Ct);
        Assert.Equal(1, _playback.Plays);

        _clock.Advance(TimeSpan.FromSeconds(1));
        _playback.Result = new ClipPlay(true, null);
        await test.RunIfDueAsync(keeping: true, Ct);

        Assert.Equal(2, _playback.Plays);
        Assert.True(test.Passed);
    }

    [Fact]
    public async Task APressAfterAFailure_RunsAtOnce()
    {
        _playback.Result = new ClipPlay(false, "The clip played no picture.");
        var test = Test();
        await test.RunIfDueAsync(keeping: true, Ct);

        _source.Live.Add(new RecordingSpan("live-2", Noon, TimeSpan.FromSeconds(30)));
        _playback.Result = new ClipPlay(true, null);
        await test.RunAsync(Ct);

        Assert.True(test.Passed);
    }

    [Fact]
    public async Task ChangedIsRaisedWhenARunStartsAndWhenItEnds()
    {
        var test = Test();
        var states = new List<ClipTestState>();
        test.Changed += () => states.Add(test.State);

        await test.RunAsync(Ct);

        Assert.Equal([ClipTestState.Running, ClipTestState.Passed], states);
    }

    [Fact]
    public void LeftoverFilesFromACrash_AreClearedWhenItStarts()
    {
        Directory.CreateDirectory(_folder);
        var leftover = Path.Combine(_folder, "test-clip-old.mp4");
        File.WriteAllBytes(leftover, [1]);

        _ = Test();

        Assert.False(File.Exists(leftover));
    }

    [Fact]
    public async Task APassSavedBeforeARestart_IsStillAPass_WithVRChatClosed()
    {
        _source.Live.Clear();
        var test = new ClipTest(_source, _cutter, _playback, _clock, _folder, passedAt: Noon.AddDays(-1));

        await test.RunIfDueAsync(keeping: false, Ct);

        Assert.True(test.Passed);
        Assert.Equal(0, _playback.Plays);
    }

    [Fact]
    public async Task APass_IsSavedWithItsTime_AndAFailureForgetsIt()
    {
        var saved = new List<DateTimeOffset?>();
        var test = new ClipTest(_source, _cutter, _playback, _clock, _folder, remember: saved.Add);

        await test.RunAsync(Ct);
        _source.Live.Add(new RecordingSpan("live-2", Noon, TimeSpan.FromSeconds(30)));
        _playback.Result = new ClipPlay(false, "The clip played no picture.");
        await test.RunAsync(Ct);

        Assert.Equal([Noon, null], saved);
    }

    [Fact]
    public async Task WhileARealClipIsBeingTaken_NoTestStartsByItself()
    {
        var busy = true;
        var test = new ClipTest(_source, _cutter, _playback, _clock, _folder, realClipBusy: () => busy);

        await test.RunIfDueAsync(keeping: true, Ct);
        Assert.Equal(0, _source.Copies);

        busy = false;
        await test.RunIfDueAsync(keeping: true, Ct);
        Assert.True(test.Passed);
    }

    [Fact]
    public async Task APressWhileARealClipIsBeingTaken_FailsWithItsWords_AndTakesNothing()
    {
        var test = new ClipTest(_source, _cutter, _playback, _clock, _folder, realClipBusy: () => true);

        await test.RunAsync(Ct);

        Assert.Equal(ClipTestState.Failed, test.State);
        Assert.Equal(ClipTest.StoppedForRealClip, test.Failure);
        Assert.Equal(0, _source.Copies);
    }

    [Fact]
    public async Task APassAlreadyEarned_IsKept_WhenARealClipBlocksAPress()
    {
        var test = new ClipTest(_source, _cutter, _playback, _clock, _folder, passedAt: Noon, realClipBusy: () => true);

        var ran = await test.RunAsync(Ct);

        Assert.False(ran);
        Assert.True(test.Passed);
    }

    [Fact]
    public async Task ARealClipThatArrivesDuringATest_WinsBeforeTheRecordingIsTakenOut()
    {
        // Busy from the second look on: the test has started, then a real request arrives.
        var looks = 0;
        var test = new ClipTest(_source, _cutter, _playback, _clock, _folder, realClipBusy: () => ++looks > 1);

        var ran = await test.RunAsync(Ct);

        Assert.False(ran);
        Assert.Equal(ClipTestState.Failed, test.State);
        Assert.Equal(ClipTest.StoppedForRealClip, test.Failure);
        Assert.Equal(0, _source.Copies);
    }

    [Fact]
    public async Task APassAlreadyEarned_IsKept_WhenARealClipArrivesDuringATest()
    {
        var looks = 0;
        var saved = new List<DateTimeOffset?>();
        var test = new ClipTest(
            _source, _cutter, _playback, _clock, _folder,
            passedAt: Noon, remember: saved.Add, realClipBusy: () => ++looks > 1);

        var ran = await test.RunAsync(Ct);

        Assert.False(ran);
        Assert.True(test.Passed);
        Assert.Null(test.Failure);
        Assert.Empty(saved);
        Assert.Equal(0, _source.Copies);
    }

    private sealed class FakeSource : IClipSource
    {
        public bool NothingToCopy { get; set; }
        public TimeSpan? FinishedLength { get; set; }
        public int Copies { get; private set; }

        public List<RecordingSpan> Live { get; } = [new("live-1", Noon, TimeSpan.FromSeconds(30))];

        public bool IsRecording => true;
        public string? WhyNotRecording => null;
        public long BitsPerSecond => 1_820_000;
        public IReadOnlyList<RecordingSpan> Spans() => Live.ToList();

        public async Task<SavedRecording?> CopyAsync(string rollingPath, string destination, CancellationToken ct)
        {
            Copies++;
            if (NothingToCopy)
                return null;

            var span = Live.First(s => s.Path == rollingPath);
            await File.WriteAllBytesAsync(destination, new byte[10], ct);
            Live.Remove(span);
            return new SavedRecording(destination, span.StartedAt, FinishedLength ?? span.Length, 10);
        }
    }

    private sealed class FakeCutter : IClipCutter
    {
        public ClipCut Result { get; set; } = new(true, TimeSpan.Zero, ClipTest.CutLength, 5, null);
        public bool Throws { get; set; }
        public int Calls { get; private set; }
        public TimeSpan LastStart { get; private set; }
        public TimeSpan LastEnd { get; private set; }

        public async Task<ClipCut> CutAsync(
            string sourcePath, TimeSpan start, TimeSpan end, long maxBytes, string destinationPath, CancellationToken ct)
        {
            Calls++;
            LastStart = start;
            LastEnd = end;
            if (Throws)
                throw new InvalidOperationException("The cutter broke.");

            if (Result.Succeeded)
                await File.WriteAllBytesAsync(destinationPath, new byte[Result.Bytes], ct);

            return Result;
        }
    }

    private sealed class FakePlayback : IClipPlayback
    {
        public ClipPlay Result { get; set; } = new(true, null);
        public int Plays { get; private set; }

        public Task<ClipPlay> PlayAsync(string path, CancellationToken ct)
        {
            Plays++;
            return Task.FromResult(Result);
        }
    }
}
