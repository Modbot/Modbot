using Modbot.Companion.Clips;
using Modbot.Companion.Ingest;
using Modbot.Shared.Clips;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.Clips;

/// <summary>
/// How a clip request is answered: the switch, the wait, which recording, the cut, the upload, and
/// the word when there is nothing to upload. Fakes stand in for the recorder, the cutter and the
/// server; the files are real ones in a folder of the test's own.
/// </summary>
public sealed class ClipSenderTests : IDisposable
{
    private const long Max = 1000;

    private static readonly DateTimeOffset Action = new(2026, 10, 24, 20, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "modbot-clip-sender-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new(Action + TimeSpan.FromSeconds(40));
    private readonly FakeSource _source = new();
    private readonly FakeCutter _cutter = new();
    private readonly FakeUploader _uploader = new();
    private readonly List<string> _notes = [];
    private readonly List<TimeSpan> _waits = [];
    private readonly ServerPairing _pairing = new("cats", new Uri("https://modbot.example"), "token", "grp_cats");

    private bool _sendIsOn = true;
    private bool _clipsAreOn = true;
    private TimeSpan? _cutLimit;
    private Action? _onDelay;
    private ClipSender? _sender;

    public ClipSenderTests()
    {
        _source.Recording = true;
        _source.Live.Add(new RecordingSpan("live-1", Action - TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(3)));
        _source.WholeBytes = 400;
    }

    public void Dispose()
    {
        _sender?.Dispose();
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private ClipSender Sender() => _sender ??= new ClipSender(
        _source,
        _cutter,
        _uploader,
        _clock,
        serverOffset: _ => TimeSpan.Zero,
        sendIsOn: () => _sendIsOn,
        clipsAreOn: () => _clipsAreOn,
        note: _notes.Add,
        folder: _folder,
        maxBytes: Max,
        delay: (span, _) =>
        {
            _waits.Add(span);
            _onDelay?.Invoke();
            return Task.CompletedTask;
        },
        cutLimit: _cutLimit);

    private ClipRequestMessage Request(Guid? id = null, TimeSpan? expiresAfterAction = null) => new(
        ClipRequestWire.Kind,
        id ?? Guid.NewGuid(),
        ClipRequestWire.Ban,
        Action,
        Action + (expiresAfterAction ?? TimeSpan.FromMinutes(10)));

    [Fact]
    public async Task ACutThatFitsIsUploadedAndTheFilesAreDeleted()
    {
        _cutter.Results.Enqueue(CutOf(300));

        await Sender().Ask(_pairing, Request());

        var upload = Assert.Single(_uploader.Uploads);
        Assert.Equal(300, upload.Bytes);
        Assert.Empty(_uploader.Answers);
        Assert.DoesNotContain(
            Directory.EnumerateFiles(_folder),
            f => Path.GetFileName(f).StartsWith("clip-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARequestBeingAnswered_IsBusy_AndNotBusyOnceAnswered()
    {
        _cutter.Results.Enqueue(CutOf(300));
        bool? busyWhileWaiting = null;
        _clock.UtcNow = Action + TimeSpan.FromSeconds(5);
        _onDelay = () => busyWhileWaiting = Sender().IsBusy;

        Assert.False(Sender().IsBusy);

        await Sender().Ask(_pairing, Request());

        Assert.True(busyWhileWaiting);
        Assert.False(Sender().IsBusy);
    }

    [Fact]
    public async Task ItWaitsUntilThirtyTwoSecondsAfterTheActionBeforeLooking()
    {
        _clock.UtcNow = Action + TimeSpan.FromSeconds(5);
        _cutter.Results.Enqueue(CutOf(300));

        await Sender().Ask(_pairing, Request());

        Assert.Equal(TimeSpan.FromSeconds(27), Assert.Single(_waits));
    }

    [Fact]
    public async Task ItDoesNotWaitWhenTheTimeHasAlreadyCome()
    {
        _cutter.Results.Enqueue(CutOf(300));

        await Sender().Ask(_pairing, Request());

        Assert.Empty(_waits);
    }

    [Fact]
    public async Task ARequestSeenTwiceIsActedOnOnce()
    {
        _cutter.Results.Enqueue(CutOf(300));
        var request = Request();

        await Sender().Ask(_pairing, request);
        await Sender().Ask(_pairing, request);

        Assert.Single(_uploader.Uploads);
        Assert.Equal(1, _cutter.Calls);
    }

    [Fact]
    public async Task ARequestPastItsExpiryIsNotActedOn()
    {
        await Sender().Ask(_pairing, Request(expiresAfterAction: TimeSpan.FromSeconds(30)));

        Assert.Empty(_uploader.Uploads);
        Assert.Empty(_uploader.Answers);
        Assert.Equal(0, _cutter.Calls);
        Assert.Equal(0, _source.Copies);
        Assert.EndsWith("the request had already closed when it arrived.", Assert.Single(_notes));
    }

    [Fact]
    public async Task ARequestThatClosesWhileWaitingIsNoted()
    {
        _clock.UtcNow = Action + TimeSpan.FromSeconds(5);
        // The sender leaves two minutes to send in, so a request this long still has time to wait;
        // the wait then runs on (a sleeping PC, say) until the request has closed.
        _onDelay = () => _clock.UtcNow = Action + TimeSpan.FromMinutes(4);

        await Sender().Ask(_pairing, Request(expiresAfterAction: TimeSpan.FromMinutes(3)));

        Assert.Empty(_uploader.Uploads);
        Assert.Empty(_uploader.Answers);
        Assert.Equal(0, _source.Copies);
        Assert.EndsWith("but the request closed while the companion was waiting to take it.", Assert.Single(_notes));
    }

    [Fact]
    public async Task AnAnswerForARequestThatClosedMeanwhileIsNotedAndNotSent()
    {
        _source.WholeBytes = Max * 2;
        _cutter.Default = CutFailed();
        _source.OnCopy = () => _clock.UtcNow = Action + TimeSpan.FromMinutes(11);

        await Sender().Ask(_pairing, Request());

        Assert.Empty(_uploader.Answers);
        Assert.EndsWith("but the request had closed before it could be answered: It did not fit, and the whole recording is too big to send.", Assert.Single(_notes));
    }

    [Fact]
    public async Task WithTheSwitchOffTheAnswerIsClipsOff()
    {
        _sendIsOn = false;

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.ClipsOff, Assert.Single(_uploader.Answers));
        Assert.Equal("Send clips for my actions automatically is off", Assert.Single(_uploader.Reasons));
        Assert.Empty(_uploader.Uploads);
        Assert.Equal(0, _source.Copies);
    }

    [Fact]
    public async Task WithClipsOffTheAnswerIsClipsOff()
    {
        _clipsAreOn = false;
        _source.Recording = false;

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.ClipsOff, Assert.Single(_uploader.Answers));
        Assert.Equal("Clips is off", Assert.Single(_uploader.Reasons));
        Assert.Empty(_uploader.Uploads);
    }

    [Fact]
    public async Task SetToSendAndNotRecordingTheAnswerIsNotRecording()
    {
        _source.Recording = false;

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.NotRecording, Assert.Single(_uploader.Answers));
        Assert.Equal("Clips was not recording", Assert.Single(_uploader.Reasons));
        Assert.Empty(_uploader.Uploads);
    }

    [Fact]
    public async Task NotRecordingCarriesTheRecordersOwnReason()
    {
        _source.Recording = false;
        _source.Why = "VRChat is minimised";

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.NotRecording, Assert.Single(_uploader.Answers));
        Assert.Equal("VRChat is minimised", Assert.Single(_uploader.Reasons));
        Assert.EndsWith("but none was sent: VRChat is minimised.", Assert.Single(_notes));
    }

    [Fact]
    public async Task AnActionInNoRecordingIsAnsweredNotRecording()
    {
        _source.Live.Clear();
        _source.Live.Add(new RecordingSpan("old", Action - TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(5)));

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.NotRecording, Assert.Single(_uploader.Answers));
        Assert.Equal("The action was after the recording ended", Assert.Single(_uploader.Reasons));
        Assert.Equal(0, _source.Copies);
    }

