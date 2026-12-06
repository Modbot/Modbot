using Modbot.Companion.Clips;
using Modbot.Companion.Pipeline;

namespace Modbot.Companion.Tests.Clips;

/// <summary>
/// When the client keeps the last few minutes, and — far more importantly — when it does not.
/// </summary>
/// <remarks>
/// These are the rules the rewritten promise in <c>Program.cs</c> makes to a moderator: off unless
/// switched on, and nothing recorded unless VRChat is running. They are a test rather than a
/// paragraph for the same reason the screen-capture ban was.
/// </remarks>
public class ClipRecordingRuleTests
{
    private static readonly ClipsFolderCheck Good = new(@"C:\Videos\Modbot Clips", null);

    private static readonly ClipsFolderCheck Bad = new(@"C:\Videos\Modbot Clips", "Nothing can be written to that folder.");

    [Theory]
    [InlineData(LogHealthStatus.Idle)]
    [InlineData(LogHealthStatus.Healthy)]
    [InlineData(LogHealthStatus.NotUnderstood)]
    public void NothingIsRecordedWhileTheSwitchIsOff(LogHealthStatus log)
    {
        // Whatever VRChat is doing. Off is a person saying they do not want this, and the honest
        // answer is to do none of the work.
        var state = ClipRecordingRule.Decide(ClipSettings.Default, log, Good, supported: true);

        Assert.Equal(ClipRecordingState.Off, state);
        Assert.False(ClipRecordingRule.ShouldRecord(state));
    }

    [Fact]
    public void WithTheSwitchOnAndVRChatRunningItRecords()
    {
        var state = ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.Healthy,
            Good,
            supported: true);

