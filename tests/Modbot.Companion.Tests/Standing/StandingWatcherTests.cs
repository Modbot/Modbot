using Modbot.Companion.Ingest;
using Modbot.Companion.Overlay;
using Modbot.Companion.Standing;
using Modbot.Shared.Standing;
using Modbot.TestSupport;
using StandingReport = Modbot.Shared.Standing.Standing;

namespace Modbot.Companion.Tests.Standing;

/// <summary>
/// The standing poll: about once a minute per live server, one pop-up per take, nothing kept for a
/// server that is gone. Written, not run.
/// </summary>
public sealed class StandingWatcherTests
{
    private static readonly ServerPairing Cats = new("cats", new Uri("https://modbot.example"), "token", "grp_cats") { ManagedGroupName = "Cat Lounge" };
    private static readonly ServerPairing Dogs = new("dogs", new Uri("https://dogs.example"), "token", "grp_dogs");

    private readonly FakeClock _clock = new();
    private readonly PopUps _popUps;
    private readonly FakeClient _client = new();
    private readonly StandingWatcher _watcher;

    public StandingWatcherTests()
    {
        _popUps = new PopUps(_clock);
        _watcher = new StandingWatcher(_client, _popUps, _clock);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StandingReport WithTaken(params string[] ids)
        => new([], ids.Select(id => new StandingTaken(id, "Mod", "Clips not ready", new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero))).ToList());

    [Fact]
    public async Task ALivePairing_IsReadAtOnce_AndKept()
    {
        _client.Answers["cats"] = WithTaken();

        await _watcher.PumpAsync([Cats], Ct);

        Assert.Equal(1, _client.Reads);
        Assert.NotNull(_watcher.Latest("cats"));
    }

    [Fact]
    public async Task AReadWithinAMinute_IsNotRepeated_ButOneAfterIt_Is()
    {
        _client.Answers["cats"] = WithTaken();

        await _watcher.PumpAsync([Cats], Ct);
        _clock.Advance(TimeSpan.FromSeconds(30));
        await _watcher.PumpAsync([Cats], Ct);
        Assert.Equal(1, _client.Reads);

        _clock.Advance(TimeSpan.FromSeconds(31));
        await _watcher.PumpAsync([Cats], Ct);
        Assert.Equal(2, _client.Reads);
    }

    [Fact]
    public async Task ATake_ShowsOnePopUp_NamingTheGroup_EvenWhenReadAgain()
    {
        _client.Answers["cats"] = WithTaken("g1");

        await _watcher.PumpAsync([Cats], Ct);
        _popUps.ClearAll();
        _clock.Advance(TimeSpan.FromMinutes(2));
        await _watcher.PumpAsync([Cats], Ct);

        Assert.Empty(_popUps.Current());

        _client.Answers["cats"] = WithTaken("g1", "g2");
        _clock.Advance(TimeSpan.FromMinutes(2));
        await _watcher.PumpAsync([Cats], Ct);

        var shown = Assert.Single(_popUps.Current());
        Assert.Equal("role-taken:g2", shown.Id);
        Assert.Equal("Role taken · Cat Lounge", shown.Heading);
    }

    [Fact]
    public async Task ATakeShownBeforeARestart_ShowsNothingAgain_AndANewTakeIsSaved()
    {
        List<string>? saved = null;
        var restarted = new StandingWatcher(_client, _popUps, _clock, ["g1"], ids => saved = [.. ids]);
        _client.Answers["cats"] = WithTaken("g1");

        await restarted.PumpAsync([Cats], Ct);
        Assert.Empty(_popUps.Current());
        Assert.Null(saved);

        _client.Answers["cats"] = WithTaken("g1", "g2");
        _clock.Advance(TimeSpan.FromMinutes(2));
        await restarted.PumpAsync([Cats], Ct);

        Assert.Equal("role-taken:g2", Assert.Single(_popUps.Current()).Id);
        Assert.Equal(["g1", "g2"], saved);
    }

    [Fact]
    public async Task AnUnreadableAnswer_KeepsTheOldOne_AndWaitsAMinute()
    {
        _client.Answers["cats"] = WithTaken();
        await _watcher.PumpAsync([Cats], Ct);
        var before = _watcher.Latest("cats");

        _client.Answers["cats"] = null;
        _clock.Advance(TimeSpan.FromMinutes(1));
        await _watcher.PumpAsync([Cats], Ct);
        await _watcher.PumpAsync([Cats], Ct);

        Assert.Same(before, _watcher.Latest("cats"));
        Assert.Equal(2, _client.Reads);
    }

    [Fact]
    public async Task APairingNoLongerLive_IsForgotten()
    {
        _client.Answers["cats"] = WithTaken();
        _client.Answers["dogs"] = WithTaken();
        await _watcher.PumpAsync([Cats, Dogs], Ct);

        await _watcher.PumpAsync([Dogs], Ct);

        Assert.Null(_watcher.Latest("cats"));
        Assert.NotNull(_watcher.Latest("dogs"));
    }

    private sealed class FakeClient : IStandingClient
    {
        public Dictionary<string, StandingReport?> Answers { get; } = [];

        public int Reads { get; private set; }

        public Task<StandingReport?> GetAsync(ServerPairing pairing, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(Answers.GetValueOrDefault(pairing.ServerId));
        }
    }
}