    [Fact]
    public async Task AnActionFromBeforeTheRecordingBeganSaysSo()
    {
        _source.Live.Clear();
        _source.Live.Add(new RecordingSpan("late", Action + TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5)));

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.NotRecording, Assert.Single(_uploader.Answers));
        Assert.Equal("The action was before the recording began", Assert.Single(_uploader.Reasons));
    }

    [Fact]
    public async Task AnActionMissingFromTheFinishedCopyIsAnsweredNotRecording()
    {
        // The recorder said the recording held the action; the finished file ends before it.
        _source.FinishedLength = TimeSpan.FromMinutes(1);

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.NotRecording, Assert.Single(_uploader.Answers));
        Assert.EndsWith("but none was sent: The action was after the recording ended.", Assert.Single(_notes));
        Assert.Empty(_uploader.Uploads);
        Assert.Equal(1, _source.Copies);
        Assert.Equal(0, _cutter.Calls);

        // The copy was let go of: once it is old, the next request deletes it.
        _clock.UtcNow = Action + TimeSpan.FromMinutes(20);
        await Sender().Ask(_pairing, Request(expiresAfterAction: TimeSpan.FromMinutes(30)));

        Assert.Empty(Directory.EnumerateFiles(_folder));
    }

    [Fact]
    public async Task ARecorderThatStopsWhileTheClipIsMadeDoesNotHoldItBack()
    {
        _cutter.Results.Enqueue(CutOf(300));
        _source.OnCopy = () => _source.Recording = false;

        await Sender().Ask(_pairing, Request());

        Assert.Equal(300, Assert.Single(_uploader.Uploads).Bytes);
        Assert.Empty(_uploader.Answers);
    }

    [Fact]
    public async Task SwitchingClipsOffWhileTheClipIsMadeSendsNoFile()
    {
        _cutter.Results.Enqueue(CutOf(300));
        _source.OnCopy = () => _clipsAreOn = false;

        await Sender().Ask(_pairing, Request());

        Assert.Empty(_uploader.Uploads);
        Assert.Equal(ClipRequestWire.ClipsOff, Assert.Single(_uploader.Answers));
    }

    [Fact]
    public async Task UntickingTheBoxWhileTheClipIsMadeSendsNoFile()
    {
        _cutter.Results.Enqueue(CutOf(300));
        _source.OnCopy = () => _sendIsOn = false;

        await Sender().Ask(_pairing, Request());

        Assert.Empty(_uploader.Uploads);
        Assert.Equal(ClipRequestWire.ClipsOff, Assert.Single(_uploader.Answers));
        Assert.EndsWith(
            "but none was sent: Send clips for my actions automatically is off.", Assert.Single(_notes));
        Assert.Equal(1, _cutter.Calls);
        Assert.DoesNotContain(
            Directory.EnumerateFiles(_folder),
            f => Path.GetFileName(f).StartsWith("clip-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AServerThatRefusesNotRecordingIsSentClipsOff()
    {
        _source.Recording = false;
        _uploader.Refused.Add(ClipRequestWire.NotRecording);

        await Sender().Ask(_pairing, Request());

        Assert.Equal([ClipRequestWire.NotRecording, ClipRequestWire.ClipsOff], _uploader.Answers);
        Assert.Equal(["Clips was not recording", "Clips was not recording"], _uploader.Reasons);
        Assert.Single(_notes);
    }

    [Fact]
    public async Task ARequestThatClosesAfterNotRecordingIsRefusedIsStillNoted()
    {
        _source.Recording = false;
        _uploader.Refused.Add(ClipRequestWire.NotRecording);
        _uploader.OnRefused = () => _clock.UtcNow = Action + TimeSpan.FromMinutes(11);

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.NotRecording, Assert.Single(_uploader.Answers));
        Assert.Single(_notes);
    }

    [Theory]
    [InlineData(true, true, "Clips was not recording")]
    [InlineData(false, true, "Clips is off")]
    [InlineData(true, false, "Send clips for my actions automatically is off")]
    [InlineData(false, false, "Send clips for my actions automatically is off")]
    public async Task TheNoteSaysWhyNothingWasSent(bool clipsAreOn, bool sendIsOn, string reason)
    {
        _clipsAreOn = clipsAreOn;
        _sendIsOn = sendIsOn;
        _source.Recording = false;

        await Sender().Ask(_pairing, Request());

        Assert.EndsWith($"but none was sent: {reason}.", Assert.Single(_notes));
    }

    [Fact]
    public async Task ACutThatFailedUploadsTheWholeRecordingWhenItIsUnderTheLimit()
    {
        _cutter.Default = CutFailed();
        _source.WholeBytes = 400;

        await Sender().Ask(_pairing, Request());

        var upload = Assert.Single(_uploader.Uploads);
        Assert.Equal(400, upload.Bytes);
        Assert.Empty(_uploader.Answers);
    }

    [Fact]
    public async Task ACutThatFailedWithAWholeRecordingOverTheLimitIsAnsweredCouldNotCut()
    {
        _cutter.Default = CutFailed();
        _source.WholeBytes = 5000;

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.CouldNotCut, Assert.Single(_uploader.Answers));
        Assert.Equal("It did not fit, and the whole recording is too big to send", Assert.Single(_uploader.Reasons));
        Assert.Empty(_uploader.Uploads);
    }

    [Fact]
    public async Task ACutThatTakesLongerThanTheLimitIsAnsweredCouldNotCut_AndTheNextClipIsNotHeldUp()
    {
        _cutLimit = TimeSpan.FromMilliseconds(100);
        _cutter.Hang = true;

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.CouldNotCut, Assert.Single(_uploader.Answers));
        Assert.Equal("The cut took too long", Assert.Single(_uploader.Reasons));
        Assert.Empty(_uploader.Uploads);

        _cutter.Hang = false;
        _cutter.Results.Enqueue(CutOf(300));

        await Sender().Ask(_pairing, Request());

        Assert.Equal(300, Assert.Single(_uploader.Uploads).Bytes);
    }

    [Fact]
    public async Task ACutThatFailsOnceIsTriedAgainStartingLater()
    {
        // A slow recorder, so the planned clip is long enough to start before the action and
        // there is something to start later than.
        _source.BitsPerSecond = 120;
        _cutter.Results.Enqueue(CutFailed());
        _cutter.Results.Enqueue(CutOf(250));

        await Sender().Ask(_pairing, Request());

        Assert.Equal(2, _cutter.Calls);
        Assert.True(_cutter.Starts[1] > _cutter.Starts[0]);
        Assert.Equal(250, Assert.Single(_uploader.Uploads).Bytes);
    }

    [Fact]
    public async Task ARecordingThatCannotBeTakenOutTwiceIsAnsweredCouldNotCut()
    {
        _source.NothingToCopy = true;

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.CouldNotCut, Assert.Single(_uploader.Answers));
        Assert.Equal("The recording could not be taken out of the recorder", Assert.Single(_uploader.Reasons));
        Assert.Equal(2, _source.Copies);
    }

    [Fact]
    public async Task AnUploadThatFailedIsAnsweredUploadFailed()
    {
        _cutter.Results.Enqueue(CutOf(300));
        _uploader.UploadResult = ClipUploadResult.Failed;
        _uploader.FailureDetail = "HTTP 502 Bad Gateway";

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.UploadFailed, Assert.Single(_uploader.Answers));
        Assert.Equal("HTTP 502 Bad Gateway", Assert.Single(_uploader.Reasons));
    }

    [Fact]
    public async Task AnUploadThatFailedWithNoDetailStillGivesAReason()
    {
        _cutter.Results.Enqueue(CutOf(300));
        _uploader.UploadResult = ClipUploadResult.Failed;

        await Sender().Ask(_pairing, Request());

        Assert.Equal("It could not be sent", Assert.Single(_uploader.Reasons));
    }

    [Fact]
    public async Task AnUploadCutOffBecauseTheRequestClosedIsNoted()
    {
        _cutter.Results.Enqueue(CutOf(300));
        _uploader.UploadThrows = new OperationCanceledException();

        await Sender().Ask(_pairing, Request());

        Assert.Empty(_uploader.Answers);
        Assert.EndsWith("but the request closed while it was being sent.", Assert.Single(_notes));
    }

    [Fact]
    public async Task SomethingUnexpectedIsNotedAndAnsweredCouldNotCut()
    {
        _cutter.Results.Enqueue(CutOf(300));
        _uploader.UploadThrows = new InvalidOperationException("boom");

        await Sender().Ask(_pairing, Request());

        Assert.Equal(ClipRequestWire.CouldNotCut, Assert.Single(_uploader.Answers));
        Assert.Equal("The companion hit an unexpected error", Assert.Single(_uploader.Reasons));
        Assert.Contains("something went wrong", Assert.Single(_notes));
    }

    [Fact]
    public async Task AnUploadTheServerSaysIsNotOpenStopsQuietly()
    {
        _cutter.Results.Enqueue(CutOf(300));
        _uploader.UploadResult = ClipUploadResult.NotOpen;

        await Sender().Ask(_pairing, Request());

        Assert.Empty(_uploader.Answers);
    }

    [Fact]
    public async Task AnAnswerTheServerSaysIsNotOpenIsNotNoted()
    {
        _sendIsOn = false;
        _uploader.AnswerResult = ClipUploadResult.NotOpen;

        await Sender().Ask(_pairing, Request());

        Assert.Empty(_notes);
    }

    [Fact]
    public async Task AnAnswerThatWentIsNotedForTheAuditLogPage()
    {
        _sendIsOn = false;

        await Sender().Ask(_pairing, Request());

        Assert.Single(_notes);
    }

    [Fact]
    public async Task TwoActionsInTheSameRecordingAreAnsweredFromOneCopy()
    {
        _cutter.Results.Enqueue(CutOf(300));
        _cutter.Results.Enqueue(CutOf(310));

        await Sender().Ask(_pairing, Request());
        await Sender().Ask(_pairing, Request());

        Assert.Equal(2, _uploader.Uploads.Count);
        Assert.Equal(1, _source.Copies);
    }

    [Fact]
    public async Task LeftoverFilesFromAnEarlierRunAreDeletedAtStart()
    {
        Directory.CreateDirectory(_folder);
        var leftover = Path.Combine(_folder, "recording-old.mp4");
        await File.WriteAllBytesAsync(leftover, [1, 2, 3], TestContext.Current.CancellationToken);

        Sender();

        Assert.False(File.Exists(leftover));
    }

    private ClipCut CutOf(long bytes) => new(true, TimeSpan.Zero, TimeSpan.FromSeconds(30), bytes, null);

    private static ClipCut CutFailed() => new(false, default, default, 0, "it did not fit");

    private sealed class FakeSource : IClipSource
    {
        public bool Recording { get; set; }
        public long WholeBytes { get; set; }
        public bool NothingToCopy { get; set; }

        /// <summary>How long a copy turns out to run, when not what the recorder said.</summary>
        public TimeSpan? FinishedLength { get; set; }

        /// <summary>Run as a recording is copied out, such as unticking a box.</summary>
        public Action? OnCopy { get; set; }

        public int Copies { get; private set; }
        public List<RecordingSpan> Live { get; } = [];

        /// <summary>What the recorder says is wrong while it is not recording.</summary>
        public string? Why { get; set; }

        public bool IsRecording => Recording;
        public string? WhyNotRecording => Recording ? null : Why;
        public long BitsPerSecond { get; set; } = 1_820_000;
        public IReadOnlyList<RecordingSpan> Spans() => Live.ToList();

        public async Task<SavedRecording?> CopyAsync(string rollingPath, string destination, CancellationToken ct)
        {
            Copies++;
            OnCopy?.Invoke();
            if (NothingToCopy)
                return null;

            var span = Live.First(s => s.Path == rollingPath);
            await File.WriteAllBytesAsync(destination, new byte[WholeBytes], ct);
            Live.Remove(span);
            return new SavedRecording(destination, span.StartedAt, FinishedLength ?? span.Length, WholeBytes);
        }
    }

    private sealed class FakeCutter : IClipCutter
    {
        public Queue<ClipCut> Results { get; } = new();
        public ClipCut Default { get; set; } = new(false, default, default, 0, "nothing queued");
        public int Calls { get; private set; }
        public List<TimeSpan> Starts { get; } = [];

        /// <summary>A cut that never finishes by itself, so only its token ends it.</summary>
        public bool Hang { get; set; }

        public async Task<ClipCut> CutAsync(
            string sourcePath, TimeSpan start, TimeSpan end, long maxBytes, string destinationPath, CancellationToken ct)
        {
            Calls++;
            Starts.Add(start);
            if (Hang)
                await Task.Delay(Timeout.Infinite, ct);

            var result = Results.Count > 0 ? Results.Dequeue() : Default;
            if (result.Succeeded)
                await File.WriteAllBytesAsync(destinationPath, new byte[result.Bytes], ct);

            return result;
        }
    }

    private sealed class FakeUploader : IClipUploader
    {
        public List<(Guid Id, long Bytes)> Uploads { get; } = [];
        public List<string> Answers { get; } = [];
        public List<string?> Reasons { get; } = [];

        /// <summary>What a failed upload says went wrong.</summary>
        public string? FailureDetail { get; set; }

        /// <summary>Thrown by an upload, as a cut-off or a bug would.</summary>
        public Exception? UploadThrows { get; set; }

        public ClipUploadResult UploadResult { get; set; } = ClipUploadResult.Accepted;
        public ClipUploadResult AnswerResult { get; set; } = ClipUploadResult.Accepted;

        /// <summary>Words this server does not take, as an older one does not.</summary>
        public HashSet<string> Refused { get; } = [];

        /// <summary>Run as a word is refused, such as moving the clock on.</summary>
        public Action? OnRefused { get; set; }

        public Task<ClipUploadResult> UploadAsync(
            ServerPairing pairing, Guid requestId, string path, CancellationToken ct, Action<string>? failed = null)
        {
            Uploads.Add((requestId, new FileInfo(path).Length));
            if (UploadThrows is not null)
                throw UploadThrows;

            if (UploadResult is ClipUploadResult.Failed && FailureDetail is not null)
                failed?.Invoke(FailureDetail);

            return Task.FromResult(UploadResult);
        }

        public Task<ClipUploadResult> AnswerAsync(
            ServerPairing pairing, Guid requestId, string outcome, string? reason, CancellationToken ct)
        {
            Answers.Add(outcome);
            Reasons.Add(reason);
            if (!Refused.Contains(outcome))
                return Task.FromResult(AnswerResult);

            OnRefused?.Invoke();
            return Task.FromResult(ClipUploadResult.WordRefused);
        }
    }
}
