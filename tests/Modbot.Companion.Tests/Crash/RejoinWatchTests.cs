using Modbot.Companion.Crash;
using Modbot.Companion.Instances;
using Modbot.TestSupport;

namespace Modbot.Companion.Tests.Crash;

/// <summary>
/// Noticing that VRChat closed while the moderator was in a group instance: only after the log was
/// seen live, only for a group instance, and not after the PC slept.
/// </summary>
public class RejoinWatchTests
{
    private readonly FakeClock _clock = new();

    private RejoinWatch Watch() => new(_clock);

    private static InstanceLocation Group()
    {
        Assert.True(InstanceLocation.TryParse("wrld_cat:98874~group(grp_cats)~groupAccessType(public)", out var location));
        return location;
    }

    private static InstanceLocation Friends()
    {
        Assert.True(InstanceLocation.TryParse("wrld_cat:98874~friends(usr_cat)", out var location));
        return location;
    }

    private void Second(RejoinWatch watch, bool live, InstanceLocation? current)
    {
        _clock.Advance(TimeSpan.FromSeconds(1));
        watch.Look(live, current);
    }

    [Fact]
    public void ALogThatGoesQuietInAGroupInstanceGivesThatInstance()
    {
        var watch = Watch();

        Second(watch, true, Group());
        Assert.Null(watch.Lost);

        Second(watch, false, null);

        Assert.NotNull(watch.Lost);
        Assert.Equal("wrld_cat", watch.Lost.WorldId);
        Assert.Equal("98874", watch.Lost.InstanceId);
    }

    [Fact]
    public void ALogNeverSeenLiveGivesNothing()
    {
        // A days-old group instance still in the last log after the companion restarted.
        var watch = Watch();

        Second(watch, false, Group());
        Second(watch, false, Group());

        Assert.Null(watch.Lost);
    }

    [Fact]
    public void AnInstanceThatIsNotAGroupInstanceGivesNothing()
    {
        var watch = Watch();

        Second(watch, true, Friends());
        Second(watch, false, null);

        Assert.Null(watch.Lost);
    }

    [Fact]
    public void LeavingTheGroupInstanceBeforeTheLogGoesQuietGivesNothing()
    {
        var watch = Watch();

        Second(watch, true, Group());
        Second(watch, true, Friends());
        Second(watch, false, null);

        Assert.Null(watch.Lost);
    }

    [Fact]
    public void TheLogComingBackClearsIt()
    {
        var watch = Watch();

        Second(watch, true, Group());
        Second(watch, false, null);
        Assert.NotNull(watch.Lost);

        Second(watch, true, Group());

        Assert.Null(watch.Lost);
    }

    [Fact]
    public void AGapOfOverAMinuteBetweenLooksMeansThePcSleptAndGivesNothing()
    {
        var watch = Watch();

        Second(watch, true, Group());
        _clock.Advance(RejoinWatch.LongestGap + TimeSpan.FromSeconds(1));
        watch.Look(false, null);

        Assert.Null(watch.Lost);
    }

    [Fact]
    public void ItIsStillThereOnTheNextLookAfterTheLogWentQuiet()
    {
        var watch = Watch();

        Second(watch, true, Group());
        Second(watch, false, null);
        Second(watch, false, null);

        Assert.NotNull(watch.Lost);
    }

    [Fact]
    public void DoneStopsOfferingIt()
    {
        var watch = Watch();

        Second(watch, true, Group());
        Second(watch, false, null);
        watch.Done();
        Second(watch, false, null);

        Assert.Null(watch.Lost);
    }
}
