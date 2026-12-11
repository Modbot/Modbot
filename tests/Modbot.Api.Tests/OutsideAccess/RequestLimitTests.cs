using Modbot.Api.Features.OutsideAccess;
using Modbot.TestSupport;

namespace Modbot.Api.Tests.OutsideAccess;

/// <summary>
/// The counting behind the limits on what answers without a sign-in. A fake clock moves time, so
/// nothing here waits. No database.
/// </summary>
public class RequestLimitTests
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static (RequestLimit Limit, FakeClock Clock) Start()
    {
        var clock = new FakeClock();
        return (new RequestLimit(clock), clock);
    }

    [Fact]
    public void TheRequestAfterTheLimit_IsRefused_AndSaysWhenTheOldestFallsOut()
    {
        var (limit, clock) = Start();

        for (var i = 0; i < 3; i++)
        {
            Assert.True(limit.Take("g", "a", 3, Minute).Allowed);
            clock.Advance(TimeSpan.FromSeconds(10));
        }

        // The first of the three was counted 30 seconds ago, so it falls out in another 30.
        var verdict = limit.Take("g", "a", 3, Minute);

        Assert.False(verdict.Allowed);
        Assert.Equal(TimeSpan.FromSeconds(30), verdict.RetryAfter);
    }

    [Fact]
    public void Check_SaysWhatTakeWouldSay_WithoutCounting()
    {
        var (limit, _) = Start();

        for (var i = 0; i < 10; i++)
            Assert.True(limit.Check("g", "a", 2, Minute).Allowed);

        Assert.True(limit.Take("g", "a", 2, Minute).Allowed);
        Assert.True(limit.Check("g", "a", 2, Minute).Allowed);
        Assert.True(limit.Take("g", "a", 2, Minute).Allowed);

        var verdict = limit.Check("g", "a", 2, Minute);

        Assert.False(verdict.Allowed);
        Assert.Equal(Minute, verdict.RetryAfter);
    }

    [Fact]
    public void AllowedRequests_AnswerWithNoWait()
    {
        var (limit, _) = Start();

        var verdict = limit.Take("g", "a", 3, Minute);

        Assert.True(verdict.Allowed);
        Assert.Equal(TimeSpan.Zero, verdict.RetryAfter);
        Assert.False(verdict.LogIt);
    }

    [Fact]
    public void WhenTheWindowHasPassed_TheVisitorIsLetInAgain()
    {
        var (limit, clock) = Start();

        for (var i = 0; i < 3; i++)
            limit.Take("g", "a", 3, Minute);

        Assert.False(limit.Take("g", "a", 3, Minute).Allowed);

        clock.Advance(Minute);

        Assert.True(limit.Take("g", "a", 3, Minute).Allowed);
    }

    [Fact]
    public void ARefusedRequestIsNotCounted_SoHammeringNeverExtendsTheWait()
    {
        var (limit, clock) = Start();

        for (var i = 0; i < 3; i++)
            limit.Take("g", "a", 3, Minute);

        for (var i = 0; i < 1000; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(50));
            Assert.False(limit.Take("g", "a", 3, Minute).Allowed);
        }

        // 50 seconds of hammering so far; ten more seconds is a whole minute since the three.
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.True(limit.Take("g", "a", 3, Minute).Allowed);
    }

    [Fact]
    public void AnotherVisitor_IsNotAffected()
    {
        var (limit, _) = Start();

        for (var i = 0; i < 3; i++)
            limit.Take("g", "a", 3, Minute);

        Assert.False(limit.Take("g", "a", 3, Minute).Allowed);
        Assert.True(limit.Take("g", "b", 3, Minute).Allowed);
    }

    [Fact]
    public void AnotherGroup_CountsApart()
    {
        var (limit, _) = Start();

        for (var i = 0; i < 3; i++)
            limit.Take("one", "a", 3, Minute);

        Assert.False(limit.Take("one", "a", 3, Minute).Allowed);
        Assert.True(limit.Take("two", "a", 3, Minute).Allowed);
    }

    [Fact]
    public void EveryoneWhoseAddressIsUnknown_SharesOneBucket()
    {
        var (limit, _) = Start();

        // The caller passes the same name for all of them, so the third is the fourth's neighbour.
        for (var i = 0; i < 3; i++)
            Assert.True(limit.Take("g", OutsideLimits.UnknownVisitor, 3, Minute).Allowed);

        Assert.False(limit.Take("g", OutsideLimits.UnknownVisitor, 3, Minute).Allowed);
        Assert.Equal(1, limit.Held);
    }

    [Fact]
    public void ALimitOverAnHour_HoldsForAnHour()
    {
        var (limit, clock) = Start();
        var hour = TimeSpan.FromHours(1);

        for (var i = 0; i < 10; i++)
            limit.Take("g", "a", 10, hour);

        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.False(limit.Take("g", "a", 10, hour).Allowed);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limit.Take("g", "a", 10, hour).Allowed);
    }

    [Fact]
    public void OnlyTheFirstRefusalInAMinuteIsToBeLogged()
    {
        var (limit, clock) = Start();
        var tenMinutes = TimeSpan.FromMinutes(10);

        limit.Take("g", "a", 1, tenMinutes);
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.True(limit.Take("g", "a", 1, tenMinutes).LogIt);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(limit.Take("g", "a", 1, tenMinutes).LogIt);

        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.False(limit.Take("g", "a", 1, tenMinutes).LogIt);

        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(limit.Take("g", "a", 1, tenMinutes).LogIt);
    }

    [Fact]
    public void ARefusalIsToBeLoggedOncePerVisitorAndGroup()
    {
        var (limit, _) = Start();

        foreach (var (group, who) in new[] { ("one", "a"), ("one", "b"), ("two", "a") })
        {
            limit.Take(group, who, 1, Minute);
            Assert.True(limit.Take(group, who, 1, Minute).LogIt, $"{group} {who}");
        }
    }

    [Fact]
    public void RefusalsAreCountedPerGroup_AndAgeOutAfterAnHour()
    {
        var (limit, clock) = Start();

        // Set the clock off the minute's edge, so the arithmetic below is not about rounding.
        clock.Advance(TimeSpan.FromSeconds(1));

        var twoHours = TimeSpan.FromHours(2);
        limit.Take("one", "a", 1, twoHours);
        limit.Take("two", "a", 1, twoHours);

        for (var i = 0; i < 3; i++)
            limit.Take("one", "a", 1, twoHours);

        limit.Take("two", "a", 1, twoHours);

        Assert.Equal(3, limit.RefusedInLastHour("one"));
        Assert.Equal(1, limit.RefusedInLastHour("two"));
        Assert.Equal(0, limit.RefusedInLastHour("never-asked"));

        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(3, limit.RefusedInLastHour("one"));

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, limit.RefusedInLastHour("one"));
        Assert.Equal(0, limit.RefusedInLastHour("two"));
    }

    [Fact]
    public void AllowedRequests_AreNotCountedAsRefused()
    {
        var (limit, _) = Start();

        for (var i = 0; i < 5; i++)
            limit.Take("g", "a", 10, Minute);

        Assert.Equal(0, limit.RefusedInLastHour("g"));
    }

    [Fact]
    public void CountersThatHaveNothingLeftToCount_AreSweptOut()
    {
        var (limit, clock) = Start();

        // Far more visitors than a sweep waits for.
        const int visitors = RequestLimit.SweepAfter + 500;
        for (var i = 0; i < visitors; i++)
            limit.Take("g", $"visitor-{i}", 5, Minute);

        Assert.True(limit.Held >= visitors, $"Held {limit.Held}, expected at least {visitors}.");

        // Every one of them is over; one visitor keeps asking, which is what pays for the sweep.
        clock.Advance(TimeSpan.FromMinutes(5));

        for (var i = 0; i < visitors * 2; i++)
            limit.Take("g", "the-one-still-asking", 100_000, Minute);

        Assert.Equal(1, limit.Held);
    }

    [Fact]
    public void ACounterStillInsideItsWindow_IsNotSweptOut()
    {
        var (limit, _) = Start();

        for (var i = 0; i < 3; i++)
            limit.Take("g", "a", 3, Minute);

        // Enough calls from others to run a sweep (the time has not moved).
        for (var i = 0; i < RequestLimit.SweepAfter * 2; i++)
            limit.Take("g", "other", 100_000, Minute);

        Assert.False(limit.Take("g", "a", 3, Minute).Allowed);
    }
}
