using Modbot.Companion.Clips;
using Modbot.Companion.Ingest;
using Modbot.Companion.Listening;
using Modbot.Companion.LogReading;
using Modbot.Companion.Pipeline;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.Tests.Presentation;

/// <summary>
/// The Check my setup page's rules: each of the five parts passes and fails, a failure always says
/// how to fix it, and the headset cards sum the result up.
/// </summary>
public class SetupCheckTests
{
    private static CompanionAppSnapshot Snapshot(
        LogHealthStatus log = LogHealthStatus.Healthy,
        string? readingFault = null,
        LogSetupResult logSetup = LogSetupResult.Fine,
        ListeningState listening = ListeningState.Listening,
        ClipRecordingState clips = ClipRecordingState.Recording,
        OverlayStatus? overlay = null,
        IReadOnlyList<ServerRow>? servers = null) =>
        CompanionAppSnapshot.Empty with
        {
            LogStatus = log,
            ReadingFault = readingFault,
            LogSetup = logSetup,
            Listening = ListeningStatus.None with { State = listening },
            Clips = ClipsStatus.None with { State = clips },
            Overlay = overlay ?? Attached(),
            Servers = servers ?? [Server()],
        };

    private static OverlayStatus Attached() => OverlayStatus.None with { On = true, Attached = true, State = "attached" };

    private static OverlayStatus Waiting(string state) => OverlayStatus.None with { On = true, Attached = false, State = state };

    private static ServerRow Server(ConnectionState state = ConnectionState.Healthy, string live = "Live", string name = "Cats") => new(
        "cats",
        "https://modbot.example/",
        "grp_cats",
        name,
        null,
        state,
        state is ConnectionState.Paused,
        0,
        12,
        3,
        "Up to date.",
        live);

    private static SetupRow Row(CompanionAppSnapshot snapshot, SetupPart part) =>
        SetupCheck.Run(snapshot).Rows.Single(r => r.Part == part);

    private static void AssertPasses(SetupRow row)
    {
        Assert.True(row.Passed, row.Detail);
        Assert.Null(row.Fix);
        Assert.NotEmpty(row.Detail);
    }

    private static void AssertFails(SetupRow row)
    {
        Assert.False(row.Passed, row.Detail);
        Assert.False(string.IsNullOrWhiteSpace(row.Fix));
        Assert.NotEmpty(row.Detail);
    }

    [Fact]
    public void EveryPartIsListedOnceInTheOrderThePageShowsThem()
    {
        var result = SetupCheck.Run(Snapshot());

        Assert.Equal(
            [SetupPart.Log, SetupPart.Microphone, SetupPart.Clips, SetupPart.Overlay, SetupPart.Site],
            result.Rows.Select(r => r.Part));
    }

    [Fact]
    public void AWorkingSetupPassesEveryPart()
    {
        var result = SetupCheck.Run(Snapshot());

        Assert.True(result.AllPassed);
        Assert.Equal(5, result.PassedCount);
        Assert.All(result.Rows, AssertPasses);
    }

    [Fact]
    public void TheLogPassesWhileVRChatIsNotRunning()
    {
        AssertPasses(Row(Snapshot(log: LogHealthStatus.Idle), SetupPart.Log));
    }

    [Fact]
    public void TheLogFailsWhenNoneOfItsLinesAreUnderstood()
    {
        AssertFails(Row(Snapshot(log: LogHealthStatus.NotUnderstood), SetupPart.Log));
    }

    [Theory]
    [InlineData(LogSetupResult.LinesNotUnderstood)]
    [InlineData(LogSetupResult.SettingsOff)]
    public void TheLogFailsAtOnceWhenVRChatStartedWithoutTheLoggingFlags(LogSetupResult logSetup)
    {
        // The window's banner warns for this before any status has settled, so the page must too.
        var row = Row(Snapshot(log: LogHealthStatus.Quiet, logSetup: logSetup), SetupPart.Log);

        AssertFails(row);
        Assert.Contains("verbose logging flags", row.Fix);
    }

    [Fact]
    public void TheLogPassesOnceALineIsUnderstoodAfterABadFirstLook()
    {
        AssertPasses(Row(Snapshot(log: LogHealthStatus.Healthy, logSetup: LogSetupResult.SettingsOff), SetupPart.Log));
    }

    [Fact]
    public void TheLogFailsWhenReadingItFailed()
    {
        var row = Row(Snapshot(readingFault: "IOException: the folder is gone"), SetupPart.Log);

        AssertFails(row);
        Assert.Contains("the folder is gone", row.Detail);
    }

    [Theory]
    [InlineData(ListeningState.Listening)]
    [InlineData(ListeningState.Waiting)]
    public void TheMicrophonePassesWhenItIsOpenOrWaitingForVRChat(ListeningState state)
    {
        AssertPasses(Row(Snapshot(listening: state), SetupPart.Microphone));
    }

    [Theory]
    [InlineData(ListeningState.Off)]
    [InlineData(ListeningState.NotOnThisMachine)]
    [InlineData(ListeningState.Getting)]
    [InlineData(ListeningState.NoModel)]
    [InlineData(ListeningState.NoMicrophone)]
    public void TheMicrophoneFailsWhenListeningCannotRun(ListeningState state)
    {
        AssertFails(Row(Snapshot(listening: state), SetupPart.Microphone));
    }

