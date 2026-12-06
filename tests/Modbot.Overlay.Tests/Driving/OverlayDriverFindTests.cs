using Modbot.Companion.Ingest;
using Modbot.Companion.Instances;
using Modbot.Companion.Overlay;
using Modbot.Core.Users;
using Modbot.Overlay.Driving;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Views;
using Modbot.TestSupport;

namespace Modbot.Overlay.Tests.Driving;

/// <summary>
/// The Find box as the loop keeps it: the people seen tonight are matched at once, the server's records
/// are merged in when they arrive, an answer to an earlier search is dropped, and another instance
/// starts with the box shut.
/// </summary>
public class OverlayDriverFindTests
{
    private const string Group = "grp_cats";
    private const string Instance = "39911";

    private sealed class RecordingPresenter : IOverlayPresenter
    {
        public OverlayScreen Last { get; private set; } = OverlayScreen.Idle;

        public bool Update(OverlayScreen screen)
        {
            Last = screen;
            return true;
        }

        public void Show() { }

        public void Hide() { }
    }

    private sealed class Reads : IOverlayReadClient
    {
        public Queue<ReadResult<InstanceContext>> Contexts { get; } = new();

        /// <summary>What was searched for, in order, and the answer each search is waiting on.</summary>
        public List<(string Term, TaskCompletionSource<ReadResult<FindResults>> Answer)> Finds { get; } = [];

        public Task<ReadResult<InstanceContext>> GetContextAsync(ServerPairing pairing, string instanceId, string? worldId, CancellationToken cancellationToken)
            => Task.FromResult(Contexts.Count > 0 ? Contexts.Dequeue() : new ReadResult<InstanceContext>(ReadOutcome.Unreachable));

        public Task<ReadResult<LivePollPage>> PollLiveAsync(ServerPairing pairing, string instanceId, string? worldId, string? after, int waitSeconds, CancellationToken cancellationToken)
            => Task.FromResult(new ReadResult<LivePollPage>(ReadOutcome.NothingWaiting, Elapsed: TimeSpan.FromSeconds(waitSeconds)));

        public Task<ReadResult<UserSummary>> GetUserAsync(ServerPairing pairing, string subjectId, CancellationToken cancellationToken)
            => Task.FromResult(new ReadResult<UserSummary>(ReadOutcome.Unreachable));

        public Task<ReadResult<FindResults>> FindPeopleAsync(ServerPairing pairing, string query, int limit, CancellationToken cancellationToken)
        {
            var answer = new TaskCompletionSource<ReadResult<FindResults>>();
            Finds.Add((query, answer));
            return answer.Task;
        }

        public void Answer(int search, params FoundPerson[] people)
            => Finds[search].Answer.SetResult(new ReadResult<FindResults>(ReadOutcome.Fetched, new FindResults(people)));
    }

    private static InstanceLocation Location(string instance = Instance)
    {
        Assert.True(InstanceLocation.TryParse($"wrld_4b34:{instance}~group({Group})~groupAccessType(members)~region(use)", out var location));
        return location;
    }

    private static InstanceContext Roster() => new(
        Instance,
        [
            new RosterMember("usr_Rin", "Rin", RosterStanding.Flagged, 2, []),
            new RosterMember("usr_Kai", "Kai", RosterStanding.Staff, 0, []),
            new RosterMember("usr_Mira", "Mira", RosterStanding.Member, 0, []),
        ]);

    private static async Task<(OverlayDriver Driver, RecordingPresenter Presenter, Reads Reads, FakeClock Clock)> Build()
    {
        var presenter = new RecordingPresenter();
        var reads = new Reads();
        var clock = new FakeClock();
        var driver = new OverlayDriver(presenter, reads, clock);
        driver.Add(new ServerPairing("cats", new Uri("https://cats.example"), "token", Group), "Cat Lounge");
        driver.EnteredInstance(Location());
        reads.Contexts.Enqueue(new ReadResult<InstanceContext>(ReadOutcome.Fetched, Roster()));
        await driver.TickAsync(TestContext.Current.CancellationToken);
        return (driver, presenter, reads, clock);
    }

    /// <summary>Waits out the typing pause and takes the turn that asks the server.</summary>
    private static async Task Ask(OverlayDriver driver, FakeClock clock)
    {
        clock.Advance(OverlayDriver.FindPause);
        await driver.TickAsync(TestContext.Current.CancellationToken);
    }

