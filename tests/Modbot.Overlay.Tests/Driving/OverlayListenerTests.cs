using Modbot.Companion.Ingest;
using Modbot.Companion.Instances;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Driving;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Views;
using Modbot.Shared.HeadsUps;
using Modbot.TestSupport;

namespace Modbot.Overlay.Tests.Driving;

/// <summary>
/// What the loop tells somebody other than the panel — the companion's voice — and that it tells
/// them exactly what the panel shows: an alert that became a card, a token that was rejected, and
/// nothing the loop itself dropped.
/// </summary>
public class OverlayListenerTests
{
    private const string Group = "grp_cats";
    private const string Instance = "39911";

    private sealed class Heard : IOverlayListener
    {
        public List<string> Alerts { get; } = [];

        public List<string> Rejections { get; } = [];

        public void AlertShown(FlaggedJoinAlert alert) => Alerts.Add(alert.SubjectId);

        public void TokenRejected(string label) => Rejections.Add(label);

        public int HelpCalls { get; private set; }

        public void HelpAsked() => HelpCalls++;
    }

    private sealed class Sender : IHeadsUpClient
    {
        public HeadsUpSent Answer { get; set; } = new(HeadsUpSendOutcome.Done);

        public Task<HeadsUpSent> PlaceAsync(ServerPairing pairing, string instanceId, string? worldId, HeadsUpDraft draft, CancellationToken cancellationToken)
            => Task.FromResult(Answer);

        public Task<HeadsUpSent> ClearAsync(ServerPairing pairing, string id, CancellationToken cancellationToken)
            => Task.FromResult(Answer);
    }

    private sealed class QuietPresenter : IOverlayPresenter
    {
        public bool Update(OverlayScreen screen) => false;

        public void Show() { }

        public void Hide() { }
    }

    private sealed class ScriptedReads : IOverlayReadClient
    {
        public Queue<ReadResult<InstanceContext>> Contexts { get; } = new();

        /// <summary>Live updates by long polling: the driver is built without a socket here.</summary>
        public Queue<ReadResult<LivePollPage>> Live { get; } = new();

        public Task<ReadResult<InstanceContext>> GetContextAsync(ServerPairing pairing, string instanceId, string? worldId, CancellationToken cancellationToken)
            => Task.FromResult(Contexts.Count > 0 ? Contexts.Dequeue() : new ReadResult<InstanceContext>(ReadOutcome.Unreachable));

        public Task<ReadResult<LivePollPage>> PollLiveAsync(ServerPairing pairing, string instanceId, string? worldId, string? after, int waitSeconds, CancellationToken cancellationToken)
            => Task.FromResult(Live.Count > 0
                ? Live.Dequeue()
                : new ReadResult<LivePollPage>(ReadOutcome.NothingWaiting, Elapsed: TimeSpan.FromSeconds(waitSeconds)));

