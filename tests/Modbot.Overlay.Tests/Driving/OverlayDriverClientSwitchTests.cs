using System.Threading.Channels;
using Modbot.Companion.Ingest;
using Modbot.Companion.Instances;
using Modbot.Companion.Overlay;
using Modbot.Companion.Pipeline;
using Modbot.Overlay.Driving;
using Modbot.Overlay.Views;
using Modbot.TestSupport;

namespace Modbot.Overlay.Tests.Driving;

/// <summary>
/// What is kept and what is cleared when the panel goes from one instance to another, with one VRChat
/// client running and with two.
/// </summary>
public class OverlayDriverClientSwitchTests
{
    private const string World = "wrld_4b34";
    private const string Main = "output_log_main.txt";
    private const string Second = "output_log_second.txt";

    private sealed class RecordingPresenter : IOverlayPresenter
    {
        public OverlayScreen Last { get; private set; } = OverlayScreen.Idle;

        public bool Update(OverlayScreen screen)
        {
            Last = screen;
            return true;
        }

        public void Show()
        {
        }

        public void Hide()
        {
        }
    }

    private sealed class Reads : IOverlayReadClient
    {
        public Dictionary<string, string[]> Rosters { get; } = [];

        public TaskCompletionSource<ReadResult<UserSummary>>? User { get; set; }

        public Queue<ReadResult<LivePollPage>> Live { get; } = new();

        public Task<ReadResult<InstanceContext>> GetContextAsync(ServerPairing pairing, string instanceId, string? worldId, CancellationToken cancellationToken)
            => Task.FromResult(Rosters.TryGetValue(instanceId, out var names)
                ? new ReadResult<InstanceContext>(
                    ReadOutcome.Fetched,
                    new InstanceContext(instanceId, [.. names.Select(name => new RosterMember("usr_" + name, name, RosterStanding.Ordinary, 0, []))]))
                : new ReadResult<InstanceContext>(ReadOutcome.Unreachable));

        public Task<ReadResult<LivePollPage>> PollLiveAsync(ServerPairing pairing, string instanceId, string? worldId, string? after, int waitSeconds, CancellationToken cancellationToken)
            => Task.FromResult(Live.Count > 0 ? Live.Dequeue() : new ReadResult<LivePollPage>(ReadOutcome.NothingWaiting, Elapsed: TimeSpan.FromSeconds(waitSeconds)));

        public Task<ReadResult<UserSummary>> GetUserAsync(ServerPairing pairing, string subjectId, CancellationToken cancellationToken)
            => User?.Task ?? Task.FromResult(new ReadResult<UserSummary>(ReadOutcome.Unreachable));
    }

    private sealed record Setup(OverlayDriver Driver, RecordingPresenter Presenter, Reads Reads, FakeClock Clock, PopUps PopUps)
    {
        public async Task<OverlayScreen> Tick()
        {
            await Driver.TickAsync(TestContext.Current.CancellationToken);
            return Presenter.Last;
        }
    }

    /// <summary>A live socket the test writes to. It also stands in for the factory.</summary>
    private sealed class Socket : ILiveSocket, ILiveSocketFactory
    {
        private readonly Channel<LiveSocketMessage> _messages = Channel.CreateUnbounded<LiveSocketMessage>();
        private int _asked;

        public Task<LiveConnect> ConnectAsync(ServerPairing pairing, string? instanceId, string? worldId, string? after, CancellationToken cancellationToken)
            => Task.FromResult(new LiveConnect(LiveConnectOutcome.Connected, this));