    [Fact]
    public void TheMicrophoneFailsWhenThePickedOneIsUnplugged()
    {
        var snapshot = Snapshot() with
        {
            Listening = ListeningStatus.None with { State = ListeningState.Listening, MicrophoneMissing = true },
        };

        AssertFails(Row(snapshot, SetupPart.Microphone));
    }

    [Theory]
    [InlineData(ClipRecordingState.Recording)]
    [InlineData(ClipRecordingState.Waiting)]
    public void ClipsPassWhenTheLastMinutesAreKeptOrWaitingForVRChat(ClipRecordingState state)
    {
        AssertPasses(Row(Snapshot(clips: state), SetupPart.Clips));
    }

    [Theory]
    [InlineData(ClipRecordingState.Off)]
    [InlineData(ClipRecordingState.NotOnThisMachine)]
    [InlineData(ClipRecordingState.FolderUnusable)]
    [InlineData(ClipRecordingState.NoWindow)]
    [InlineData(ClipRecordingState.NothingRecordedYet)]
    public void ClipsFailWhenNothingIsBeingKept(ClipRecordingState state)
    {
        AssertFails(Row(Snapshot(clips: state), SetupPart.Clips));
    }

    [Fact]
    public void ClipsFailOnAPCThatCannotKeepThem()
    {
        var snapshot = Snapshot() with
        {
            Clips = ClipsStatus.None with { State = ClipRecordingState.Recording, Supported = false },
        };

        AssertFails(Row(snapshot, SetupPart.Clips));
    }

    [Fact]
    public void TheOverlayPassesWhenThePanelIsUpInSteamVR()
    {
        AssertPasses(Row(Snapshot(overlay: Attached()), SetupPart.Overlay));
    }

    [Theory]
    [InlineData("SteamVR not installed")]
    [InlineData("refused")]
    [InlineData("not set up")]
    [InlineData("waiting for SteamVR")]
    public void TheOverlayFailsWhenThePanelIsNotUp(string state)
    {
        AssertFails(Row(Snapshot(overlay: Waiting(state)), SetupPart.Overlay));
    }

    [Fact]
    public void TheOverlayFailsWhenItIsSwitchedOffAndSaysWhereTheSwitchIs()
    {
        var row = Row(Snapshot(overlay: Attached() with { On = false }), SetupPart.Overlay);

        AssertFails(row);
        Assert.Contains("Overlay page", row.Fix);
    }

    [Fact]
    public void TheOverlayFailsWhenItCouldNotStartAndSaysWhy()
    {
        var row = Row(Snapshot(overlay: OverlayStatus.CouldNotStart("No graphics device.")), SetupPart.Overlay);

        AssertFails(row);
        Assert.Contains("No graphics device.", row.Detail);
    }

    [Fact]
    public void TheLinkPassesWhenEveryServerIsHealthy()
    {
        AssertPasses(Row(Snapshot(servers: [Server(), Server(name: "Dogs")]), SetupPart.Site));
    }

    [Fact]
    public void TheLinkFailsWhenNothingIsPaired()
    {
        AssertFails(Row(Snapshot(servers: []), SetupPart.Site));
    }

    [Theory]
    [InlineData(ConnectionState.Waiting)]
    [InlineData(ConnectionState.Paused)]
    [InlineData(ConnectionState.Stopped)]
    [InlineData(ConnectionState.NeedsRenegotiation)]
    public void TheLinkFailsWhenAServerIsNotHealthyAndNamesIt(ConnectionState state)
    {
        var row = Row(Snapshot(servers: [Server(), Server(state, name: "Dogs")]), SetupPart.Site);

        AssertFails(row);
        Assert.Contains("Dogs", row.Detail);
        Assert.DoesNotContain("Cats", row.Detail);
    }

    [Fact]
    public void TheLinkFailsWhenTheLiveLinkHasStopped()
    {
        AssertFails(Row(Snapshot(servers: [Server(live: "Stopped")]), SetupPart.Site));
    }

    [Fact]
    public void WhenEverythingPassesTheHeadsetGetsOnlyTheSummary()
    {
        var cards = SetupCheck.Run(Snapshot()).Cards();

        var card = Assert.Single(cards);
        Assert.Equal(SetupCheck.SummaryCardId, card.Id);
        Assert.Equal("All 5 passed", card.Body);
    }

    [Fact]
    public void WhenPartsFailTheHeadsetGetsACardForEachAndASummaryNamingThem()
    {
        var snapshot = Snapshot(listening: ListeningState.Off, overlay: Waiting("refused"));

        var cards = SetupCheck.Run(snapshot).Cards();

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
    public void EveryCardIdIsUniqueAndTheCardsOnlyUseKnownIds()
    {
        var ids = SetupCheck.CardIds().ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        var everythingFails = Snapshot(
            log: LogHealthStatus.NotUnderstood,
            listening: ListeningState.Off,
            clips: ClipRecordingState.Off,
            overlay: Waiting("refused"),
            servers: []);

        var cards = SetupCheck.Run(everythingFails).Cards();

        Assert.Equal(6, cards.Count);
        Assert.All(cards, c => Assert.Contains(c.Id, ids));
        Assert.Equal(cards.Count, cards.Select(c => c.Id).Distinct().Count());
    }
}