    private static string[] Ids(OverlayDriver driver) => [.. driver.FoundPeople.Select(p => p.SubjectId)];

    [Fact]
    public async Task APieceOfANameGivesThePeopleSeenTonightAtOnceWhileTheServerIsStillAsked()
    {
        var (driver, _, reads, clock) = await Build();

        driver.SetFind("ri");

        Assert.True(driver.FindOpen);
        Assert.Equal("ri", driver.FindText);
        Assert.Equal(["usr_Rin"], Ids(driver));
        Assert.False(driver.FindDone);
        Assert.Empty(reads.Finds);

        await Ask(driver, clock);

        Assert.Equal(["ri"], reads.Finds.Select(f => f.Term));
    }

    [Fact]
    public async Task TheServersRecordsComeAfterThePeopleSeenTonightAndNobodyIsListedTwice()
    {
        var (driver, _, reads, clock) = await Build();

        driver.SetFind("ri");
        await Ask(driver, clock);
        reads.Answer(0, new FoundPerson("usr_Rina", "Rina"), new FoundPerson("usr_Rin", "Rin"));

        Assert.Equal(["usr_Rin", "usr_Rina"], Ids(driver));
        Assert.True(driver.FindDone);
    }

    [Fact]
    public async Task AnUnreachableServerLeavesThePeopleSeenTonightAndFinishesTheSearch()
    {
        var (driver, _, reads, clock) = await Build();

        driver.SetFind("ri");
        await Ask(driver, clock);
        reads.Finds[0].Answer.SetResult(new ReadResult<FindResults>(ReadOutcome.Unreachable));

        Assert.Equal(["usr_Rin"], Ids(driver));
        Assert.True(driver.FindDone);
    }

    [Fact]
    public async Task AnAnswerToAnEarlierSearchIsDropped()
    {
        var (driver, _, reads, clock) = await Build();

        driver.SetFind("ri");
        await Ask(driver, clock);
        driver.SetFind("ka");
        await Ask(driver, clock);
        reads.Answer(0, new FoundPerson("usr_Rina", "Rina"));

        Assert.Equal(["usr_Kai"], Ids(driver));
        Assert.False(driver.FindDone);

        reads.Answer(1, new FoundPerson("usr_Kaz", "Kaz Kane"));

        Assert.Equal(["usr_Kai", "usr_Kaz"], Ids(driver));
        Assert.True(driver.FindDone);
    }

    [Fact]
    public async Task ABlankBoxClearsWhatWasFoundAndDropsALateAnswer()
    {
        var (driver, _, reads, clock) = await Build();

        driver.SetFind("ri");
        await Ask(driver, clock);
        driver.SetFind("   ");

        Assert.Empty(driver.FoundPeople);
        Assert.False(driver.FindDone);
        Assert.Single(reads.Finds);

        reads.Answer(0, new FoundPerson("usr_Rina", "Rina"));

        Assert.Empty(driver.FoundPeople);
        Assert.False(driver.FindDone);
    }

    [Fact]
    public async Task SomebodyTheDebugPageMadeUpIsNeverListedFromTheServer()
    {
        var (driver, _, reads, clock) = await Build();

        driver.SetFind("ri");
        await Ask(driver, clock);
        reads.Answer(0, new FoundPerson(TestPeople.Prefix + "rina", "Rina"), new FoundPerson("usr_Rina", "Rina"));

        Assert.Equal(["usr_Rin", "usr_Rina"], Ids(driver));
    }

    [Fact]
    public async Task ATapOnAMatchOpensTheUsualCardWithTheFoundName()
    {
        var (driver, presenter, reads, clock) = await Build();

        driver.SetFind("quill");
        await Ask(driver, clock);
        reads.Answer(0, new FoundPerson("usr_Zed", "Zed Quill"));

        await driver.OpenPersonAsync("usr_Zed");
        await driver.TickAsync(TestContext.Current.CancellationToken);

        Assert.Equal(OverlayPage.Person, presenter.Last.Page);
        Assert.Equal("usr_Zed", presenter.Last.Person?.SubjectId);
        Assert.Equal("Zed Quill", presenter.Last.Person?.DisplayName);
    }

