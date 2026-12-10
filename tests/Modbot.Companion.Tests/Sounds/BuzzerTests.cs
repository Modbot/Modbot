using Modbot.Companion.Presentation;
using Modbot.Companion.Sounds;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.Sounds;

/// <summary>
/// When a buzz is asked for: only for a ticked kind, never at strength nothing, never twice inside
/// a second, and the Try button always. Nothing here needs SteamVR; the buzz is a delegate that
/// writes down the strength it was given.
/// </summary>
public class BuzzerTests
{
    private readonly FakeClock _clock = new();
    private readonly List<int> _buzzes = [];

    private NotificationSettings _settings = new();
    private NotificationFilters _filters = NotificationFilters.Default;

    private Buzzer Make() => new(
        strength =>
        {
            _buzzes.Add(strength);
            return true;
        },
        () => _settings,
        () => _filters,
        _clock);

    [Theory]
    [InlineData(NotificationKind.FlaggedJoin)]
    [InlineData(NotificationKind.Problem)]
    [InlineData(NotificationKind.HelpCall)]
    public void ATickedKindBuzzesAtTheChosenStrength(NotificationKind kind)
    {
        _settings = new NotificationSettings(BuzzStrength: 80);

        Assert.True(Make().Ask(kind));

        Assert.Equal([80], _buzzes);
    }

    [Theory]
    [InlineData(NotificationKind.Joined)]
    [InlineData(NotificationKind.AlreadyThere)]
    [InlineData(NotificationKind.Left)]
    [InlineData(NotificationKind.ChangedAvatar)]
    [InlineData(NotificationKind.LogStopped)]
    public void AKindThatIsNotTickedDoesNotBuzz(NotificationKind kind)
    {
        Assert.False(Make().Ask(kind));

        Assert.Empty(_buzzes);
    }

    [Fact]
    public void TakingTheTickOffStopsTheBuzzForThatKind()
    {
        _filters = NotificationFilters.Default.With(NotificationWay.Buzz, NotificationKind.HelpCall, false);

        var buzzer = Make();

        Assert.False(buzzer.Ask(NotificationKind.HelpCall));
        Assert.True(buzzer.Ask(NotificationKind.Problem));
        Assert.Single(_buzzes);
    }

    [Fact]
    public void TheMiddleStrengthIsTheDefault()
    {
        Assert.True(Make().Ask(NotificationKind.FlaggedJoin));

        Assert.Equal([NotificationSettings.DefaultBuzzStrength], _buzzes);
        Assert.Equal(50, NotificationSettings.DefaultBuzzStrength);
    }

    [Fact]
    public void StrengthNothingNeverBuzzes()
    {
        _settings = new NotificationSettings(BuzzStrength: 0);

        Assert.False(Make().Ask(NotificationKind.Problem));

        Assert.Empty(_buzzes);
    }

    [Fact]
    public void AStrengthOutsideTheSliderIsHeldInsideIt()
    {
        _settings = new NotificationSettings(BuzzStrength: 400);

        Assert.True(Make().Ask(NotificationKind.Problem));

        Assert.Equal([100], _buzzes);
    }

    [Fact]
    public void TheSameThingNoticedTwiceIsOneBuzz()
    {
        var buzzer = Make();

        Assert.True(buzzer.Ask(NotificationKind.FlaggedJoin));

        _clock.Advance(TimeSpan.FromMilliseconds(400));

        Assert.False(buzzer.Ask(NotificationKind.FlaggedJoin));
        Assert.Single(_buzzes);
    }

    [Fact]
    public void ABuzzHeldBackIsDroppedNotQueued()
    {
        var buzzer = Make();
        buzzer.Ask(NotificationKind.FlaggedJoin);

        _clock.Advance(TimeSpan.FromMilliseconds(400));
        buzzer.Ask(NotificationKind.Problem);

        // The held-back one does not come out later on its own.
        _clock.Advance(Buzzer.MinimumGap);

        Assert.Single(_buzzes);
    }

    [Fact]
    public void ASecondLaterTheNextBuzzGoesThrough()
    {
        var buzzer = Make();
        buzzer.Ask(NotificationKind.FlaggedJoin);

        _clock.Advance(Buzzer.MinimumGap);

        Assert.True(buzzer.Ask(NotificationKind.Problem));
        Assert.Equal(2, _buzzes.Count);
    }

    [Fact]
    public void AHeldBackBuzzDoesNotPushTheGapOut()
    {
        var buzzer = Make();
        buzzer.Ask(NotificationKind.FlaggedJoin);

        _clock.Advance(TimeSpan.FromMilliseconds(600));
        buzzer.Ask(NotificationKind.Problem);

        // 1.2 s after the first buzz, 0.6 s after the one that was dropped.
        _clock.Advance(TimeSpan.FromMilliseconds(600));

        Assert.True(buzzer.Ask(NotificationKind.HelpCall));
    }

    [Fact]
    public void TheTryButtonBuzzesWhateverTheTicksAndTheGapSay()
    {
        _filters = NotificationFilters.Nothing;
        _settings = new NotificationSettings(BuzzStrength: 30);

        var buzzer = Make();
        buzzer.Try();
        buzzer.Try();

        Assert.Equal([30, 30], _buzzes);
    }

    [Fact]
    public void TheTryButtonBuzzesEvenAtStrengthNothingSoThePersonSeesNothingHappen()
    {
        _settings = new NotificationSettings(BuzzStrength: 0);

        Make().Try();

        Assert.Equal([0], _buzzes);
    }

    [Fact]
    public void AFlaggedJoinRightAfterTheTryButtonWaitsOutTheGap()
    {
        var buzzer = Make();
        buzzer.Try();

        Assert.False(buzzer.Ask(NotificationKind.FlaggedJoin));
        Assert.Single(_buzzes);
    }

    [Fact]
    public void TheTestButtonOnTheSoundCardBuzzesLikeAnyTickedKind()
    {
        // The Test kind is never filtered: a person pressed a button and is waiting for the answer.
        _filters = NotificationFilters.Nothing;

        Assert.True(Make().Ask(NotificationKind.Test));
    }
}
