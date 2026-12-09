using Modbot.Companion.Standing;
using Modbot.Shared.Standing;
using StandingReport = Modbot.Shared.Standing.Standing;

namespace Modbot.Companion.Tests.Standing;

/// <summary>Why the test clip failed, put on the cross that asks for one. Written, not run.</summary>
public sealed class StandingTestClipTests
{
    private static StandingReport Report(bool met) => new(
        [new StandingRule("Mod", false,
        [
            new StandingCondition("Clips ready", met, met ? null : "Clips turned off", met ? null : "Press Test clip", met ? null : FixKeys.TestClip, null, null, null),
            new StandingCondition("Warnings", false, "Too many", "Wait", null, 3, 2, 7),
        ])],
        []);

    [Fact]
    public void AFailure_IsOnTheTestClipCross_AsItsReasonAndItsFix_AndNothingElseChanges()
    {
        var shown = StandingTestClip.WithFailure(Report(met: false), "Nothing was recorded")!;

        var clips = shown.Rules[0].Conditions[0];
        Assert.Equal("Nothing was recorded", clips.Reason);
        Assert.Equal("Nothing was recorded", clips.Fix);
        Assert.Equal(FixKeys.TestClip, clips.FixKey);
        Assert.Equal("Too many", shown.Rules[0].Conditions[1].Reason);
    }

    [Fact]
    public void WithoutAFailure_OrWithoutThatCross_TheStandingIsTheSameOne()
    {
        var failing = Report(met: false);
        var ticked = Report(met: true);

        Assert.Same(failing, StandingTestClip.WithFailure(failing, null));
        Assert.Same(failing, StandingTestClip.WithFailure(failing, " "));
        Assert.Same(ticked, StandingTestClip.WithFailure(ticked, "Nothing was recorded"));
        Assert.Null(StandingTestClip.WithFailure(null, "Nothing was recorded"));
    }
}