    [Fact]
    public async Task TheScreenCarriesTheBoxAndWhatItFound()
    {
        var (driver, presenter, reads, clock) = await Build();

        driver.SetFind("ri");
        await Ask(driver, clock);
        reads.Answer(0);
        await driver.TickAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(presenter.Last.Find);
        Assert.True(presenter.Last.Find.Open);
        Assert.Equal("ri", presenter.Last.Find.Text);
        Assert.Equal(["usr_Rin"], presenter.Last.Find.Matches.Select(p => p.SubjectId));
        Assert.True(presenter.Last.Find.Done);
    }

    [Fact]
    public async Task TheFindButtonOpensTheBoxAndShutsItWithWhatItFound()
    {
        var (driver, _, _, clock) = await Build();

        Assert.False(driver.FindOpen);

        driver.Tap(new OverlayTarget.FindToggle());
        Assert.True(driver.FindOpen);

        driver.SetFind("ri");
        driver.Tap(new OverlayTarget.FindToggle());

        Assert.False(driver.FindOpen);
        Assert.Equal("", driver.FindText);
        Assert.Empty(driver.FoundPeople);
    }

    [Fact]
    public async Task TheCrossEmptiesTheBoxAndLeavesItOpen()
    {
        var (driver, _, reads, clock) = await Build();

        driver.SetFind("ri");
        await Ask(driver, clock);
        driver.Tap(new OverlayTarget.FindClear());

        Assert.True(driver.FindOpen);
        Assert.Equal("", driver.FindText);
        Assert.Empty(driver.FoundPeople);

        reads.Answer(0, new FoundPerson("usr_Rina", "Rina"));
        Assert.Empty(driver.FoundPeople);
    }

    [Fact]
    public async Task AnotherInstanceStartsWithTheBoxShut()
    {
        var (driver, _, _, clock) = await Build();

        driver.SetFind("ri");
        driver.EnteredInstance(Location("40022"));

        Assert.False(driver.FindOpen);
        Assert.Equal("", driver.FindText);
        Assert.Empty(driver.FoundPeople);
        Assert.False(driver.FindDone);
    }

    [Fact]
    public async Task NineLettersTypedQuicklyAreOneSearchForTheLastText()
    {
        var (driver, _, reads, clock) = await Build();
        var turn = TestContext.Current.CancellationToken;

        foreach (var typed in new[] { "k", "ka", "kai", "kait", "kaito", "kaitok", "kaitoku", "kaitokun", "kaitokuns" })
        {
            driver.SetFind(typed);
            clock.Advance(TimeSpan.FromMilliseconds(100));
            await driver.TickAsync(turn);
        }

        Assert.Empty(reads.Finds);

        await Ask(driver, clock);

        Assert.Equal(["kaitokuns"], reads.Finds.Select(f => f.Term));
    }

    [Fact]
    public async Task ATurnBeforeThePauseIsUpAsksNothing()
    {
        var (driver, _, reads, clock) = await Build();

        driver.SetFind("ri");
        clock.Advance(OverlayDriver.FindPause - TimeSpan.FromMilliseconds(1));
        await driver.TickAsync(TestContext.Current.CancellationToken);

        Assert.Empty(reads.Finds);
    }

    [Fact]
    public async Task AChangeAfterThePauseIsASecondSearch()
    {
        var (driver, _, reads, clock) = await Build();

        driver.SetFind("ri");
        await Ask(driver, clock);
        driver.SetFind("rin");
        await Ask(driver, clock);

        Assert.Equal(["ri", "rin"], reads.Finds.Select(f => f.Term));
    }

    [Fact]
    public async Task ClearingTheBoxWhileASearchWaitsCancelsIt()
    {
        var (driver, _, reads, clock) = await Build();

        driver.SetFind("ri");
        driver.SetFind("");
        await Ask(driver, clock);

        Assert.Empty(reads.Finds);

        driver.SetFind("ri");
        driver.Tap(new OverlayTarget.FindClear());
        await Ask(driver, clock);

        Assert.Empty(reads.Finds);
    }

    [Fact]
    public async Task ThePeopleSeenTonightShowAtOnceWithoutWaitingForThePause()
    {
        var (driver, _, _, _) = await Build();

        driver.SetFind("ri");

        Assert.Equal(["usr_Rin"], Ids(driver));
    }
}