        public async Task<LiveSocketMessage?> ReceiveAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _asked);
            return await _messages.Reader.ReadAsync(cancellationToken);
        }

        public Task SubscribeAsync(string instanceId, string? worldId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task CloseAsync() => Task.CompletedTask;

        public void Dispose()
        {
        }

        /// <summary>Sends one event, and returns once the link has queued it and asked for the next.</summary>
        public async Task Send(LiveEvent @event)
        {
            var before = Volatile.Read(ref _asked);
            _messages.Writer.TryWrite(new LiveSocketMessage("event", @event));

            while (Volatile.Read(ref _asked) == before)
                await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private static Setup Build(ILiveSocketFactory? sockets = null)
    {
        var presenter = new RecordingPresenter();
        var reads = new Reads();
        var clock = new FakeClock();
        var popUps = new PopUps(clock);
        var driver = new OverlayDriver(presenter, reads, clock, sockets: sockets, popUps: popUps);
        driver.Add(new ServerPairing("cats", new Uri("https://cats.example"), "token", "grp_cats"), "Cat Lounge");

        return new Setup(driver, presenter, reads, clock, popUps);
    }

    private static InstanceLocation Location(string instance, bool synced = true)
    {
        var group = synced ? "~group(grp_cats)" : string.Empty;
        Assert.True(InstanceLocation.TryParse($"{World}:{instance}{group}~region(use)", out var location));
        return location;
    }

    private static RunningClient Client(string logFile, InstanceLocation instance, params string[] people)
        => new(
            logFile,
            instance,
            "World " + instance.InstanceId,
            [.. people.Select(name => "usr_" + name)],
            [.. people.Select(name => new PersonHere("usr_" + name, name, null))],
            new Dictionary<string, DateTime?>(),
            "usr_" + logFile,
            logFile,
            logFile == Main);

    private static LiveEvent Joined(string name, DateTimeOffset at)
        => new(
            "row-" + name,
            string.Empty,
            LiveEventKinds.PersonJoined,
            at,
            null,
            new LivePerson("usr_" + name, name, null, RosterStanding.Ordinary, 0, []),
            Flagged: false,
            Reason: null,
            ByThisDevice: false);

    private static IEnumerable<string?> Rows(OverlayScreen screen)
        => screen.Events!.Select(e => e.Person?.DisplayName);

    private static IEnumerable<string?> Left(OverlayScreen screen)
        => (screen.Left ?? []).Select(l => l.Member.DisplayName);

    private static void ShowCard(PopUps popUps)
        => popUps.Show(new PopUp("card", "Heading", "Body", null, PopUpTone.Plain));

    [Fact]
    public async Task SwitchingBetweenLiveInstancesKeepsPopUps()
    {
        var setup = Build();
        RunningClient[] clients = [Client(Main, Location("1")), Client(Second, Location("2"))];
        setup.Driver.FollowClients(clients);
        ShowCard(setup.PopUps);

        setup.Driver.ChooseInstance(Second);

        Assert.Contains(setup.PopUps.Current(), p => p.Id == "card");

        // The shown client moving while the other stays in an instance keeps them too.
        setup.Driver.FollowClients([clients[0], Client(Second, Location("3"))]);
        await setup.Tick();

        Assert.Contains(setup.PopUps.Current(), p => p.Id == "card");
    }

    [Fact]
    public void OneClientMovingClearsPopUps()
    {
        var setup = Build();
        setup.Driver.FollowClients([Client(Main, Location("1"))]);
        ShowCard(setup.PopUps);

        setup.Driver.FollowClients([Client(Main, Location("2"))]);

        Assert.Empty(setup.PopUps.Current());
    }

    [Fact]
    public async Task EachLiveInstanceKeepsItsOwnRowsAndRecentlyLeft()
    {
        var setup = Build();
        setup.Reads.Rosters["1"] = ["Jo", "Ann"];
        setup.Reads.Rosters["2"] = ["Kai"];
        setup.Driver.FollowClients([Client(Main, Location("1")), Client(Second, Location("2"))]);
        await setup.Tick();

        Assert.True(setup.Driver.TakeTestEvent(Joined("Jo", setup.Clock.UtcNow)));

        setup.Reads.Rosters["1"] = ["Jo"];
        setup.Clock.Advance(OverlayDriver.ContextRefreshInterval);
        var first = await setup.Tick();

        Assert.Equal(["Jo"], Rows(first));
        Assert.Equal(["Ann"], Left(first));

        setup.Driver.ChooseInstance(Second);
        var second = await setup.Tick();

        Assert.Empty(second.Events!);
        Assert.Empty(Left(second));

        Assert.True(setup.Driver.TakeTestEvent(Joined("Kai", setup.Clock.UtcNow)));
        Assert.Equal(["Kai"], Rows(await setup.Tick()));

        setup.Driver.ChooseInstance(Main);
        var back = await setup.Tick();

        Assert.Equal(["Jo"], Rows(back));
        Assert.Equal(["Ann"], Left(back));
    }

    [Fact]
    public async Task OneClientMovingAndComingBackStartsClean()
    {
        var setup = Build();
        setup.Reads.Rosters["1"] = ["Jo", "Ann"];
        setup.Reads.Rosters["2"] = ["Kai"];
        setup.Driver.FollowClients([Client(Main, Location("1"))]);
        await setup.Tick();
        setup.Driver.TakeTestEvent(Joined("Jo", setup.Clock.UtcNow));

        setup.Driver.FollowClients([Client(Main, Location("2"))]);
        var moved = await setup.Tick();

        Assert.Empty(moved.Events!);
        Assert.Empty(Left(moved));

        setup.Reads.Rosters["1"] = ["Jo"];
        setup.Driver.FollowClients([Client(Main, Location("1"))]);
        var back = await setup.Tick();

        Assert.Empty(back.Events!);
        Assert.Empty(Left(back));
    }

    [Fact]
    public async Task AnInstanceNotShownAndNotSyncedStillNotesWhoLeft()
    {
        var setup = Build();
        var main = Client(Main, Location("1", synced: false), "Jo");
        setup.Driver.FollowClients([main, Client(Second, Location("2", synced: false), "Kai", "Lou")]);
        await setup.Tick();

        setup.Driver.FollowClients([main, Client(Second, Location("2", synced: false), "Kai")]);
        Assert.Empty(Left(await setup.Tick()));

        setup.Driver.ChooseInstance(Second);

        Assert.Equal(["Lou"], Left(await setup.Tick()));
    }

    [Fact]
    public async Task AListOfWhoWasHereLongAgoMakesNobodyJustLeft()
    {
        var setup = Build();
        setup.Reads.Rosters["1"] = ["Jo", "Ann"];
        setup.Reads.Rosters["2"] = ["Kai"];
        setup.Driver.FollowClients([Client(Main, Location("1")), Client(Second, Location("2"))]);
        await setup.Tick();

        setup.Driver.ChooseInstance(Second);
        await setup.Tick();

        setup.Reads.Rosters["1"] = ["Jo"];
        setup.Clock.Advance(RecentLeavers.Stay + TimeSpan.FromSeconds(1));
        setup.Driver.ChooseInstance(Main);

        Assert.Empty(Left(await setup.Tick()));
    }

    private static LiveEvent Flagged(string name, string instance, DateTimeOffset at)
        => Joined(name, at) with
        {
            Kind = LiveEventKinds.FlaggedJoin,
            InstanceId = instance,
            WorldId = World,
            Flagged = true,
        };

    private static async Task<OverlayScreen> Hear(Setup setup, params LiveEvent[] events)
    {
        setup.Reads.Live.Enqueue(new ReadResult<LivePollPage>(ReadOutcome.Fetched, new LivePollPage(events, "next", false)));

        // The first tick starts the poll, the second takes its answer.
        await setup.Tick();
        return await setup.Tick();
    }

    [Fact]
    public async Task AfterSwitchingBackWhatHappenedInBetweenIsListedAndRaisesNothing()
    {
        var setup = Build();
        setup.Reads.Rosters["1"] = ["Jo"];
        setup.Driver.FollowClients([Client(Main, Location("1")), Client(Second, Location("2", synced: false))]);
        await setup.Tick();
        setup.Driver.ChooseInstance(Second);
        await setup.Tick();

        var then = setup.Clock.UtcNow;
        setup.Clock.Advance(TimeSpan.FromMinutes(20));
        setup.Driver.ChooseInstance(Main);
        var back = await Hear(setup, Flagged("Jo", "1", then));

        Assert.Equal(["Jo"], Rows(back));
        Assert.Null(back.Alert);
        Assert.Empty(setup.PopUps.Current());

        // The same person rejoining now is news.
        var live = await Hear(setup, Flagged("Jo", "1", setup.Clock.UtcNow) with { Id = "row-again" });

        Assert.NotNull(live.Alert);
        Assert.Single(setup.PopUps.Current());
    }

    [Fact]
    public async Task OneClientStillGetsACardForWhatItsLinkCatchesUpOn()
    {
        var setup = Build();
        setup.Driver.FollowClients([Client(Main, Location("1"))]);
        await setup.Tick();

        var screen = await Hear(setup, Flagged("Jo", "1", setup.Clock.UtcNow - TimeSpan.FromMinutes(20)));

        Assert.NotNull(screen.Alert);
    }

    private static LiveEvent Moderation(string id, DateTimeOffset at, string? instance = null)
        => new(
            id,
            id,
            "fact",
            at,
            instance,
            null,
            Flagged: false,
            Reason: null,
            ByThisDevice: false,
            WorldId: instance is null ? null : World,
            Sentence: "Kai joined the group.",
            Origin: "VRChat");

    private static async Task<(Setup Setup, Socket Socket)> Connected()
    {
        var socket = new Socket();
        var setup = Build(socket);
        setup.Driver.FollowClients([Client(Main, Location("1")), Client(Second, Location("2"))]);

        // The first tick starts the connect, the second takes it.
        await setup.Tick();
        await setup.Tick();

        return (setup, socket);
    }

    [Fact]
    public async Task ARowNamingTheInstanceJustLeftIsNeverListedUnderTheOneNowShown()
    {
        var (setup, socket) = await Connected();
        setup.Driver.ChooseInstance(Second);
        await setup.Tick();

        // Sent before the server heard of the switch.
        await socket.Send(Moderation("kick", setup.Clock.UtcNow, "1"));
        await setup.Tick();

        Assert.Empty(setup.Driver.Events);

        setup.Driver.ChooseInstance(Main);

        Assert.Equal(["kick"], setup.Driver.Events.Select(e => e.Id));
    }

    [Fact]
    public async Task APollAnsweredButNotTakenAtASwitchStaysOnTheListOfTheInstanceItWasFor()
    {
        var setup = Build();
        setup.Driver.FollowClients([Client(Main, Location("1")), Client(Second, Location("2"))]);
        var now = setup.Clock.UtcNow;
        setup.Reads.Live.Enqueue(new ReadResult<LivePollPage>(
            ReadOutcome.Fetched,
            new LivePollPage([Joined("Jo", now) with { InstanceId = "1", WorldId = World }, Moderation("group", now)], "next", false)));

        // This tick starts the poll. Its answer is in, and nothing has taken it when the switch comes.
        await setup.Tick();
        setup.Driver.ChooseInstance(Second);
        await setup.Tick();

        Assert.Empty(setup.Driver.Events);

        setup.Driver.ChooseInstance(Main);

        Assert.Equal(["group", "row-Jo"], setup.Driver.Events.Select(e => e.Id));
    }

    [Fact]
    public async Task RowsQueuedAtASwitchStayOnTheListOfTheInstanceTheyCameFor()
    {
        var (setup, socket) = await Connected();
        var now = setup.Clock.UtcNow;
        await socket.Send(Joined("Jo", now) with { InstanceId = "1", WorldId = World });
        await socket.Send(Moderation("group", now));

        setup.Driver.ChooseInstance(Second);
        await setup.Tick();

        Assert.Empty(setup.Driver.Events);

        setup.Driver.ChooseInstance(Main);

        Assert.Equal(["group", "row-Jo"], setup.Driver.Events.Select(e => e.Id));
    }

    [Fact]
    public async Task APersonAnswerFromBeforeASwitchIsDropped()
    {
        var setup = Build();
        setup.Driver.FollowClients([Client(Main, Location("1")), Client(Second, Location("2"))]);
        setup.Reads.User = new TaskCompletionSource<ReadResult<UserSummary>>();

        var opening = setup.Driver.OpenPersonAsync("usr_Jo");
        setup.Driver.ChooseInstance(Second);
        setup.Reads.User.SetResult(new ReadResult<UserSummary>(
            ReadOutcome.Fetched,
            new UserSummary("usr_Jo", "Jo", RosterStanding.Ordinary, 0, null, [], [])));
        await opening;

        Assert.Null(setup.Driver.Person);
    }
}
