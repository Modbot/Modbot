using Modbot.Companion.Dictation;
using Modbot.Companion.Listening;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.Listening;

/// <summary>
/// How loud the open microphone is, and when it is called silent: what the Listening card shows
/// a moderator whose phrase did nothing.
/// </summary>
public class MicrophoneLevelTests
{
    private readonly FakeClock _clock = new();

    private MicrophoneLevel Opened()
    {
        var level = new MicrophoneLevel(_clock);
        level.Open();
        return level;
    }

    [Fact]
    public void AMicrophoneThatIsNotOpenHasNoLevelAndIsNotCalledSilent()
    {
        var level = new MicrophoneLevel(_clock);

        level.Heard(0.5f);
        _clock.Advance(MicrophoneLevel.NoSoundAfter * 3);

        Assert.Equal(0, level.Step);
        Assert.False(level.NoSound);
    }

    [Fact]
    public void ALoudStretchShowsAsSomeBarsAndAQuietOneAsFewer()
    {
        var level = Opened();

        level.Heard(0.5f);
        var loud = level.Step;

        level.Heard(0.01f);
        var quiet = level.Step;

        Assert.InRange(loud, 1, DictationController.LevelSteps);
        Assert.InRange(quiet, 0, loud - 1);
        Assert.Equal(DictationController.StepOf(0.01f), quiet);
    }

    [Fact]
    public void TheLevelFallsToNothingWhenNoMoreSoundArrives()
    {
        // Windows sends nothing at all for a stretch it calls silent, so the meter cannot wait to
        // be told it dropped: it is read from the clock.
        var level = Opened();

        level.Heard(0.5f);
        Assert.True(level.Step > 0);

        _clock.Advance(MicrophoneLevel.Hold);

        Assert.Equal(0, level.Step);
    }

    [Fact]
    public void AMicrophoneThatSendsNothingForTenSecondsIsCalledSilent()
    {
        var level = Opened();

        _clock.Advance(MicrophoneLevel.NoSoundAfter - TimeSpan.FromSeconds(1));
        Assert.False(level.NoSound);

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(level.NoSound);
    }

    [Fact]
    public void ExactZerosCountAsNoSoundJustLikeNothing()
    {
        var level = Opened();

        for (var i = 0; i < 100; i++)
        {
            level.Heard(0f);
            _clock.Advance(TimeSpan.FromMilliseconds(200));
        }

        Assert.True(level.NoSound);
    }

    [Fact]
    public void AnyRealSoundStartsTheCountAgain()
    {
        var level = Opened();

        _clock.Advance(MicrophoneLevel.NoSoundAfter);
        Assert.True(level.NoSound);

        level.Heard(0.05f);

        Assert.False(level.NoSound);

        _clock.Advance(MicrophoneLevel.NoSoundAfter);
        Assert.True(level.NoSound);
    }

    [Fact]
    public void AQuietRoomIsNotSilence()
    {
        // The floor is far below the hiss of a working microphone in a quiet room, so one is not
        // called silent only because nobody is talking.
        var level = Opened();

        for (var i = 0; i < 100; i++)
        {
            level.Heard(0.002f);
            _clock.Advance(TimeSpan.FromMilliseconds(200));
        }

        Assert.False(level.NoSound);
    }

    [Fact]
    public void ClosingTheMicrophoneEndsBothTheLevelAndTheSilence()
    {
        var level = Opened();

        level.Heard(0.5f);
        _clock.Advance(MicrophoneLevel.NoSoundAfter);
        level.Close();

        Assert.Equal(0, level.Step);
        Assert.False(level.NoSound);
    }

    [Fact]
    public void OpeningItAgainStartsTheWaitFromThen()
    {
        var level = Opened();

        _clock.Advance(MicrophoneLevel.NoSoundAfter);
        Assert.True(level.NoSound);

        level.Close();
        level.Open();

        Assert.False(level.NoSound);
    }
}
