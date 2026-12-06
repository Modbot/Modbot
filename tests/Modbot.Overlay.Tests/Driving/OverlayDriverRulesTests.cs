using Modbot.Companion.Ingest;
using Modbot.Companion.Instances;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Driving;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Views;
using Modbot.TestSupport;

namespace Modbot.Overlay.Tests.Driving;

/// <summary>
/// The Rules tab as the loop runs it: opening the tab reads the rules, a tap on a row opens that rule,
/// "Put in chat" hands its title to the chat box, and a read that failed says so in words.
/// </summary>
public class OverlayDriverRulesTests
{
    private const string Group = "grp_cats";
    private const string Instance = "39911";

    private static readonly RuleItem BeKind = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), 1, "Be kind", "Treat everyone with kindness.");
    private static readonly RuleItem NoSpam = new(Guid.Parse("22222222-2222-2222-2222-222222222222"), 2, "No spam", "Do not flood the chat.");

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
        public ReadResult<IReadOnlyList<RuleItem>> Rules { get; set; } = new(ReadOutcome.Unreachable);

        public Task<ReadResult<InstanceContext>> GetContextAsync(ServerPairing pairing, string instanceId, string? worldId, CancellationToken cancellationToken)
            => Task.FromResult(new ReadResult<InstanceContext>(ReadOutcome.Fetched, new InstanceContext(Instance, [])));

        public Task<ReadResult<LivePollPage>> PollLiveAsync(ServerPairing pairing, string instanceId, string? worldId, string? after, int waitSeconds, CancellationToken cancellationToken)
            => Task.FromResult(new ReadResult<LivePollPage>(ReadOutcome.NothingWaiting, Elapsed: TimeSpan.FromSeconds(waitSeconds)));

        public Task<ReadResult<UserSummary>> GetUserAsync(ServerPairing pairing, string subjectId, CancellationToken cancellationToken)
            => Task.FromResult(new ReadResult<UserSummary>(ReadOutcome.Unreachable));

        public Task<ReadResult<IReadOnlyList<RuleItem>>> GetRulesAsync(ServerPairing pairing, CancellationToken cancellationToken)
            => Task.FromResult(Rules);
    }

    private static InstanceLocation Location()
    {
        Assert.True(InstanceLocation.TryParse($"wrld_4b34:{Instance}~group({Group})~groupAccessType(members)~region(use)", out var location));
        return location;
    }

    private static (OverlayDriver Driver, RecordingPresenter Presenter, Reads Reads) Build()
    {
        var presenter = new RecordingPresenter();
        var reads = new Reads();
        var driver = new OverlayDriver(presenter, reads, new FakeClock());
        driver.Add(
            new ServerPairing("cats", new Uri("https://cats.example"), "token", Group)
            {
                ManagedGroupName = "Cat Lounge",
                ManagedGroupIconUrl = "https://cats.example/icon.png",
            },
            "Cat Lounge");
        driver.EnteredInstance(Location());
        return (driver, presenter, reads);
    }

    private static async Task<(OverlayDriver Driver, RecordingPresenter Presenter, Reads Reads)> BuildOnRulesAsync()
    {
        var (driver, presenter, reads) = Build();
        reads.Rules = new ReadResult<IReadOnlyList<RuleItem>>(ReadOutcome.Fetched, [BeKind, NoSpam]);
        await driver.TickAsync(TestContext.Current.CancellationToken);

        driver.Tap(new OverlayTarget.GoTo(OverlayPage.Rules));
        await driver.LoadRulesAsync();
        await driver.TickAsync(TestContext.Current.CancellationToken);
        return (driver, presenter, reads);
    }

    [Fact]
    public async Task TheRulesTabListsTheRulesByNumberAndTitle()
    {
        var (_, presenter, _) = await BuildOnRulesAsync();

        Assert.Equal(OverlayPage.Rules, presenter.Last.Page);
        Assert.Equal([(1, "Be kind"), (2, "No spam")], presenter.Last.RulesOrNone.Select(r => (r.Number, r.Title)));
    }

    [Fact]
    public async Task TappingARuleOpensIt()
    {
        var (driver, presenter, _) = await BuildOnRulesAsync();

        driver.Tap(new OverlayTarget.Rule(NoSpam.Id.ToString()));
        await driver.TickAsync(TestContext.Current.CancellationToken);

        Assert.Equal(OverlayPage.Rule, presenter.Last.Page);
        Assert.Equal(NoSpam, presenter.Last.OpenRule);
    }

    [Fact]
    public async Task PutInChatAsksForTheOpenRulesTitle()
    {
        var (driver, _, _) = await BuildOnRulesAsync();
        var asked = new List<string>();
        driver.ChatTextAsked += asked.Add;

        driver.Tap(new OverlayTarget.Rule(BeKind.Id.ToString()));
        driver.Tap(new OverlayTarget.PutRuleInChat());

        Assert.Equal(["Be kind"], asked);
    }

    [Fact]
    public async Task PutInChatWithNoRuleOpenAsksForNothing()
    {
        var (driver, _, _) = await BuildOnRulesAsync();
        var asked = new List<string>();
        driver.ChatTextAsked += asked.Add;

        driver.Tap(new OverlayTarget.PutRuleInChat());

        Assert.Empty(asked);
    }

    [Fact]
    public async Task BackFromARuleReturnsToTheList()
    {
        var (driver, presenter, _) = await BuildOnRulesAsync();

        driver.Tap(new OverlayTarget.Rule(BeKind.Id.ToString()));
        driver.Tap(new OverlayTarget.BackFromRule());
        await driver.TickAsync(TestContext.Current.CancellationToken);

        Assert.Equal(OverlayPage.Rules, presenter.Last.Page);
    }

    [Fact]
    public async Task AskingForTheRuleScreenWithNoneOpenShowsTheList()
    {
        var (driver, presenter, _) = await BuildOnRulesAsync();

        driver.GoTo(OverlayPage.Rule);
        await driver.TickAsync(TestContext.Current.CancellationToken);

        Assert.Equal(OverlayPage.Rules, presenter.Last.Page);
        Assert.Null(presenter.Last.OpenRule);
    }

    [Fact]
    public async Task AFailedReadSaysTheRulesCouldNotBeRead()
    {
        var (driver, presenter, reads) = Build();
        reads.Rules = new ReadResult<IReadOnlyList<RuleItem>>(ReadOutcome.Unreachable);
        await driver.TickAsync(TestContext.Current.CancellationToken);

        driver.Tap(new OverlayTarget.GoTo(OverlayPage.Rules));
        await driver.LoadRulesAsync();
        await driver.TickAsync(TestContext.Current.CancellationToken);

        Assert.Equal("The rules could not be read.", presenter.Last.RulesProblem);
    }

    [Fact]
    public async Task ARefusedTokenSaysTheServerTurnedThisPcAway()
    {
        var (driver, presenter, reads) = Build();
        reads.Rules = new ReadResult<IReadOnlyList<RuleItem>>(ReadOutcome.Unauthorised);
        await driver.TickAsync(TestContext.Current.CancellationToken);

        driver.Tap(new OverlayTarget.GoTo(OverlayPage.Rules));
        await driver.LoadRulesAsync();
        await driver.TickAsync(TestContext.Current.CancellationToken);

        Assert.Equal("This server has turned this PC away.", presenter.Last.RulesProblem);
    }
}
