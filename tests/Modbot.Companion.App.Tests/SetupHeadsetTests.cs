using Modbot.Companion.Ingest;
using Modbot.Companion.Journal;
using Modbot.Companion.Listening;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;
using Modbot.Core.Time;

namespace Modbot.Companion.App.Tests;

/// <summary>
/// One press of Check my setup as the host runs it: the result is kept for the page, the button is
/// told while it runs, and the headset gets the cards.
/// </summary>
public sealed class SetupHeadsetTests
{
    private sealed class StillClock : IModbotClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>
    /// A PC with a paired site that answers. The state has listening and clips off, and VRChat is not
    /// running, so the log is not tested.
    /// </summary>
    private sealed class Devices : ISetupDevices
    {
        public OverlayStatus Panel { get; set; } =
            OverlayStatus.None with { On = true, Attached = true, State = "attached" };

        public Task<SetupSiteAnswer> Site { get; set; } = Task.FromResult(SetupSiteAnswer.Reached);

        public int Calls { get; private set; }

        public IReadOnlyList<Microphone> Microphones() => [];

        public Task<bool> Hears { get; set; } = Task.FromResult(true);

        public Task<bool> MicrophoneHearsAsync(string? microphoneId, CancellationToken ct) => Hears;

        public OverlayStatus Overlay() => Panel;

        public bool ClipRecorded => false;

        public bool RealClipBusy => false;

        public Task<SetupClipAnswer> TestClipAsync() => Task.FromResult(new SetupClipAnswer(true, null));

        public IReadOnlyList<SetupServer> Servers() =>
        [
            new(new ServerPairing("cats", new Uri("https://modbot.example/"), "token", "grp_cats"), "Cats", false),
        ];

        public Task<SetupSiteAnswer> AskSiteAsync(ServerPairing pairing, CancellationToken ct)
        {
            Calls++;
            return Site;
        }
    }

    private sealed class Press
    {
        private readonly StillClock _clock = new();

        public Press()
        {
            var journal = Path.Combine(Path.GetTempPath(), "modbot-setup-" + Guid.NewGuid().ToString("N") + ".jsonl");
            State = new CompanionAppState(_clock, new SentJournal(journal, _clock));
            PopUps = new PopUps(_clock);
        }

        public CompanionAppState State { get; }

        public PopUps PopUps { get; }

        public Devices Devices { get; } = new();

        /// <summary>Whether the button was busy each time the window was drawn.</summary>
        public List<bool> Drawn { get; } = [];

        public Task Check(PopUps? popUps) => CompanionHost.CheckSetupAsync(
            State, popUps, Devices, () => Drawn.Add(State.SetupRunning), SetupTimeouts.Default);

        public IReadOnlyList<string> Cards() => [.. PopUps.Current().Select(c => c.Id)];
    }

    [Fact]
    public async Task APressKeepsTheResultAndPutsTheCardsInTheHeadsetWithTheSummaryOnTop()
    {
        var press = new Press();
        press.Devices.Panel = press.Devices.Panel with { Attached = false, State = "refused" };

        await press.Check(press.PopUps);

        Assert.Equal("1 of 5 failed, 1 not tested", press.State.Setup?.Summary);
        Assert.Equal([SetupCheck.SummaryCardId, SetupCheck.CardId(SetupPart.Overlay)], press.Cards());
        Assert.Equal([true, false], press.Drawn);
    }

    [Fact]
    public async Task APartThatNowPassesLosesItsFailedCard()
    {
        var press = new Press();
        var attached = press.Devices.Panel;
        press.Devices.Panel = attached with { Attached = false, State = "refused" };
        await press.Check(press.PopUps);

        press.Devices.Panel = attached;
        await press.Check(press.PopUps);

        Assert.Equal("2 passed, 1 not tested, 2 off", press.State.Setup?.Summary);
        Assert.Equal([SetupCheck.SummaryCardId], press.Cards());
    }

    [Fact]
    public async Task APressWhileTheChecksAreRunningDoesNothing()
    {
        var site = new TaskCompletionSource<SetupSiteAnswer>();
        var press = new Press();
        press.Devices.Site = site.Task;

        var first = press.Check(press.PopUps);
        await press.Check(press.PopUps);

        Assert.True(press.State.SetupRunning);
        Assert.Equal(1, press.Devices.Calls);
        Assert.Equal([true], press.Drawn);
        Assert.Empty(press.Cards());

        site.SetResult(SetupSiteAnswer.Reached);
        await first;

        Assert.False(press.State.SetupRunning);
        Assert.Equal([SetupCheck.SummaryCardId], press.Cards());
    }

    [Fact]
    public async Task TheWindowSaysTheMicrophoneIsOpenWhileTheCheckHasIt()
    {
        var hears = new TaskCompletionSource<bool>();
        var press = new Press();
        press.Devices.Hears = hears.Task;
        press.State.Listening = ListeningStatus.None with { State = ListeningState.Waiting };
        bool SaysOpen() => press.State.Snapshot().Warnings.Any(w => w.Message.StartsWith("Modbot is listening for", StringComparison.Ordinal));

        var check = press.Check(popUps: null);

        Assert.True(SaysOpen());

        hears.SetResult(true);
        await check;

        Assert.False(SaysOpen());
    }

    [Fact]
    public async Task WithNoHeadsetThePageStillGetsTheResult()
    {
        var press = new Press();

        await press.Check(popUps: null);

        Assert.Equal("2 passed, 1 not tested, 2 off", press.State.Setup?.Summary);
        Assert.False(press.State.SetupRunning);
    }
}
