using Modbot.Companion.Clips;
using Modbot.Companion.Ingest;
using Modbot.Companion.Listening;
using Modbot.Companion.LogReading;
using Modbot.Companion.Pipeline;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.Tests.Presentation;

/// <summary>
/// The Check my setup page's rules: each of the five parts passes, fails, is off or is not tested,
/// a live check that hangs or throws fails its own part only, a failure always says how to fix it, and the headset
/// cards sum the result up.
/// </summary>
public class SetupCheckTests
{
    /// <summary>For the checks that are meant to hang. Short, so the tests are not.</summary>
    private static readonly SetupTimeouts Short = new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));

    /// <summary>The PC as the test wants it: everything works until a test says otherwise.</summary>
    private sealed class Devices : ISetupDevices
    {
        public IReadOnlyList<Microphone> PluggedIn { get; set; } = [new("headset", "Headset microphone")];

        public Func<Task<bool>> Hears { get; set; } = () => Task.FromResult(true);

        public OverlayStatus Panel { get; set; } = Attached();

        public Func<bool> Recorded { get; set; } = () => true;

        public bool ClipRecorded => Recorded();

        public bool RealClipBusy { get; set; }

        public Func<Task<SetupClipAnswer>> Clip { get; set; } = () => Task.FromResult(new SetupClipAnswer(true, null));

        public IReadOnlyList<SetupServer> Paired { get; set; } = [Server()];

        public Func<ServerPairing, Task<SetupSiteAnswer>> Site { get; set; } =
            _ => Task.FromResult(SetupSiteAnswer.Reached);

        public int MicrophoneLists { get; private set; }

        public List<string?> Opened { get; } = [];

        public int ClipTests { get; private set; }

        public List<string> Called { get; } = [];

        public IReadOnlyList<Microphone> Microphones()
        {
            MicrophoneLists++;
            return PluggedIn;
        }

        public CancellationToken OpenedWith { get; private set; }

        public Task<bool> MicrophoneHearsAsync(string? microphoneId, CancellationToken ct)
        {
            Opened.Add(microphoneId);
            OpenedWith = ct;
            return Hears();
        }

        public OverlayStatus Overlay() => Panel;

        public Task<SetupClipAnswer> TestClipAsync()
        {
            ClipTests++;
            return Clip();
        }

        public IReadOnlyList<SetupServer> Servers() => Paired;

        public Task<SetupSiteAnswer> AskSiteAsync(ServerPairing pairing, CancellationToken ct)
        {
            Called.Add(pairing.ServerId);
            return Site(pairing);
        }
    }

    private static CompanionAppSnapshot Snapshot(
        LogHealthStatus log = LogHealthStatus.Healthy,
        string? readingFault = null,
        LogSetupResult logSetup = LogSetupResult.Fine,
        ListeningState listening = ListeningState.Listening,
        ClipRecordingState clips = ClipRecordingState.Recording,
        string? microphoneId = null) =>
        CompanionAppSnapshot.Empty with
        {
            LogStatus = log,
            ReadingFault = readingFault,
            LogSetup = logSetup,
            Listening = ListeningStatus.None with
            {
                State = listening,
                Settings = ListeningSettings.Default with { MicrophoneId = microphoneId },
            },
            Clips = ClipsStatus.None with { State = clips },
        };

    private static OverlayStatus Attached() => OverlayStatus.None with { On = true, Attached = true, State = "attached" };

    private static OverlayStatus Waiting(string state) => OverlayStatus.None with { On = true, Attached = false, State = state };

    private static SetupServer Server(string name = "Cats", bool paused = false) => new(
        new ServerPairing(name, new Uri("https://modbot.example/"), "token", "grp_cats"),
        name,
        paused);

    private static Task<SetupResult> Run(CompanionAppSnapshot? snapshot = null, Devices? devices = null, SetupTimeouts? timeouts = null)
        => SetupCheck.RunAsync(snapshot ?? Snapshot(), devices ?? new Devices(), timeouts);

    private static async Task<SetupRow> Row(
        SetupPart part,
        CompanionAppSnapshot? snapshot = null,
        Devices? devices = null,
        SetupTimeouts? timeouts = null)
        => (await Run(snapshot, devices, timeouts)).Rows.Single(r => r.Part == part);

    private static Task<T> Never<T>() => new TaskCompletionSource<T>().Task;

    private static void AssertPasses(SetupRow row)
    {
        Assert.True(row.Outcome is SetupOutcome.Passed, row.Detail);
        Assert.Null(row.Fix);
        Assert.NotEmpty(row.Detail);
    }

    private static void AssertFails(SetupRow row)
    {
        Assert.True(row.Outcome is SetupOutcome.Failed, row.Detail);
        Assert.False(string.IsNullOrWhiteSpace(row.Fix));
        Assert.NotEmpty(row.Detail);
    }

    private static void AssertOff(SetupRow row)
    {
        Assert.True(row.Outcome is SetupOutcome.Off, row.Detail);
        Assert.Null(row.Fix);
        Assert.NotEmpty(row.Detail);
    }

    private static void AssertNotTested(SetupRow row)
    {
        Assert.True(row.Outcome is SetupOutcome.NotTested, row.Detail);
        Assert.Null(row.Fix);
        Assert.NotEmpty(row.Detail);
    }

    [Fact]
    public async Task EveryPartIsListedOnceInTheOrderThePageShowsThem()
    {
        var result = await Run();

        Assert.Equal(
            [SetupPart.Log, SetupPart.Microphone, SetupPart.Clips, SetupPart.Overlay, SetupPart.Site],
            result.Rows.Select(r => r.Part));
    }

    [Fact]
    public async Task AWorkingSetupPassesEveryPart()
    {
        var result = await Run();

        Assert.Equal(5, result.PassedCount);
        Assert.Equal("All 5 passed", result.Summary);
        Assert.All(result.Rows, AssertPasses);
    }

    [Fact]
    public async Task TheLiveChecksAreAllStartedBeforeAnyOfThemAnswers()
    {
        var hears = new TaskCompletionSource<bool>();
        var clip = new TaskCompletionSource<SetupClipAnswer>();
        var site = new TaskCompletionSource<SetupSiteAnswer>();

        var devices = new Devices { Hears = () => hears.Task, Clip = () => clip.Task, Site = _ => site.Task };

        var running = Run(devices: devices);

        Assert.Single(devices.Opened);
        Assert.Equal(1, devices.ClipTests);
        Assert.Single(devices.Called);
        Assert.False(running.IsCompleted);

        hears.SetResult(true);
        clip.SetResult(new SetupClipAnswer(true, null));
        site.SetResult(SetupSiteAnswer.Reached);

        Assert.Equal(5, (await running).PassedCount);
    }

    [Fact]
    public async Task EveryLiveCheckHangingStillAnswers()
    {
        var devices = new Devices
        {
            Hears = Never<bool>,
            Clip = Never<SetupClipAnswer>,
            Site = _ => Never<SetupSiteAnswer>(),
        };

        var result = await Run(devices: devices, timeouts: Short);

        Assert.Equal(3, result.FailedCount);
        Assert.Equal(2, result.PassedCount);
    }

    [Fact]
    public async Task TheLogIsNotTestedWhileVRChatIsNotRunning()
    {
        AssertNotTested(await Row(SetupPart.Log, Snapshot(log: LogHealthStatus.Idle)));
    }

    [Fact]
    public async Task TheLogFailsWhenNoneOfItsLinesAreUnderstood()
    {
        AssertFails(await Row(SetupPart.Log, Snapshot(log: LogHealthStatus.NotUnderstood)));
    }

    [Theory]
    [InlineData(LogSetupResult.LinesNotUnderstood)]
    [InlineData(LogSetupResult.SettingsOff)]
    public async Task TheLogFailsAtOnceWhenVRChatStartedWithoutVerboseLogging(LogSetupResult logSetup)
    {
        // The window's banner warns for this before any status has settled, so the page must too.
        var row = await Row(SetupPart.Log, Snapshot(log: LogHealthStatus.Quiet, logSetup: logSetup));

        AssertFails(row);
        Assert.Contains("verbose logging on", row.Fix);
    }

    [Fact]
    public async Task TheLogPassesOnceALineIsUnderstoodAfterABadFirstLook()
    {
        AssertPasses(await Row(SetupPart.Log, Snapshot(log: LogHealthStatus.Healthy, logSetup: LogSetupResult.SettingsOff)));
    }

    [Fact]
    public async Task TheLogFailsWhenReadingItFailed()
    {
        var row = await Row(SetupPart.Log, Snapshot(readingFault: "IOException: the folder is gone"));

        AssertFails(row);
        Assert.Contains("the folder is gone", row.Detail);
    }

    [Theory]
    [InlineData(ListeningState.Listening)]
    [InlineData(ListeningState.Waiting)]
    [InlineData(ListeningState.NoMicrophone)]
    public async Task TheMicrophonePassesWhenTryingItGetsSound(ListeningState state)
    {
        var devices = new Devices();

        AssertPasses(await Row(SetupPart.Microphone, Snapshot(listening: state), devices));
        Assert.Null(Assert.Single(devices.Opened));
    }

    [Fact]
    public async Task ThePickedMicrophoneIsTheOneTried()
    {
        var devices = new Devices();

        var row = await Row(SetupPart.Microphone, Snapshot(microphoneId: "headset"), devices);

        AssertPasses(row);
        Assert.Contains("Headset microphone", row.Detail);
        Assert.Equal("headset", Assert.Single(devices.Opened));
    }

    [Fact]
    public async Task TheMicrophoneIsOffWhenListeningIsOffAndWindowsIsAskedNothing()
    {
        var devices = new Devices();

        AssertOff(await Row(SetupPart.Microphone, Snapshot(listening: ListeningState.Off), devices));
        Assert.Equal(0, devices.MicrophoneLists);
        Assert.Empty(devices.Opened);
    }

    [Theory]
    [InlineData(ListeningState.NotOnThisMachine)]
    [InlineData(ListeningState.Getting)]
    [InlineData(ListeningState.NoModel)]
    public async Task TheMicrophoneFailsWhenListeningCannotRun(ListeningState state)
    {
        var devices = new Devices();

        AssertFails(await Row(SetupPart.Microphone, Snapshot(listening: state), devices));
        Assert.Empty(devices.Opened);
    }

    [Fact]
    public async Task TheMicrophoneFailsWhenThePickedOneIsUnplugged()
    {
        var devices = new Devices { PluggedIn = [] };

        AssertFails(await Row(SetupPart.Microphone, Snapshot(microphoneId: "headset"), devices));
        Assert.Empty(devices.Opened);
    }

    [Fact]
    public async Task TheMicrophoneFailsWhenItSendsNoSound()
    {
        var row = await Row(SetupPart.Microphone, devices: new Devices { Hears = () => Task.FromResult(false) });

        AssertFails(row);
        Assert.Contains("sent no sound", row.Detail);
    }

    [Fact]
    public async Task TheMicrophoneFailsWhenItCannotBeOpenedAndTheOthersStillAnswer()
    {
        var devices = new Devices
        {
            Hears = () => Task.FromException<bool>(new InvalidOperationException("in use")),
        };

        var result = await Run(devices: devices);

        var row = result.Rows.Single(r => r.Part == SetupPart.Microphone);
        AssertFails(row);
        Assert.Contains("could not be opened", row.Detail);
        Assert.Equal(4, result.PassedCount);
    }

    [Fact]
    public async Task TheMicrophoneFailsWhenTryingItHangs()
    {
        var devices = new Devices { Hears = Never<bool> };

        var row = await Row(SetupPart.Microphone, devices: devices, timeouts: Short);

        AssertFails(row);
        Assert.Contains("sent no sound", row.Detail);

        // The token is what closes the microphone, so the wait must not give up before it fires.
        Assert.True(devices.OpenedWith.IsCancellationRequested);
    }

    [Fact]
    public async Task TheMicrophoneCountsAsOpenUntilTheTryLetsItGoEvenPastTheWait()
    {
        var hears = new TaskCompletionSource<bool>();
        var closed = new TaskCompletionSource();
        var told = new List<bool>();

        await SetupCheck.RunAsync(
            Snapshot(),
            new Devices { Hears = () => hears.Task },
            Short,
            open =>
            {
                told.Add(open);

                if (!open)
                    closed.SetResult();
            });

        Assert.Equal([true], told);

        hears.SetResult(false);
        await closed.Task;

        Assert.Equal([true, false], told);
    }

    [Fact]
    public async Task ClipsAreOffWhenSwitchedOffAndNoTestClipIsMade()
    {
        var devices = new Devices();

        AssertOff(await Row(SetupPart.Clips, Snapshot(clips: ClipRecordingState.Off), devices));
        Assert.Equal(0, devices.ClipTests);
    }

    [Theory]
    [InlineData(ClipRecordingState.NotOnThisMachine)]
    [InlineData(ClipRecordingState.FolderUnusable)]
    [InlineData(ClipRecordingState.Failed)]
    public async Task ClipsFailWhenTheRecorderCannotRun(ClipRecordingState state)
    {
        var devices = new Devices();

        AssertFails(await Row(SetupPart.Clips, Snapshot(clips: state), devices));
        Assert.Equal(0, devices.ClipTests);
    }

    [Fact]
    public async Task ClipsFailOnAPCThatCannotKeepThem()
    {
        var snapshot = Snapshot() with
        {
            Clips = ClipsStatus.None with { State = ClipRecordingState.Recording, Supported = false },
        };

        AssertFails(await Row(SetupPart.Clips, snapshot));
    }

    [Theory]
    [InlineData(ClipRecordingState.Recording)]
    [InlineData(ClipRecordingState.RecordingOlderWay)]
    public async Task ClipsFailWhenNothingIsRecordedWhileRecording(ClipRecordingState state)
    {
        var devices = new Devices { Recorded = () => false };

        var row = await Row(SetupPart.Clips, Snapshot(clips: state), devices, Short);

        AssertFails(row);
        Assert.Contains("Nothing is being recorded", row.Detail);
        Assert.Equal(0, devices.ClipTests);
    }

    [Theory]
    [InlineData(ClipRecordingState.Waiting)]
    [InlineData(ClipRecordingState.NoWindow)]
    public async Task ClipsAreNotTestedWhileThereIsNothingToRecordYet(ClipRecordingState state)
    {
        var devices = new Devices { Recorded = () => false };

        var row = await Row(SetupPart.Clips, Snapshot(clips: state), devices);

        AssertNotTested(row);
        Assert.Equal(0, devices.ClipTests);
    }

    [Fact]
    public async Task ClipsFailWhenTheTestClipFailsAndSayWhy()
    {
        var devices = new Devices { Clip = () => Task.FromResult(new SetupClipAnswer(false, "no picture")) };

        var row = await Row(SetupPart.Clips, devices: devices);

        AssertFails(row);
        Assert.Contains("no picture", row.Detail);
    }

    [Fact]
    public async Task ClipsFailWhenTheTestClipHangs()
    {
        var row = await Row(SetupPart.Clips, devices: new Devices { Clip = Never<SetupClipAnswer> }, timeouts: Short);

        AssertFails(row);
        Assert.Contains("too long", row.Detail);
    }

    [Fact]
    public async Task TheWaitForSomethingRecordedAndTheTestClipShareOneLimit()
    {
        // Something is recorded only once the limit has gone by, so a test that needs any time at
        // all has none left.
        var reads = 0;
        var devices = new Devices
        {
            Recorded = () => ++reads > 2,
            Clip = async () =>
            {
                await Task.Delay(50);
                return new SetupClipAnswer(true, null);
            },
        };

        var row = await Row(SetupPart.Clips, devices: devices, timeouts: Short);

        AssertFails(row);
        Assert.Contains("too long", row.Detail);
        Assert.Equal(1, devices.ClipTests);
    }

    [Fact]
    public async Task ARealClipStoppingTheTestLeavesClipsNotTested()
    {
        var devices = new Devices
        {
            Clip = () => Task.FromResult(new SetupClipAnswer(false, ClipTest.StoppedForRealClip)),
        };

        var row = await Row(SetupPart.Clips, devices: devices);

        AssertNotTested(row);
        Assert.Equal("A clip is recording now.", row.Detail);
    }

    [Fact]
    public async Task NoTestClipIsMadeWhileARealOneIsBeingTaken()
    {
        var devices = new Devices { RealClipBusy = true };

        var row = await Row(SetupPart.Clips, devices: devices);

        AssertNotTested(row);
        Assert.Equal("A clip is recording now.", row.Detail);
        Assert.Equal(0, devices.ClipTests);
    }

    [Fact]
    public async Task APartThatIsNotTestedIsCountedApartAndGetsNoCard()
    {
        var result = await Run(devices: new Devices { RealClipBusy = true });

        Assert.Equal(4, result.PassedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(1, result.NotTestedCount);
        Assert.Equal("4 passed, 1 not tested", result.Summary);

        var card = Assert.Single(result.Cards());
        Assert.Equal(SetupCheck.SummaryCardId, card.Id);
        Assert.Equal("4 passed, 1 not tested", card.Body);
    }

    [Theory]
    [InlineData(new[] { SetupOutcome.Off, SetupOutcome.Off, SetupOutcome.Off }, "All 3 off")]
    [InlineData(new[] { SetupOutcome.NotTested, SetupOutcome.NotTested }, "All 2 not tested")]
    [InlineData(new[] { SetupOutcome.NotTested, SetupOutcome.Off, SetupOutcome.Off }, "1 not tested, 2 off")]
    [InlineData(new[] { SetupOutcome.Passed, SetupOutcome.NotTested, SetupOutcome.Off }, "1 passed, 1 not tested, 1 off")]
    [InlineData(new[] { SetupOutcome.Failed, SetupOutcome.NotTested, SetupOutcome.Passed }, "1 of 3 failed, 1 not tested")]
    public void TheSummaryNamesOnlyTheKindsThereAre(SetupOutcome[] outcomes, string says)
    {
        var rows = outcomes.Select((outcome, i) => new SetupRow(SetupCheck.Parts[i], outcome, "Detail.", null)).ToList();

        Assert.Equal(says, new SetupResult(rows).Summary);
    }

    [Fact]
    public async Task TheOverlayPassesWhenThePanelIsUpInSteamVR()
    {
        AssertPasses(await Row(SetupPart.Overlay));
    }

    [Theory]
    [InlineData("SteamVR not installed")]
    [InlineData("refused")]
    [InlineData("not set up")]
    [InlineData("waiting for SteamVR")]
    public async Task TheOverlayFailsWhenThePanelIsNotUp(string state)
    {
        AssertFails(await Row(SetupPart.Overlay, devices: new Devices { Panel = Waiting(state) }));
    }

    [Fact]
    public async Task TheOverlayIsOffWhenItIsSwitchedOff()
    {
        AssertOff(await Row(SetupPart.Overlay, devices: new Devices { Panel = Attached() with { On = false } }));
    }

    [Fact]
    public async Task TheOverlayFailsWhenItCouldNotStartAndSaysWhy()
    {
        var devices = new Devices { Panel = OverlayStatus.CouldNotStart("No graphics device.") };

        var row = await Row(SetupPart.Overlay, devices: devices);

        AssertFails(row);
        Assert.Contains("No graphics device.", row.Detail);
    }

    [Fact]
    public async Task TheLinkPassesWhenEveryServerAnswers()
    {
        var devices = new Devices { Paired = [Server(), Server("Dogs")] };

        AssertPasses(await Row(SetupPart.Site, devices: devices));
        Assert.Equal(["Cats", "Dogs"], devices.Called);
    }

    [Fact]
    public async Task TheLinkFailsWhenNothingIsPaired()
    {
        AssertFails(await Row(SetupPart.Site, devices: new Devices { Paired = [] }));
    }

    [Theory]
    [InlineData(SetupSiteAnswer.NoNetwork, "No answer from Dogs")]
    [InlineData(SetupSiteAnswer.SignedOut, "Dogs signed this device out")]
    [InlineData(SetupSiteAnswer.TooOld, "Dogs needs a newer Modbot")]
    [InlineData(SetupSiteAnswer.SiteError, "Dogs answered with an error")]
    public async Task TheLinkFailsWhenAServerDoesNotTakeTheCallAndNamesIt(SetupSiteAnswer answer, string says)
    {
        var devices = new Devices
        {
            Paired = [Server(), Server("Dogs")],
            Site = pairing => Task.FromResult(pairing.ServerId == "Dogs" ? answer : SetupSiteAnswer.Reached),
        };

        var row = await Row(SetupPart.Site, devices: devices);

        AssertFails(row);
        Assert.Contains(says, row.Detail);
        Assert.DoesNotContain("Cats", row.Detail);
    }

    [Fact]
    public async Task TheLinkFailsWhenTheCallHangs()
    {
        var devices = new Devices { Site = _ => Never<SetupSiteAnswer>() };

        var row = await Row(SetupPart.Site, devices: devices, timeouts: Short);

        AssertFails(row);
        Assert.Contains("No answer from Cats", row.Detail);
    }

    [Fact]
    public async Task APausedServerIsNotCalled()
    {
        var devices = new Devices { Paired = [Server(), Server("Dogs", paused: true)] };

        AssertPasses(await Row(SetupPart.Site, devices: devices));
        Assert.Equal(["Cats"], devices.Called);
    }

    [Fact]
    public async Task TheLinkIsOffWhenEveryServerIsPaused()
    {
        var devices = new Devices { Paired = [Server(paused: true), Server("Dogs", paused: true)] };

        AssertOff(await Row(SetupPart.Site, devices: devices));
        Assert.Empty(devices.Called);
    }

    [Fact]
    public async Task WhenEverythingPassesTheHeadsetGetsOnlyTheSummary()
    {
        var cards = (await Run()).Cards();

        var card = Assert.Single(cards);
        Assert.Equal(SetupCheck.SummaryCardId, card.Id);
        Assert.Equal("All 5 passed", card.Body);
    }

    [Fact]
    public async Task PartsThatAreOffAreCountedApartAndGetNoCard()
    {
        var result = await Run(Snapshot(listening: ListeningState.Off, clips: ClipRecordingState.Off));

        Assert.Equal("3 passed, 2 off", result.Summary);
        Assert.Equal(SetupCheck.SummaryCardId, Assert.Single(result.Cards()).Id);
    }

    [Fact]
    public async Task WhenPartsFailTheHeadsetGetsACardForEachAndASummaryNamingThem()
    {
        var devices = new Devices { Hears = () => Task.FromResult(false), Panel = Waiting("refused") };

        var cards = (await Run(devices: devices)).Cards();

        Assert.Equal(3, cards.Count);
        Assert.Contains(cards, c => c.Id == SetupCheck.CardId(SetupPart.Microphone));
        Assert.Contains(cards, c => c.Id == SetupCheck.CardId(SetupPart.Overlay));

        var summary = cards[^1];
        Assert.Equal(SetupCheck.SummaryCardId, summary.Id);
        Assert.Equal("2 of 5 failed", summary.Body);
        Assert.Contains("Microphone", summary.Detail);
        Assert.Contains("Overlay", summary.Detail);
    }

    [Fact]
    public async Task EveryCardIdIsUniqueAndTheCardsOnlyUseKnownIds()
    {
        var ids = SetupCheck.CardIds().ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        var snapshot = Snapshot(
            log: LogHealthStatus.NotUnderstood,
            listening: ListeningState.NoModel,
            clips: ClipRecordingState.FolderUnusable);

        var cards = (await Run(snapshot, new Devices { Panel = Waiting("refused"), Paired = [] })).Cards();

        Assert.Equal(6, cards.Count);
        Assert.All(cards, c => Assert.Contains(c.Id, ids));
        Assert.Equal(cards.Count, cards.Select(c => c.Id).Distinct().Count());
    }
}
