using Modbot.Core.Data.Entities;
using Modbot.Core.Live;

namespace Modbot.Core.Tests.Live;

/// <summary>
/// When a moderator is watching an instance, and who the instance holds while they are and after they stop.
/// </summary>
public class InstanceWatchingTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 14, 20, 0, 0, TimeSpan.Zero);

    private static readonly Guid AdaDevice = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid BenDevice = Guid.Parse("00000000-0000-0000-0000-00000000000b");

    /// <summary>Two moderators' clients: Ada's reports as usr_ada, Ben's as usr_ben.</summary>
    private static readonly Dictionary<Guid, string> Owners = new()
    {
        [AdaDevice] = "usr_ada",
        [BenDevice] = "usr_ben",
    };

    private static readonly InstanceKey Instance = new("wrld_a", "1001");

    private static PresenceMark M(
        string type,
        string subject,
        double minutes,
        Guid? device = null,
        string instance = "1001",
        string world = "wrld_a",
        string? name = null,
        string? signedInAs = null)
        => new(type, subject, T0.AddMinutes(minutes), world, instance, device, name, signedInAs);

    private static InstancePeople Work(DateTimeOffset? closedAt, params PresenceMark[] marks)
        => InstanceWatching.Work(Instance, marks, Owners, closedAt);

    private const string Joined = FactType.InstanceJoined;
    private const string Here = FactType.InstancePresenceObserved;
    private const string Left = FactType.InstanceLeft;
    private const string Stopped = FactType.InstanceLogStopped;

    /// <summary>Ada walks in at T0 and finds Cid and Dee already there.</summary>
    private static PresenceMark[] AdaArrives() =>
    [
        M(Here, "usr_cid", -1.0 / 60, AdaDevice, name: "Cid"),
        M(Here, "usr_dee", 0, AdaDevice, name: "Dee"),
        M(Joined, "usr_ada", 0, AdaDevice, name: "Ada"),
    ];

    [Fact]
    public void PresenceNoPairedClientReported_IsNotAWatch()
    {
        var people = Work(null,
            M(Joined, "usr_cid", 0),
            M(Here, "usr_dee", 0, device: Guid.NewGuid()));

        Assert.False(people.IsWatched);
        Assert.Empty(people.Here);
        Assert.Null(people.LastWatchedAt);
        Assert.Empty(people.LastSeen);
    }

    /// <summary>
    /// The defect this rule was rewritten for. A client that starts while VRChat is already in an
    /// instance replays the arrival burst to learn where it is and reports none of it, so the
    /// server never gets a fact about the moderator -- only their reports of everybody else. The
    /// instance read as unwatched with its own moderator standing in it.
    /// </summary>
    [Fact]
    public void AClientReportingOnlyOtherPeople_IsStillWatching()
    {
        var people = Work(null,
            M(Joined, "usr_cid", 0, AdaDevice, name: "Cid"),
            M(Joined, "usr_dee", 3, AdaDevice, name: "Dee"));

        var watcher = Assert.Single(people.Watching);
        Assert.Equal("usr_ada", watcher.UserId);
        Assert.Equal(T0, watcher.Since);

        Assert.Equal(["usr_cid", "usr_dee"], people.Here.Select(p => p.UserId).Order());
        Assert.DoesNotContain(people.Here, p => p.UserId == "usr_ada");
    }

    /// <summary>The same client, later reporting somebody's departure and nothing else.</summary>
    [Fact]
    public void AClientReportingOnlySomebodyElseLeaving_IsStillWatching()
    {
        var people = Work(null, M(Left, "usr_cid", 0, AdaDevice, name: "Cid"));

        Assert.Equal("usr_ada", Assert.Single(people.Watching).UserId);
        Assert.Empty(people.Here);
    }

    [Fact]
    public void TwoClientsReportingFromOneInstance_AreTwoWatchers()
    {
        var people = Work(null,
            M(Joined, "usr_cid", 0, AdaDevice),
            M(Joined, "usr_dee", 1, BenDevice));

        Assert.Equal(["usr_ada", "usr_ben"], people.Watching.Select(w => w.UserId).Order());
    }

    /// <summary>
    /// One moderator with two PCs in one instance is one line, not two -- a reader wants to know
    /// who is there, not how many machines they run.
    /// </summary>
    [Fact]
    public void OneModeratorsTwoClients_AreOneWatcher()
    {
        var secondPc = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
        var owners = new Dictionary<Guid, string>(Owners) { [secondPc] = "usr_ada" };

        var people = InstanceWatching.Work(
            Instance,
            [M(Joined, "usr_cid", 5, secondPc), .. AdaArrives()],
            owners,
            closedAt: null);

        var watcher = Assert.Single(people.Watching);
        Assert.Equal("usr_ada", watcher.UserId);

        // The earlier of her two clients, which is the one whose arrival burst opens a second
        // before her own join -- not the second PC that turns up five minutes later.
        Assert.Equal(T0.AddSeconds(-1), watcher.Since);
    }

    [Fact]
    public void AModeratorsArrivalBurst_StartsTheWatch_AndTheBurstIsHereBefore()
    {
        var people = Work(null, AdaArrives());

        var watcher = Assert.Single(people.Watching);
        Assert.Equal("usr_ada", watcher.UserId);
        Assert.Equal("Ada", watcher.DisplayName);

        // The first thing her client reported, which is Cid a second before her own join: VRChat
        // logs everybody already present before it logs you, and her client was there for both.
        Assert.Equal(T0.AddSeconds(-1), watcher.Since);

        Assert.Equal(["usr_ada", "usr_cid", "usr_dee"], people.Here.Select(p => p.UserId).Order());

        var cid = people.Here.Single(p => p.UserId == "usr_cid");
        Assert.False(cid.SeenArriving);
        Assert.Equal(T0.AddSeconds(-1), cid.Since);
        Assert.Equal("Cid", cid.DisplayName);

        Assert.True(people.Here.Single(p => p.UserId == "usr_ada").SeenArriving);
    }

    [Fact]
    public void SomebodyWhoWalksInDuringTheWatch_HasTheirExactArrivalTime()
    {
        var people = Work(null, [.. AdaArrives(), M(Joined, "usr_eve", 5, AdaDevice)]);

        var eve = people.Here.Single(p => p.UserId == "usr_eve");
        Assert.True(eve.SeenArriving);
        Assert.Equal(T0.AddMinutes(5), eve.Since);
    }

    [Fact]
    public void TheModeratorLeaving_EndsTheWatch_AndEveryoneBecomesLastSeen()
    {
        var people = Work(null, [.. AdaArrives(), M(Left, "usr_ada", 30, AdaDevice)]);

        Assert.False(people.IsWatched);
        Assert.Empty(people.Here);
        Assert.Equal(T0.AddMinutes(30), people.LastWatchedAt);
        Assert.Equal(["usr_cid", "usr_dee"], people.LastSeen.Select(p => p.UserId).Order());
    }

    [Fact]
    public void TheModeratorsLogStopping_EndsTheWatch()
    {
        var people = Work(null, [.. AdaArrives(), M(Stopped, "usr_ada", 20, AdaDevice)]);

        Assert.False(people.IsWatched);
        Assert.Equal(T0.AddMinutes(20), people.LastWatchedAt);
        Assert.Equal(["usr_cid", "usr_dee"], people.LastSeen.Select(p => p.UserId).Order());
    }

    [Fact]
    public void TheModeratorTurningUpInAnotherInstance_EndsTheWatch()
    {
        var people = Work(null, [.. AdaArrives(), M(Here, "usr_ada", 15, BenDevice, instance: "2002")]);

        Assert.False(people.IsWatched);
        Assert.Equal(T0.AddMinutes(15), people.LastWatchedAt);
    }

    [Fact]
    public void TheSameNumberInAnotherWorld_IsAnotherInstance()
    {
        var people = Work(null, [.. AdaArrives(), M(Joined, "usr_ada", 15, AdaDevice, world: "wrld_b")]);

        Assert.False(people.IsWatched);
        Assert.Equal(T0.AddMinutes(15), people.LastWatchedAt);
    }

    [Fact]
    public void TheInstanceClosing_EndsTheWatch()
    {
        var people = Work(T0.AddMinutes(40), AdaArrives());

        Assert.False(people.IsWatched);
        Assert.Empty(people.Here);
        Assert.Equal(T0.AddMinutes(40), people.LastWatchedAt);
        Assert.Equal(3, people.LastSeen.Count);
    }

    /// <summary>
    /// Ben's client saw Ada standing there. That makes Ben's client the one watching -- it is in
    /// the instance, which is what the roster rests on -- and says nothing about Ada's, which has
    /// reported nothing here.
    /// </summary>
    [Fact]
    public void AModeratorSeenBySomebodyElsesClient_IsInTheInstanceButNotWatching()
    {
        var people = Work(null, M(Here, "usr_ada", 0, BenDevice));

        Assert.Equal("usr_ben", Assert.Single(people.Watching).UserId);
        Assert.Contains(people.Here, p => p.UserId == "usr_ada");
    }

    [Fact]
    public void OverlappingWatches_AreOneUnbrokenWatch()
    {
        var people = Work(null,
        [
            .. AdaArrives(),
            M(Here, "usr_cid", 10, BenDevice),
            M(Joined, "usr_ben", 10, BenDevice),
            M(Left, "usr_ada", 20, AdaDevice),
        ]);

        var watcher = Assert.Single(people.Watching);
        Assert.Equal("usr_ben", watcher.UserId);

        var cid = people.Here.Single(p => p.UserId == "usr_cid");
        Assert.Equal(T0.AddSeconds(-1), cid.Since);
        Assert.Contains(people.Here, p => p.UserId == "usr_dee");
        Assert.DoesNotContain(people.Here, p => p.UserId == "usr_ada");
    }

    [Fact]
    public void ANewWatchAfterAGap_CountsOnlyWhatItSaw()
    {
        // Dee was there when Ada watched. Nobody watched for an hour, and when Ben walks in Dee is
        // not in his arrival burst -- so Dee is not listed, however recent Ada's sighting looks.
        var people = Work(null,
        [
            .. AdaArrives(),
            M(Left, "usr_ada", 10, AdaDevice),
            M(Here, "usr_cid", 70, BenDevice),
            M(Joined, "usr_ben", 70, BenDevice),
        ]);

        Assert.Equal(["usr_ben", "usr_cid"], people.Here.Select(p => p.UserId).Order());

        var cid = people.Here.Single(p => p.UserId == "usr_cid");
        Assert.False(cid.SeenArriving);
        Assert.Equal(T0.AddMinutes(70), cid.Since);
    }

    [Fact]
    public void AnExactArrival_BeatsALaterModeratorsHereBefore()
    {
        var people = Work(null,
        [
            .. AdaArrives(),
            M(Joined, "usr_eve", 5, AdaDevice),
            M(Here, "usr_eve", 10, BenDevice),
            M(Joined, "usr_ben", 10, BenDevice),
        ]);

        var eve = people.Here.Single(p => p.UserId == "usr_eve");
        Assert.True(eve.SeenArriving);
        Assert.Equal(T0.AddMinutes(5), eve.Since);
    }

    [Fact]
    public void LeavingAndComingBack_IsAFreshStay()
    {
        var people = Work(null,
        [
            .. AdaArrives(),
            M(Joined, "usr_eve", 5, AdaDevice),
            M(Left, "usr_eve", 6, AdaDevice),
            M(Joined, "usr_eve", 8, AdaDevice),
        ]);

        Assert.Equal(T0.AddMinutes(8), people.Here.Single(p => p.UserId == "usr_eve").Since);
    }

    [Fact]
    public void AfterAStoppedLogResumes_TheWatchStartsAgainFromTheRestatedInstance()
    {
        var people = Work(null,
        [
            .. AdaArrives(),
            M(Stopped, "usr_ada", 20, AdaDevice),
            M(Here, "usr_cid", 40, AdaDevice),
            M(Here, "usr_ada", 40, AdaDevice),
        ]);

        Assert.Equal(T0.AddMinutes(40), Assert.Single(people.Watching).Since);
        Assert.Equal(["usr_ada", "usr_cid"], people.Here.Select(p => p.UserId).Order());
        Assert.DoesNotContain(people.Here, p => p.UserId == "usr_dee");
    }

    /// <summary>
    /// A client that started while VRChat was already in the instance. Everything it knows about
    /// the people around it came out of replayed history, so it restates them once as "already
    /// here" -- and that restatement is the whole of what the server ever hears about them.
    /// </summary>
    [Fact]
    public void AClientCatchingUpMidSession_PutsEverybodyItFoundInTheInstance()
    {
        var people = Work(null,
            M(Here, "usr_cid", 0, AdaDevice, name: "Cid"),
            M(Here, "usr_dee", 0, AdaDevice, name: "Dee"),
            M(Here, "usr_ada", 0, AdaDevice, name: "Ada"));

        Assert.Equal("usr_ada", Assert.Single(people.Watching).UserId);
        Assert.Equal(["usr_ada", "usr_cid", "usr_dee"], people.Here.Select(p => p.UserId).Order());

        // Nobody saw any of them arrive, the moderator included. Their time in the instance stays
        // unknown rather than being dated at the moment the client woke up to them.
        Assert.All(people.Here, p => Assert.False(p.SeenArriving));
    }

    /// <summary>
    /// Two moderators in one instance both restate the same roster. It is one list of people, not
    /// two -- whoever reported somebody, they are in the instance once.
    /// </summary>
    [Fact]
    public void TwoClientsRestatingTheSamePeople_DoNotDoubleTheList()
    {
        var people = Work(null,
            M(Here, "usr_cid", 0, AdaDevice, name: "Cid"),
            M(Here, "usr_dee", 0, AdaDevice, name: "Dee"),
            M(Here, "usr_ada", 0, AdaDevice, name: "Ada"),
            M(Here, "usr_cid", 3, BenDevice, name: "Cid"),
            M(Here, "usr_dee", 3, BenDevice, name: "Dee"),
            M(Here, "usr_ada", 3, BenDevice, name: "Ada"),
            M(Here, "usr_ben", 3, BenDevice, name: "Ben"));

        Assert.Equal(["usr_ada", "usr_ben"], people.Watching.Select(w => w.UserId).Order());
        Assert.Equal(["usr_ada", "usr_ben", "usr_cid", "usr_dee"], people.Here.Select(p => p.UserId).Order());

        // The earlier report of a person is the one that stands, so the second moderator arriving
        // does not push everybody's time forward.
        Assert.Equal(T0, people.Here.Single(p => p.UserId == "usr_cid").Since);
    }

    /// <summary>
    /// A client seeing somebody walk in afterwards still reports an arrival, and it still counts
    /// as one. Catching up must not flatten the two kinds into one.
    /// </summary>
    [Fact]
    public void AnArrivalAfterACatchUp_IsStillAnArrival()
    {
        var people = Work(null,
            M(Here, "usr_ada", 0, AdaDevice, name: "Ada"),
            M(Here, "usr_cid", 0, AdaDevice, name: "Cid"),
            M(Joined, "usr_dee", 9, AdaDevice, name: "Dee"));

        var dee = people.Here.Single(p => p.UserId == "usr_dee");
        Assert.True(dee.SeenArriving);
        Assert.Equal(T0.AddMinutes(9), dee.Since);

        Assert.False(people.Here.Single(p => p.UserId == "usr_cid").SeenArriving);
    }

    /// <summary>
    /// An instance no companion is in. Modbot does not know who is inside one, and catching up
    /// where a companion was does not change that.
    /// </summary>
    [Fact]
    public void AnInstanceNoCompanionIsIn_ReportsNobody()
    {
        var people = Work(null);

        Assert.False(people.IsWatched);
        Assert.Empty(people.Watching);
        Assert.Empty(people.Here);
        Assert.Null(people.LastWatchedAt);
        Assert.Empty(people.LastSeen);
    }

    /// <summary>
    /// Ada was here earlier and left. What her client saw on that visit belongs to that watch, and
    /// the walk back in starts a fresh one that counts only what it saw.
    /// </summary>
    [Fact]
    public void AFactFromAnEarlierWatchIsNotCounted_OutsideTheArrivalBurst()
    {
        var people = Work(null,
        [
            M(Here, "usr_old", -5, AdaDevice),
            M(Left, "usr_ada", -4, AdaDevice),
            .. AdaArrives(),
        ]);

        Assert.DoesNotContain(people.Here, p => p.UserId == "usr_old");
    }

    // ---- One PC, several VRChat clients. Ada's PC runs three, signed in as usr_ada, usr_alt and
    // usr_third; each device and account is watched on its own, and every watch is Ada's.

    private const string ClientHere = FactType.InstanceClientHere;

    private const string Owner = "usr_ada";
    private const string Alt = "usr_alt";
    private const string Third = "usr_third";

    private static readonly InstanceKey Other = new("wrld_a", "2002");

    /// <summary>A report from the client on Ada's PC that is signed in as <paramref name="account"/>.</summary>
    private static PresenceMark From(string account, string type, string subject, double minutes, string instance = "1001")
        => M(type, subject, minutes, AdaDevice, instance, signedInAs: account);

    private static InstancePeople Ask(InstanceKey instance, params PresenceMark[] marks)
        => InstanceWatching.Work(instance, marks, Owners, closedAt: null);

    private static PresenceMark[] ThreeClientsIn1001() =>
    [
        From(Owner, Joined, Owner, 0),
        From(Alt, ClientHere, Alt, 1),
        From(Third, ClientHere, Third, 2),
    ];

    [Fact]
    public void AClientHereReportAlone_StartsAWatch_CreditedToTheDevicesOwner()
    {
        var people = Work(null, From(Alt, ClientHere, Alt, 0));

        var watcher = Assert.Single(people.Watching);
        Assert.Equal(Owner, watcher.UserId);
        Assert.Contains(people.Here, p => p.UserId == Alt && !p.SeenArriving);
    }

    [Fact]
    public void ThreeClientsInOneInstance_AreOneModeratorWatching_FromTheEarliest()
    {
        var people = Work(null, ThreeClientsIn1001());

        var watcher = Assert.Single(people.Watching);
        Assert.Equal(Owner, watcher.UserId);
        Assert.Equal(T0, watcher.Since);
        Assert.Equal([Owner, Alt, Third], people.Here.Select(p => p.UserId));
        Assert.Equal(
            [Owner, Alt, Third],
            InstanceWatching.PossibleWatchers(Instance, ThreeClientsIn1001(), Owners));
    }

    [Theory]
    [InlineData(Owner, Alt, 2)]
    [InlineData(Owner, Third, 1)]
    [InlineData(Alt, Third, 0)]
    public void ThreeClients_TwoLeave_TheThirdKeepsTheWatch(string first, string second, int remainingSince)
    {
        // The first leave is reported by its own client, the second by the client that stays.
        var stays = new[] { Owner, Alt, Third }.Single(a => a != first && a != second);

        var people = Work(null,
        [
            .. ThreeClientsIn1001(),
            From(first, Left, first, 10),
            From(stays, Left, second, 11),
        ]);

        var watcher = Assert.Single(people.Watching);
        Assert.Equal(T0.AddMinutes(remainingSince), watcher.Since);
        Assert.Equal([stays], people.Here.Select(p => p.UserId));
    }

    [Fact]
    public void AllThreeClientsLeaving_EndsTheWatch_AtTheLastLeave()
    {
        var people = Work(null,
        [
            .. ThreeClientsIn1001(),
            From(Owner, Left, Owner, 10),
            From(Alt, Left, Alt, 20),
            From(Third, Left, Third, 30),
        ]);

        Assert.False(people.IsWatched);
        Assert.Equal(T0.AddMinutes(30), people.LastWatchedAt);
    }

    /// <summary>Nothing is ever reported from where it went: the leave is all there is.</summary>
    [Fact]
    public void OneOfThreeLeavingForAnUnreportedPlace_EndsOnlyItsOwnWatch()
    {
        PresenceMark[] marks = [.. ThreeClientsIn1001(), From(Alt, Left, Alt, 10)];

        Assert.True(Ask(Instance, marks).IsWatched);
        Assert.False(Ask(Other, marks).IsWatched);

        // Only Alt had been in: its leave alone ends the watch.
        Assert.False(Work(null, From(Alt, ClientHere, Alt, 0), From(Alt, Left, Alt, 10)).IsWatched);
    }

    [Fact]
    public void TwoClientsInOneInstanceAndOneInAnother_BothAreWatched()
    {
        PresenceMark[] marks =
        [
            From(Owner, Joined, Owner, 0),
            From(Alt, ClientHere, Alt, 1),
            From(Third, Joined, Third, 2, "2002"),
        ];

        Assert.Equal(Owner, Assert.Single(Ask(Instance, marks).Watching).UserId);
        Assert.Equal(Owner, Assert.Single(Ask(Other, marks).Watching).UserId);

        // One of the two in the first leaves; both instances stay watched.
        PresenceMark[] afterOne = [.. marks, From(Alt, Left, Alt, 10)];
        Assert.True(Ask(Instance, afterOne).IsWatched);
        Assert.True(Ask(Other, afterOne).IsWatched);

        // The other leaves too. Only the instance with the third client is still watched.
        PresenceMark[] afterBoth = [.. afterOne, From(Owner, Left, Owner, 11)];
        Assert.False(Ask(Instance, afterBoth).IsWatched);
        Assert.True(Ask(Other, afterBoth).IsWatched);
    }

    [Fact]
    public void ThreeClientsInThreeInstances_AreThreeSeparateWatches()
    {
        PresenceMark[] marks =
        [
            From(Owner, Joined, Owner, 0),
            From(Alt, Joined, Alt, 1, "2002"),
            From(Third, Joined, Third, 2, "3003"),
        ];

        foreach (var number in new[] { "1001", "2002", "3003" })
            Assert.True(Ask(new InstanceKey("wrld_a", number), marks).IsWatched, number);
    }

    [Fact]
    public void ANamedWatch_EndsOnItsAccountLeaving_ReportedByAnotherDevice()
    {
        var people = Work(null,
            From(Alt, ClientHere, Alt, 0),
            M(Joined, "usr_ben", 1, BenDevice, signedInAs: "usr_ben"),
            M(Left, Alt, 10, BenDevice, signedInAs: "usr_ben"));

        Assert.Equal("usr_ben", Assert.Single(people.Watching).UserId);
    }

    [Fact]
    public void ALogStopFromAnyClientOfTheDevice_EndsAllItsWatchesThere_AndNoOtherDevices()
    {
        var people = Work(null,
        [
            .. ThreeClientsIn1001(),
            M(Joined, "usr_ben", 3, BenDevice, signedInAs: "usr_ben"),
            From(Third, Stopped, Third, 10),
        ]);

        Assert.Equal("usr_ben", Assert.Single(people.Watching).UserId);
    }

    /// <summary>
    /// A closed client's stop can arrive late, after the other clients have moved. It is about the
    /// instance it names and no other, whichever client it names.
    /// </summary>
    [Theory]
    [InlineData(Owner)]
    [InlineData(Alt)]
    [InlineData(Third)]
    public void ANamedWatch_IgnoresALogStopAboutAnotherInstance(string stopFrom)
    {
        PresenceMark[] marks = [.. ThreeClientsIn1001(), From(stopFrom, Stopped, stopFrom, 10, "2002")];

        var people = Ask(Instance, marks);

        Assert.Equal(T0, Assert.Single(people.Watching).Since);
        Assert.Equal(3, people.Here.Count);
    }

    [Fact]
    public void ANamedWatch_EndsWhenItsClientReportsFromElsewhere()
    {
        var people = Work(null,
            From(Alt, ClientHere, Alt, 0),
            From(Alt, Here, "usr_zed", 10, "2002"));

        Assert.False(people.IsWatched);
    }

    [Fact]
    public void ANamedWatch_EndsOnAReportElsewhereFromItsDeviceThatNamesNoAccount()
    {
        var people = Work(null,
        [
            .. ThreeClientsIn1001(),
            M(Here, "usr_zed", 10, AdaDevice, "2002"),
        ]);

        Assert.False(people.IsWatched);
    }

    [Fact]
    public void ANamedWatch_EndsWhenItsAccountIsSeenPresentElsewhere()
    {
        var people = Work(null,
            From(Alt, ClientHere, Alt, 0),
            M(Here, Alt, 10, BenDevice, "2002", signedInAs: "usr_ben"));

        Assert.False(people.IsWatched);
        Assert.Equal(T0.AddMinutes(10), people.LastWatchedAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheOwnersAccountGoingElsewhere_DoesNotEndASecondAccountsWatch(bool seenByItsOwnClient)
    {
        var elsewhere = seenByItsOwnClient
            ? From(Owner, Joined, Owner, 10, "2002")
            : M(Here, Owner, 10, BenDevice, "2002", signedInAs: "usr_ben");

        PresenceMark[] marks = [From(Alt, ClientHere, Alt, 0), elsewhere];

        Assert.True(Ask(Instance, marks).IsWatched);
    }

    /// <summary>An old app names no account, so any report it makes elsewhere moves it.</summary>
    [Fact]
    public void AnUnnamedWatch_EndsOnAnyReportFromItsDeviceElsewhere_NamedOrNot()
    {
        Assert.False(Work(null,
            M(Here, "usr_cid", 0, AdaDevice),
            From(Alt, Joined, Alt, 10, "2002")).IsWatched);

        Assert.False(Work(null,
            M(Here, "usr_cid", 0, AdaDevice),
            M(Stopped, Owner, 10, AdaDevice, "2002")).IsWatched);
    }

    /// <summary>
    /// A client can name its account part way through a stay. Its own leave then ends the unnamed
    /// watch as well as the named one, and leaves another named client's alone.
    /// </summary>
    [Fact]
    public void AnUnnamedWatch_EndsWhenItsDeviceReportsAClientsOwnLeave()
    {
        PresenceMark[] mixed =
        [
            M(Here, "usr_cid", 0, AdaDevice),
            From(Alt, ClientHere, Alt, 1),
        ];

        Assert.False(Work(null, [.. mixed, From(Alt, Left, Alt, 10)]).IsWatched);

        var withThird = Work(null, [.. mixed, From(Third, ClientHere, Third, 2), From(Alt, Left, Alt, 10)]);
        Assert.Equal(T0.AddMinutes(2), Assert.Single(withThird.Watching).Since);
    }

    [Fact]
    public void MixedNamedAndUnnamed_ANamedMoveEndsOnlyItselfAndTheUnnamedWatch()
    {
        PresenceMark[] marks =
        [
            M(Here, "usr_cid", 0, AdaDevice),
            From(Alt, ClientHere, Alt, 1),
            From(Third, ClientHere, Third, 2),
            From(Alt, Joined, Alt, 10, "2002"),
        ];

        var stayed = Ask(Instance, marks);

        Assert.Equal(T0.AddMinutes(2), Assert.Single(stayed.Watching).Since);
        Assert.True(Ask(Other, marks).IsWatched);
    }

    // ---- Away: VRChat's own away value, the headset off. Five minutes of it ends the watch.

    private const string Away = FactType.InstanceAway;
    private const string Back = FactType.InstanceBack;

    private static InstancePeople WorkAt(double nowMinutes, params PresenceMark[] marks)
        => InstanceWatching.Work(Instance, marks, Owners, closedAt: null, now: T0.AddMinutes(nowMinutes));

    [Fact]
    public void AwayForUnderFiveMinutes_IsStillWatching()
    {
        var people = WorkAt(14.9, [.. AdaArrives(), M(Away, "usr_ada", 10, AdaDevice)]);

        var watcher = Assert.Single(people.Watching);
        Assert.False(watcher.Away);
        Assert.True(people.IsWatched);
    }

    [Fact]
    public void AwayForFiveMinutes_EndsTheWatch_AtTheFiveMinuteMark()
    {
        var people = WorkAt(15, [.. AdaArrives(), M(Away, "usr_ada", 10, AdaDevice)]);

        Assert.False(people.IsWatched);
        Assert.Empty(people.Watching);
        Assert.Equal(T0.AddMinutes(15), people.LastWatchedAt);
        // Ada is still standing there, only away, so she is among those last seen.
        Assert.Equal(["usr_ada", "usr_cid", "usr_dee"], people.LastSeen.Select(p => p.UserId).Order());
    }

    [Fact]
    public void BackBeforeFiveMinutes_KeepsTheWatchUnbroken()
    {
        var people = WorkAt(30,
        [
            .. AdaArrives(),
            M(Away, "usr_ada", 10, AdaDevice),
            M(Back, "usr_ada", 14, AdaDevice),
        ]);

        var watcher = Assert.Single(people.Watching);
        Assert.False(watcher.Away);
        Assert.Equal(T0.AddSeconds(-1), watcher.Since);
    }

    [Fact]
    public void BackAfterTheCut_StartsAFreshStretch()
    {
        var people = WorkAt(30,
        [
            .. AdaArrives(),
            M(Away, "usr_ada", 10, AdaDevice),
            M(Back, "usr_ada", 20, AdaDevice),
        ]);

        var watcher = Assert.Single(people.Watching);
        Assert.False(watcher.Away);
        Assert.Equal(T0.AddMinutes(20), watcher.Since);
    }

    [Fact]
    public void AwayWhileAnotherClientIsPresent_IsStillCovered_AndListedAway()
    {
        var people = WorkAt(20,
        [
            .. AdaArrives(),
            M(Joined, "usr_ben", 5, BenDevice),
            M(Away, "usr_ada", 10, AdaDevice),
        ]);

        Assert.True(people.IsWatched);
        Assert.Equal(["usr_ada", "usr_ben"], people.Watching.Select(w => w.UserId).Order());
        Assert.False(people.Watching.Single(w => w.UserId == "usr_ben").Away);

        var ada = people.Watching.Single(w => w.UserId == "usr_ada");
        Assert.True(ada.Away);
        Assert.Equal(T0.AddMinutes(10), ada.Since);
    }

    [Fact]
    public void EveryModeratorAway_ReadsUnwatched()
    {
        var people = WorkAt(30,
        [
            .. AdaArrives(),
            M(Joined, "usr_ben", 5, BenDevice),
            M(Away, "usr_ada", 10, AdaDevice),
            M(Away, "usr_ben", 11, BenDevice),
        ]);

        Assert.False(people.IsWatched);
        Assert.Empty(people.Watching);
        Assert.Equal(T0.AddMinutes(16), people.LastWatchedAt);
    }

    [Fact]
    public void AwayWithNoTimeGiven_EndsOnTheClientsNextReportPastFiveMinutes()
    {
        PresenceMark[] awayAt10 = [.. AdaArrives(), M(Away, "usr_ada", 10, AdaDevice)];

        Assert.True(Work(null, awayAt10).IsWatched);

        var later = Work(null, [.. awayAt10, M(Here, "usr_eve", 16, AdaDevice)]);

        Assert.False(later.IsWatched);
        Assert.Equal(T0.AddMinutes(15), later.LastWatchedAt);
    }

    [Fact]
    public void AwayThenLeaving_IsAnOrdinaryLeave()
    {
        var people = WorkAt(30,
        [
            .. AdaArrives(),
            M(Away, "usr_ada", 10, AdaDevice),
            M(Left, "usr_ada", 12, AdaDevice),
        ]);

        Assert.False(people.IsWatched);
        Assert.Equal(T0.AddMinutes(12), people.LastWatchedAt);
    }
}
