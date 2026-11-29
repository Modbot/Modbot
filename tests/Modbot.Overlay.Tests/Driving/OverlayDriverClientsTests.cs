using Modbot.Companion.Ingest;
using Modbot.Companion.Instances;
using Modbot.Companion.Overlay;
using Modbot.Companion.Pipeline;
using Modbot.Overlay.Driving;
using Modbot.Overlay.Views;
using Modbot.TestSupport;

namespace Modbot.Overlay.Tests.Driving;

/// <summary>
/// The loop's side of several VRChat clients running at once: which instance the panel shows, and the
/// entries it offers to choose between.
/// </summary>
public class OverlayDriverClientsTests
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
        public Task<ReadResult<InstanceContext>> GetContextAsync(ServerPairing pairing, string instanceId, string? worldId, CancellationToken cancellationToken)
            => Task.FromResult(new ReadResult<InstanceContext>(ReadOutcome.Unreachable));

        public Task<ReadResult<LivePollPage>> PollLiveAsync(ServerPairing pairing, string instanceId, string? worldId, string? after, int waitSeconds, CancellationToken cancellationToken)
            => Task.FromResult(new ReadResult<LivePollPage>(ReadOutcome.NothingWaiting, Elapsed: TimeSpan.FromSeconds(waitSeconds)));

        public Task<ReadResult<UserSummary>> GetUserAsync(ServerPairing pairing, string subjectId, CancellationToken cancellationToken)
            => Task.FromResult(new ReadResult<UserSummary>(ReadOutcome.Unreachable));
    }

    private static InstanceLocation Location(string instance, string world = World)
    {
        Assert.True(InstanceLocation.TryParse($"{world}:{instance}~region(use)", out var location));
        return location;
    }

    private static RunningClient Client(
        string logFile,
        InstanceLocation? instance,
        string? worldName = null,
        params string[] people)
        => new(
            logFile,
            instance,
            worldName,
            [.. people.Select(name => "usr_" + name)],
            [.. people.Select(name => new PersonHere("usr_" + name, name, null))],
            new Dictionary<string, DateTime?>(),
            "usr_" + logFile,
            logFile,
            logFile == Main);

    private static (OverlayDriver Driver, RecordingPresenter Presenter) Build()
    {
        var presenter = new RecordingPresenter();
        var driver = new OverlayDriver(presenter, new Reads(), new FakeClock());
        driver.Add(new ServerPairing("cats", new Uri("https://cats.example"), "token", "grp_cats"), "Cat Lounge");

        return (driver, presenter);
    }

    private static async Task<OverlayScreen> Tick(OverlayDriver driver, RecordingPresenter presenter)
    {
        await driver.TickAsync(TestContext.Current.CancellationToken);
        return presenter.Last;
    }

    private static IEnumerable<string?> Names(OverlayScreen screen)
        => screen.Roster.Value!.Members.Select(m => m.DisplayName);

    [Fact]
    public async Task OneClientOffersNothingToChooseBetween()
    {
        var (driver, presenter) = Build();

        driver.FollowClients([Client(Main, Location("1"), "The Pub", "Jo")]);
        var screen = await Tick(driver, presenter);

        Assert.Null(screen.Instances);
        Assert.Equal(["Jo"], Names(screen));
    }

    [Fact]
    public async Task AnotherClientsInstanceIsOfferedWhileTheShownClientIsInNone()
    {
        var (driver, presenter) = Build();

        driver.FollowClients(
        [
            Client(Main, null),
            Client(Second, Location("2"), "The Park", "Kai"),
        ]);
        var screen = await Tick(driver, presenter);

        Assert.Equal([new InstanceChoice(Second, "The Park", false)], screen.Instances!);

        driver.ChooseInstance(Second);

        Assert.Equal(["Kai"], Names(await Tick(driver, presenter)));
    }

    [Fact]
    public async Task OneClientInNoInstanceOffersNothing()
    {
        var (driver, presenter) = Build();

        driver.FollowClients([Client(Main, null)]);

        Assert.Null((await Tick(driver, presenter)).Instances);
    }

    [Fact]
    public async Task TwoClientsInOneInstanceOfferNothingToChooseBetween()
    {
        var (driver, presenter) = Build();

        driver.FollowClients(
        [
            Client(Main, Location("1"), "The Pub", "Jo"),
            Client(Second, Location("1"), "The Pub", "Jo"),
        ]);

        Assert.Null((await Tick(driver, presenter)).Instances);
    }

    [Fact]
    public async Task TwoInstancesAreOfferedWithTheMainClientsShown()
    {
        var (driver, presenter) = Build();

        driver.FollowClients(
        [
            Client(Main, Location("1"), "The Pub", "Jo"),
            Client(Second, Location("2"), "The Park", "Kai"),
        ]);
        var screen = await Tick(driver, presenter);

        Assert.Equal(
            [new InstanceChoice(Main, "The Pub", true), new InstanceChoice(Second, "The Park", false)],
            screen.Instances!);
        Assert.Equal(["Jo"], Names(screen));
    }

    [Fact]
    public async Task ChoosingAClientShowsItsInstance()
    {
        var (driver, presenter) = Build();
        driver.FollowClients(
        [
            Client(Main, Location("1"), "The Pub", "Jo"),
            Client(Second, Location("2"), "The Park", "Kai"),
        ]);

        driver.ChooseInstance(Second);
        var screen = await Tick(driver, presenter);

        Assert.Equal([false, true], screen.Instances!.Select(choice => choice.Shown));
        Assert.Equal(["Kai"], Names(screen));
        Assert.Equal("usr_" + Second, screen.ModeratorId);
    }

    [Fact]
    public async Task TappingAnInstanceTabShowsThatClientsInstance()
    {
        var (driver, presenter) = Build();
        driver.FollowClients(
        [
            Client(Main, Location("1"), "The Pub", "Jo"),
            Client(Second, Location("2"), "The Park", "Kai"),
        ]);

        driver.Tap(new Overlay.Interaction.OverlayTarget.ShowInstance(Second));

        Assert.Equal(["Kai"], Names(await Tick(driver, presenter)));
    }

    /// <summary>
    /// A tap can land after the log has said who is where a client has just gone, and before the loop
    /// has been told it went there.
    /// </summary>
    [Fact]
    public async Task ChoosingKeepsTheLogsRowsForWhereAClientHasJustGone()
    {
        var (driver, presenter) = Build();
        driver.FollowClients(
        [
            Client(Main, Location("1"), "The Pub", "Jo"),
            Client(Second, Location("2"), "The Park", "Kai"),
        ]);

        driver.NoteObserved(
        [
            new ObservedPresence(PresenceKind.Joined, new DateTime(2026, 11, 29, 21, 0, 0, DateTimeKind.Unspecified), "usr_Lou", "Lou", Location("3")),
        ]);
        driver.ChooseInstance(Second);
        driver.FollowClients(
        [
            Client(Main, Location("1"), "The Pub", "Jo"),
            Client(Second, Location("3"), "The Beach", "Lou"),
        ]);
        driver.GoTo(OverlayPage.Events);

        var screen = await Tick(driver, presenter);

        Assert.Equal(["Lou"], screen.EventsOrNone.Select(e => e.Person?.DisplayName));
    }

    [Fact]
    public async Task TheChoiceFollowsTheChosenClientWhenItMoves()
    {
        var (driver, presenter) = Build();
        driver.FollowClients(
        [
            Client(Main, Location("1"), "The Pub", "Jo"),
            Client(Second, Location("2"), "The Park", "Kai"),
        ]);
        driver.ChooseInstance(Second);

        driver.FollowClients(
        [
            Client(Main, Location("1"), "The Pub", "Jo"),
            Client(Second, Location("3"), "The Beach", "Lou"),
        ]);
        var screen = await Tick(driver, presenter);

        Assert.Equal(
            [new InstanceChoice(Main, "The Pub", false), new InstanceChoice(Second, "The Beach", true)],
            screen.Instances!);
        Assert.Equal(["Lou"], Names(screen));
    }

    [Fact]
    public async Task AChosenClientThatIsGoneFallsBackToTheFirst()
    {
        var (driver, presenter) = Build();
        driver.FollowClients(
        [
            Client(Main, Location("1"), "The Pub", "Jo"),
            Client(Second, Location("2"), "The Park", "Kai"),
        ]);
        driver.ChooseInstance(Second);

        driver.FollowClients([Client(Main, Location("1"), "The Pub", "Jo")]);
        var screen = await Tick(driver, presenter);

        Assert.Null(screen.Instances);
        Assert.Equal(["Jo"], Names(screen));

        // Coming back does not take the panel back: the choice went with the client.
        driver.FollowClients(
        [
            Client(Main, Location("1"), "The Pub", "Jo"),
            Client(Second, Location("2"), "The Park", "Kai"),
        ]);

        Assert.Equal(["Jo"], Names(await Tick(driver, presenter)));
    }

    [Fact]
    public async Task TheInstanceNumberIsAddedOnlyWhenTwoNamesAreTheSame()
    {
        var (driver, presenter) = Build();

        driver.FollowClients(
        [
            Client(Main, Location("1"), "The Pub"),
            // A formatting character does not make a name different.
            Client(Second, Location("2"), "The‮ Pub"),
            Client("output_log_third.txt", Location("3", "wrld_nameless")),
        ]);
        var screen = await Tick(driver, presenter);

        Assert.Equal(
            [("The Pub", "1"), ("The Pub", "2"), ("wrld_nameless", (string?)null)],
            screen.Instances!.Select(choice => (choice.Label, choice.Number)));
    }
}