        Assert.Equal(ClipRecordingState.Recording, state);
        Assert.True(ClipRecordingRule.ShouldRecord(state));
    }

    [Fact]
    public void WithTheSwitchOnAndVRChatNotRunningItWaits()
    {
        // The point of the rule. A moderator who switched this on for VRChat did not switch it on
        // for the rest of what they do on their PC.
        var state = ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.Idle,
            Good,
            supported: true);

        Assert.Equal(ClipRecordingState.Waiting, state);
        Assert.False(ClipRecordingRule.ShouldRecord(state));
    }

    [Fact]
    public void ALogTheClientNoLongerUnderstandsStillCountsAsVRChatRunning()
    {
        // Lines are arriving, so the moderator is in a world. A client that needs updating should
        // not also quietly stop the recording somebody switched on.
        var state = ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.NotUnderstood,
            Good,
            supported: true);

        Assert.Equal(ClipRecordingState.Recording, state);
    }

    [Fact]
    public void AFolderThatCannotBeWrittenToStopsItAndSaysSo()
    {
        var state = ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.Healthy,
            Bad,
            supported: true);

        Assert.Equal(ClipRecordingState.FolderUnusable, state);
        Assert.False(ClipRecordingRule.ShouldRecord(state));
    }

    [Fact]
    public void AMachineThatCannotRecordSaysThatRatherThanFailingQuietly()
    {
        var state = ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.Healthy,
            Good,
            supported: false);

        Assert.Equal(ClipRecordingState.NotOnThisMachine, state);
    }

    [Fact]
    public void AMachineThatCannotRecordIsStillOffWhenTheSwitchIsOff()
    {
        // "Off" beats "not available": a moderator who never turned this on is not told their
        // machine is deficient at something they did not ask for.
        var state = ClipRecordingRule.Decide(ClipSettings.Default, LogHealthStatus.Healthy, Good, supported: false);

        Assert.Equal(ClipRecordingState.Off, state);
    }

    [Fact]
    public void ARecorderThatAlreadyFailedIsNotTriedAgainEverySecond()
    {
        var state = ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.Healthy,
            Good,
            supported: true,
            failed: true);

        Assert.Equal(ClipRecordingState.Failed, state);
        Assert.False(ClipRecordingRule.ShouldRecord(state));
    }

    [Fact]
    public void SavingIsOnlyOfferedWhileSomethingIsActuallyBeingKept()
    {
        Assert.False(ClipsStatus.None.CanSave);

        Assert.False((ClipsStatus.None with { State = ClipRecordingState.Waiting }).CanSave);
        Assert.False((ClipsStatus.None with { State = ClipRecordingState.NoWindow }).CanSave);
        Assert.False((ClipsStatus.None with { State = ClipRecordingState.NothingRecordedYet }).CanSave);
        Assert.False((ClipsStatus.None with { State = ClipRecordingState.MinimisedNothingRecordedYet }).CanSave);
        Assert.False((ClipsStatus.None with { State = ClipRecordingState.Failed }).CanSave);
        Assert.True((ClipsStatus.None with { State = ClipRecordingState.Recording }).CanSave);
        Assert.True((ClipsStatus.None with { State = ClipRecordingState.RecordingOlderWay }).CanSave);
        Assert.True((ClipsStatus.None with { State = ClipRecordingState.VRChatMinimised }).CanSave);
    }

    private static ClipRecordingState Recorder(
        bool windowFound,
        bool pictureTaken,
        bool windowMinimised,
        ClipPictureSource? source)
        => ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.Healthy,
            Good,
            supported: true,
            windowFound: windowFound,
            pictureTaken: pictureTaken,
            windowMinimised: windowMinimised,
            pictureSource: source);

    [Fact]
    public void AMinimisedWindowWithAPictureTakenIsHeldAndCanBeSaved()
    {
        var state = Recorder(true, true, true, ClipPictureSource.WindowCapture);

        Assert.Equal(ClipRecordingState.VRChatMinimised, state);
        Assert.True((ClipsStatus.None with { State = state }).CanSave);
    }

    [Fact]
    public void AMinimisedWindowWithNoPictureTakenHasNothingToSave()
    {
        var state = Recorder(true, false, true, ClipPictureSource.WindowCapture);

        Assert.Equal(ClipRecordingState.MinimisedNothingRecordedYet, state);
        Assert.False((ClipsStatus.None with { State = state }).CanSave);
    }

    [Fact]
    public void ANewRecorderMinimisedFromTheStartIsMinimisedNotStopped()
    {
        // The recorder is up and waiting for a window it has seen is minimised. It used to be
        // reported as a recorder that is not running.
        var state = Recorder(true, false, true, ClipPictureSource.DesktopCopy);

        Assert.Equal(ClipRecordingState.MinimisedNothingRecordedYet, state);
    }

    [Fact]
    public void NotHavingTheWindowBeatsBeingMinimised()
    {
        Assert.Equal(ClipRecordingState.NoWindow, Recorder(false, false, true, null));
    }

    [Fact]
    public void ThePictureComingFromACopyOfTheScreenIsTheOlderWay()
    {
        var state = Recorder(true, true, false, ClipPictureSource.DesktopCopy);

        Assert.Equal(ClipRecordingState.RecordingOlderWay, state);
        Assert.True((ClipsStatus.None with { State = state }).CanSave);
    }

    [Fact]
    public void ThePictureComingFromTheWindowItselfIsRecording()
    {
        Assert.Equal(
            ClipRecordingState.Recording,
            Recorder(true, true, false, ClipPictureSource.WindowCapture));
    }

    [Fact]
    public void NothingCapturedYetBeatsTheOlderWay()
    {
        Assert.Equal(
            ClipRecordingState.NothingRecordedYet,
            Recorder(true, false, false, ClipPictureSource.DesktopCopy));
    }

    [Fact]
    public void TheMinimisedAndOlderWayStatesKeepTheRecorderUp()
    {
        Assert.True(ClipRecordingRule.ShouldRecord(ClipRecordingState.VRChatMinimised));
        Assert.True(ClipRecordingRule.ShouldRecord(ClipRecordingState.MinimisedNothingRecordedYet));
        Assert.True(ClipRecordingRule.ShouldRecord(ClipRecordingState.RecordingOlderWay));
    }

    [Theory]
    [InlineData(ClipRecordingState.Recording, true)]
    [InlineData(ClipRecordingState.RecordingOlderWay, true)]
    [InlineData(ClipRecordingState.VRChatMinimised, true)]
    [InlineData(ClipRecordingState.MinimisedNothingRecordedYet, false)]
    [InlineData(ClipRecordingState.NothingRecordedYet, false)]
    [InlineData(ClipRecordingState.NoWindow, false)]
    [InlineData(ClipRecordingState.Waiting, false)]
    [InlineData(ClipRecordingState.Off, false)]
    [InlineData(ClipRecordingState.Failed, false)]
    public void KeepingMeansASavedClipWouldHaveSomethingInIt(ClipRecordingState state, bool keeping)
    {
        Assert.Equal(keeping, ClipRecordingRule.IsKeeping(state));
    }

    [Fact]
    public void VRChatRunningWithoutAWindowFoundYetIsItsOwnAnswer()
    {
        // A clip is VRChat's window, so there is nothing to keep until Windows has handed one
        // over. It happens for a second or two every time VRChat starts.
        var state = ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.Healthy,
            Good,
            supported: true,
            windowFound: false);

        Assert.Equal(ClipRecordingState.NoWindow, state);
    }

    [Fact]
    public void ARecorderWithoutAWindowIsLeftRunningRatherThanRebuiltEverySecond()
    {
        // The recorder is the thing that asks Windows for VRChat's window. Taking it down for not
        // having found one would tear it down and build it again once a second for as long as
        // VRChat took to draw its window.
        Assert.True(ClipRecordingRule.ShouldRecord(ClipRecordingState.NoWindow));
        Assert.True(ClipRecordingRule.ShouldRecord(ClipRecordingState.NothingRecordedYet));
        Assert.True(ClipRecordingRule.ShouldRecord(ClipRecordingState.Recording));

        foreach (var stopped in new[]
        {
            ClipRecordingState.Off,
            ClipRecordingState.Waiting,
            ClipRecordingState.NotOnThisMachine,
            ClipRecordingState.FolderUnusable,
            ClipRecordingState.Failed,
        })
        {
            Assert.False(ClipRecordingRule.ShouldRecord(stopped));
        }
    }

    [Fact]
    public void AWindowThatHasBeenFoundIsSimplyRecording()
    {
        var state = ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.Healthy,
            Good,
            supported: true,
            windowFound: true,
            pictureTaken: true);

        Assert.Equal(ClipRecordingState.Recording, state);
    }

    [Fact]
    public void AWindowWithNoPictureCapturedFromItYetIsNotRecording()
    {
        // The rule that stops a black file being handed to somebody. The recorder can have
        // VRChat's window, a graphics device and an encoder and still have copied nothing —
        // VRChat has not been the window in front since it started — and saving then would give a
        // file of the right length with nothing in it.
        var state = ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.Healthy,
            Good,
            supported: true,
            windowFound: true,
            pictureTaken: false);

        Assert.Equal(ClipRecordingState.NothingRecordedYet, state);
        Assert.False((ClipsStatus.None with { State = state }).CanSave);
    }

    [Fact]
    public void NotHavingTheWindowBeatsNotHavingAPicture()
    {
        // Both are true while VRChat is starting, and the window is the one a moderator can do
        // something about waiting for.
        var state = ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.Healthy,
            Good,
            supported: true,
            windowFound: false,
            pictureTaken: false);

        Assert.Equal(ClipRecordingState.NoWindow, state);
    }

    [Fact]
    public void ARecorderThatHasNotBeenBuiltYetIsNotAccusedOfHavingNoPicture()
    {
        // Null means there is no recorder to ask, which is the moment one is about to be built.
        // Saying "nothing recorded yet" then would flash a failure at somebody on the way in.
        var state = ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.Healthy,
            Good,
            supported: true);

        Assert.Equal(ClipRecordingState.Recording, state);
    }

    [Fact]
    public void VRChatNotRunningBeatsNotHavingItsWindow()
    {
        // "Waiting for VRChat" is the true and useful answer; "waiting for VRChat's window" when
        // VRChat is not running at all would send somebody looking for the wrong problem.
        var state = ClipRecordingRule.Decide(
            ClipSettings.Default with { On = true },
            LogHealthStatus.Idle,
            Good,
            supported: true,
            windowFound: false);

        Assert.Equal(ClipRecordingState.Waiting, state);
    }
}
