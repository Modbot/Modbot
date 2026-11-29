using Modbot.Companion.Ingest;
using Modbot.Companion.Instances;
using Modbot.Companion.Overlay;
using Modbot.Companion.Pipeline;
using Modbot.Core.Users;
using Modbot.Overlay.Driving;
using Modbot.Overlay.Views;
using Modbot.TestSupport;

namespace Modbot.Overlay.Tests.Driving;

/// <summary>
/// With several VRChat clients running: what is known about somebody in an instance that is not the
/// one shown, and the problem card each paired server has.
/// </summary>
public class OverlayDriverClientInfoTests
{
    private const string World = "wrld_4b34";
    private const string Main = "output_log_main.txt";
    private const string Second = "output_log_second.txt";

    private sealed class Presenter : IOverlayPresenter
    {
        public bool Update(OverlayScreen screen) => true;

        public void Show()
        {
        }

        public void Hide()
        {
        }
    }

    private sealed class Reads : IOverlayReadClient
    {
        public Dictionary<string, RosterMember[]> Rosters { get; } = [];

        public Task<ReadResult<InstanceContext>> GetContextAsync(ServerPairing pairing, string instanceId, string? worldId, CancellationToken cancellationToken)
            => Task.FromResult(Rosters.TryGetValue(instanceId, out var members)
                ? new ReadResult<InstanceContext>(ReadOutcome.Fetched, new InstanceContext(instanceId, members))
                : new ReadResult<InstanceContext>(ReadOutcome.Unreachable));

        public Task<ReadResult<LivePollPage>> PollLiveAsync(ServerPairing pairing, string instanceId, string? worldId, string? after, int waitSeconds, CancellationToken cancellationToken)
            => Task.FromResult(new ReadResult<LivePollPage>(ReadOutcome.NothingWaiting, Elapsed: TimeSpan.FromSeconds(waitSeconds)));

        public Task<ReadResult<UserSummary>> GetUserAsync(ServerPairing pairing, string subjectId, CancellationToken cancellationToken)
            => Task.FromResult(new ReadResult<UserSummary>(ReadOutcome.Unreachable));
    }

    private sealed record Setup(OverlayDriver Driver, Reads Reads, PopUps PopUps)
    {
        public Task Tick() => Driver.TickAsync(TestContext.Current.CancellationToken);
    }

    private static Setup Build()
    {
        var reads = new Reads();
        var clock = new FakeClock();
        var popUps = new PopUps(clock) { Dwell = TimeSpan.FromMinutes(5) };
        var driver = new OverlayDriver(new Presenter(), reads, clock, popUps: popUps);
        driver.Add(new ServerPairing("cats", new Uri("https://cats.example"), "token", "grp_cats"), "Cat Lounge");
        driver.Add(new ServerPairing("dogs", new Uri("https://dogs.example"), "token", "grp_dogs"), "Dog Park");

        return new Setup(driver, reads, popUps);
    }

    private static InstanceLocation Location(string instance, string group = "grp_cats")
    {
        Assert.True(InstanceLocation.TryParse($"{World}:{instance}~group({group})~region(use)", out var location));
        return location;
    }

    private static RunningClient Client(string logFile, InstanceLocation instance)
        => new(
            logFile,
            instance,
            "World " + instance.InstanceId,
            [],
            [],
            new Dictionary<string, DateTime?>(),
            "usr_" + logFile,
            logFile,
            logFile == Main);

    private static RosterMember Ranked(TrustRank rank)
        => new("usr_rin", "Rin", RosterStanding.Ordinary, 0, [], rank);

    [Fact]
    public async Task AnotherInstanceIsNeverToldWhatWasSaidInTheShownOne()
    {
        var setup = Build();
        var shown = Location("1");
        var other = Location("2");
        setup.Reads.Rosters["1"] = [Ranked(TrustRank.TrustedUser)];
        setup.Driver.FollowClients([Client(Main, shown), Client(Second, other)]);
        await setup.Tick();

        Assert.Equal(TrustRank.TrustedUser, setup.Driver.InfoOf("usr_rin", shown)?.Rank);
        Assert.Equal(TrustRank.TrustedUser, setup.Driver.InfoOf("usr_rin", null)?.Rank);
        Assert.Null(setup.Driver.InfoOf("usr_rin", other));
        Assert.True(setup.Driver.InfoComing(shown));
        Assert.False(setup.Driver.InfoComing(other));
    }

    [Fact]
    public async Task AnInstanceShownEarlierAnswersFromItsOwnRoster()
    {
        var setup = Build();
        var first = Location("1");
        var second = Location("2");
        setup.Reads.Rosters["1"] = [Ranked(TrustRank.TrustedUser)];
        setup.Reads.Rosters["2"] = [Ranked(TrustRank.User)];
        setup.Driver.FollowClients([Client(Main, first), Client(Second, second)]);
        await setup.Tick();
        setup.Driver.ChooseInstance(Second);
        await setup.Tick();

        Assert.Equal(TrustRank.TrustedUser, setup.Driver.InfoOf("usr_rin", first)?.Rank);
        Assert.Equal(TrustRank.User, setup.Driver.InfoOf("usr_rin", second)?.Rank);
    }

    [Fact]
    public async Task WithOneClientTheShownInstanceAnswersWhicheverIsNamed()
    {
        var setup = Build();
        var shown = Location("1");
        var next = Location("2");
        setup.Reads.Rosters["1"] = [Ranked(TrustRank.TrustedUser)];
        setup.Driver.FollowClients([Client(Main, shown)]);
        await setup.Tick();

        // The log is read before the loop hears of the move.
        Assert.Equal(TrustRank.TrustedUser, setup.Driver.InfoOf("usr_rin", next)?.Rank);
        Assert.True(setup.Driver.InfoComing(next));
    }

    [Fact]
    public async Task OneServerBeingBackLeavesTheOtherServersProblemCardUp()
    {
        var setup = Build();
        setup.Driver.FollowClients([Client(Main, Location("1")), Client(Second, Location("2", "grp_dogs"))]);
        await setup.Tick();
        setup.Driver.ChooseInstance(Second);
        await setup.Tick();

        Assert.Equal(
            ["problem:cats", "problem:dogs"],
            setup.PopUps.Current().Select(card => card.Id).Order(StringComparer.Ordinal));

        setup.Reads.Rosters["1"] = [];
        setup.Driver.ChooseInstance(Main);
        await setup.Tick();

        Assert.Equal("problem:dogs", Assert.Single(setup.PopUps.Current()).Id);
    }
}