        public Task<ReadResult<UserSummary>> GetUserAsync(ServerPairing pairing, string subjectId, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private static InstanceLocation Location(string instance = Instance)
    {
        Assert.True(InstanceLocation.TryParse($"wrld_4b34:{instance}~group({Group})~groupAccessType(members)~region(use)", out var location));
        return location;
    }

    /// <summary>A flagged join, as the live stream sends it.</summary>
    private static LiveEvent Alert(string subject, string instance = Instance) => new(
        $"alert-{subject}", $"alert-{subject}", LiveEventKinds.FlaggedJoin,
        new DateTimeOffset(2026, 9, 12, 20, 0, 0, TimeSpan.Zero), instance,
        new LivePerson(subject, "Trouble", null, RosterStanding.Flagged, 2, ["2 prior actions"]),
        true, "2 prior actions", false);

    private static ReadResult<LivePollPage> Page(params LiveEvent[] events)
        => new(ReadOutcome.Fetched, new LivePollPage(events, events[^1].Cursor, false), TimeSpan.FromSeconds(1));

    private static (OverlayDriver Driver, ScriptedReads Reads, Heard Heard, FakeClock Clock) Build()
    {
        var clock = new FakeClock();
        var reads = new ScriptedReads();
        var heard = new Heard();
        var driver = new OverlayDriver(new QuietPresenter(), reads, clock, heard);

        driver.Add(new ServerPairing("cats", new Uri("https://cats.example"), "token", Group), "Cat Lounge");
        driver.EnteredInstance(Location());
        reads.Contexts.Enqueue(new ReadResult<InstanceContext>(ReadOutcome.Fetched, new InstanceContext(Instance, [])));

        return (driver, reads, heard, clock);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnAlertThatBecomesACardIsPassedOn()
    {
        var (driver, reads, heard, _) = Build();
        reads.Live.Enqueue(Page(Alert("usr_flag")));

        await driver.TickAsync(Ct);
        await driver.TickAsync(Ct);

        Assert.Equal(["usr_flag"], heard.Alerts);
    }

    [Fact]
    public async Task AnAlertTheLoopDropsIsNotPassedOn()
    {
        // Not this instance, or the same person again within the cooldown: no card, so no word.
        var (driver, reads, heard, _) = Build();
        reads.Live.Enqueue(Page(Alert("usr_elsewhere", instance: "11111")));
        reads.Live.Enqueue(Page(Alert("usr_flag")));
        reads.Live.Enqueue(Page(Alert("usr_flag")));

        for (var i = 0; i < 8; i++)
            await driver.TickAsync(Ct);

        Assert.Equal(["usr_flag"], heard.Alerts);
    }

    [Fact]
    public async Task ARejectedTokenIsPassedOnOnce()
    {
        var (driver, reads, heard, _) = Build();
        reads.Contexts.Clear();
        reads.Contexts.Enqueue(new ReadResult<InstanceContext>(ReadOutcome.Unauthorised));
        reads.Live.Enqueue(new ReadResult<LivePollPage>(ReadOutcome.Unauthorised));

        for (var i = 0; i < 4; i++)
            await driver.TickAsync(Ct);

        Assert.Equal(["Cat Lounge"], heard.Rejections);
    }

    private static async Task<(OverlayDriver Driver, Heard Heard, Sender Sender)> BuildForHelp()
    {
        var clock = new FakeClock();
        var reads = new ScriptedReads();
        var heard = new Heard();
        var sender = new Sender();
        var driver = new OverlayDriver(new QuietPresenter(), reads, clock, heard, headsUps: sender);

        driver.Add(new ServerPairing("cats", new Uri("https://cats.example"), "token", Group), "Cat Lounge");
        driver.EnteredInstance(Location());
        reads.Contexts.Enqueue(new ReadResult<InstanceContext>(
            ReadOutcome.Fetched,
            new InstanceContext(Instance, [new RosterMember("usr_Kai", "Kai", RosterStanding.Member, 0, [])])));
        await driver.TickAsync(Ct);

        return (driver, heard, sender);
    }

    [Fact]
    public async Task TheModeratorsOwnAskForHelpIsPassedOn()
    {
        var (driver, heard, _) = await BuildForHelp();

        driver.Tap(new OverlayTarget.AddHeadsUp("usr_Kai"));
        driver.Tap(new OverlayTarget.HeadsUpKindPick(HeadsUpKind.AskForHelp));
        driver.Tap(new OverlayTarget.HeadsUpPlacePick("Bar"));
        await driver.PlaceHeadsUpAsync();

        Assert.Equal(1, heard.HelpCalls);
    }

    [Fact]
    public async Task OtherHeadsUpsAndRefusedOnesAreNotPassedOnAsHelp()
    {
        var (driver, heard, sender) = await BuildForHelp();

        // A message, placed and taken.
        driver.Tap(new OverlayTarget.AddHeadsUp("usr_Kai"));
        driver.SetHeadsUpText("hello there");
        await driver.PlaceHeadsUpAsync();

        // An Ask for help the server refused.
        sender.Answer = new HeadsUpSent(HeadsUpSendOutcome.Refused, "No.");
        driver.Tap(new OverlayTarget.AddHeadsUp("usr_Kai"));
        driver.Tap(new OverlayTarget.HeadsUpKindPick(HeadsUpKind.AskForHelp));
        driver.Tap(new OverlayTarget.HeadsUpPlacePick("Bar"));
        await driver.PlaceHeadsUpAsync();

        Assert.Equal(0, heard.HelpCalls);
    }

    [Fact]
    public async Task ATeammatesAskForHelpOnTheRosterIsNotPassedOnAsHelp()
    {
        // Only placing one from this panel is the moderator's own; one that arrives with the
        // roster, placed by somebody else, is never reported to the listener.
        var clock = new FakeClock();
        var reads = new ScriptedReads();
        var heard = new Heard();
        var driver = new OverlayDriver(new QuietPresenter(), reads, clock, heard, headsUps: new Sender());
        driver.Add(new ServerPairing("cats", new Uri("https://cats.example"), "token", Group), "Cat Lounge");
        driver.EnteredInstance(Location());
        reads.Contexts.Enqueue(new ReadResult<InstanceContext>(
            ReadOutcome.Fetched,
            new InstanceContext(
                Instance,
                [],
                [new HeadsUp("a", "ask_for_help", null, null, "need backup", "Bar", "Mira", DateTimeOffset.UnixEpoch)])));

        await driver.TickAsync(Ct);
        await driver.TickAsync(Ct);

        Assert.Equal(0, heard.HelpCalls);
    }

    [Fact]
    public async Task NoListenerIsFine()
    {
        var clock = new FakeClock();
        var reads = new ScriptedReads();
        var driver = new OverlayDriver(new QuietPresenter(), reads, clock);
        driver.Add(new ServerPairing("cats", new Uri("https://cats.example"), "token", Group), "Cat Lounge");
        driver.EnteredInstance(Location());
        reads.Live.Enqueue(Page(Alert("usr_flag")));

        await driver.TickAsync(Ct);
        var tick = await driver.TickAsync(Ct);

        Assert.True(tick.AlertShown);
    }
}
