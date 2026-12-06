using Modbot.Companion.Clips;

namespace Modbot.Companion.Tests.Clips;

/// <summary>
/// The two switches that save the last few minutes without a press: a possible-crash card and the
/// moderator's own Ask for help. Both off by default, both silent while Clips is off, and both
/// honest when nothing is being kept.
/// </summary>
public class ClipAutomaticRuleTests
{
    private static ClipsStatus Status(ClipSettings settings, ClipRecordingState state) => ClipsStatus.None with
    {
        Settings = settings,
        State = state,
    };

    [Theory]
    [InlineData(ClipAutomaticReason.PossibleCrash)]
    [InlineData(ClipAutomaticReason.AskedForHelp)]
    public void NothingHappensWhileTheSwitchesAreOff(ClipAutomaticReason reason)
    {
        var clips = Status(new ClipSettings(On: true), ClipRecordingState.Recording);

        Assert.Equal(ClipAutomaticAnswer.Nothing, ClipAutomaticRule.Decide(clips, reason));
    }

    [Theory]
    [InlineData(ClipAutomaticReason.PossibleCrash)]
    [InlineData(ClipAutomaticReason.AskedForHelp)]
    public void NothingHappensWhileClipsIsOffEvenWithTheSwitchTicked(ClipAutomaticReason reason)
    {
        var settings = new ClipSettings(On: false, SaveOnCrash: true, SaveOnHelp: true);

        Assert.False(ClipAutomaticRule.IsWanted(settings, reason));
        Assert.Equal(
            ClipAutomaticAnswer.Nothing,
            ClipAutomaticRule.Decide(Status(settings, ClipRecordingState.Off), reason));
    }

    [Fact]
    public void EachSwitchOnlyAnswersItsOwnMoment()
    {
        var crashOnly = new ClipSettings(On: true, SaveOnCrash: true);
        var helpOnly = new ClipSettings(On: true, SaveOnHelp: true);

        Assert.True(ClipAutomaticRule.IsWanted(crashOnly, ClipAutomaticReason.PossibleCrash));
        Assert.False(ClipAutomaticRule.IsWanted(crashOnly, ClipAutomaticReason.AskedForHelp));
        Assert.True(ClipAutomaticRule.IsWanted(helpOnly, ClipAutomaticReason.AskedForHelp));
        Assert.False(ClipAutomaticRule.IsWanted(helpOnly, ClipAutomaticReason.PossibleCrash));
    }

    [Theory]
    [InlineData(ClipAutomaticReason.PossibleCrash)]
    [InlineData(ClipAutomaticReason.AskedForHelp)]
    public void ATickedSwitchSavesWhenTheLastMinutesAreBeingKept(ClipAutomaticReason reason)
    {
        var settings = new ClipSettings(On: true, SaveOnCrash: true, SaveOnHelp: true);

        Assert.Equal(
            ClipAutomaticAnswer.Save,
            ClipAutomaticRule.Decide(Status(settings, ClipRecordingState.Recording), reason));
    }

    [Theory]
    [InlineData(ClipRecordingState.Waiting)]
    [InlineData(ClipRecordingState.NoWindow)]
    [InlineData(ClipRecordingState.NothingRecordedYet)]
    [InlineData(ClipRecordingState.NotOnThisMachine)]
    [InlineData(ClipRecordingState.FolderUnusable)]
    public void ATickedSwitchSaysSoWhenNothingIsBeingKept(ClipRecordingState state)
    {
        // Most often the moderator's own VRChat went down and the recorder went with it.
        var settings = new ClipSettings(On: true, SaveOnCrash: true, SaveOnHelp: true);

        Assert.Equal(
            ClipAutomaticAnswer.CannotSave,
            ClipAutomaticRule.Decide(Status(settings, state), ClipAutomaticReason.PossibleCrash));
    }

    [Fact]
    public void TheJournalLineNamesTheMomentAndTheReason()
    {
        var crash = ClipAutomaticRule.WhyNot(ClipAutomaticReason.PossibleCrash, ClipRecordingState.Waiting);
        var help = ClipAutomaticRule.WhyNot(ClipAutomaticReason.AskedForHelp, ClipRecordingState.FolderUnusable);

        Assert.Contains("possible crash", crash, StringComparison.Ordinal);
        Assert.Contains("VRChat is not running", crash, StringComparison.Ordinal);
        Assert.Contains("asked for help", help, StringComparison.Ordinal);
        Assert.Contains("folder cannot be used", help, StringComparison.Ordinal);
    }
}
