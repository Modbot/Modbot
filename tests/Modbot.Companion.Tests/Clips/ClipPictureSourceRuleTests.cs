using Modbot.Companion.Clips;

namespace Modbot.Companion.Tests.Clips;

/// <summary>
/// Which way the pictures come, the sentence for why nothing is being kept, and the line the
/// recorder writes once a minute.
/// </summary>
public class ClipPictureSourceRuleTests
{
    [Theory]
    [InlineData(17763, false)]
    [InlineData(18361, false)]
    [InlineData(18362, true)]
    [InlineData(19041, true)]
    [InlineData(26200, true)]
    public void OnlyWindows10Version1903AndNewerCanHandOverOneWindow(int build, bool can)
    {
        Assert.Equal(can, ClipPictureSourceRule.CanCapture(build));
    }

    [Fact]
    public void AWindowsTooOldToHandOverAWindowIsSaidSoWhateverWindowsAllows()
    {
        Assert.Equal(OlderWayReason.WindowsTooOld, ClipPictureSourceRule.WhyNotCapture(18361, true));
        Assert.Equal(OlderWayReason.WindowsTooOld, ClipPictureSourceRule.WhyNotCapture(18361, false));
    }

    [Fact]
    public void AWindowsThatCanAndAllowsHasNoReasonToUseTheOlderWay()
    {
        Assert.Null(ClipPictureSourceRule.WhyNotCapture(18362, true));
    }

    [Fact]
    public void AWindowsThatCanButWillNotAllowItIsNotAllowed()
    {
        Assert.Equal(OlderWayReason.NotAllowed, ClipPictureSourceRule.WhyNotCapture(18362, false));
    }

    [Fact]
    public void FiveSecondsWithoutAPictureIsWhereWaitingEnds()
    {
        Assert.False(ClipPictureSourceRule.GaveUpWaiting(TimeSpan.FromSeconds(4.9)));
        Assert.True(ClipPictureSourceRule.GaveUpWaiting(TimeSpan.FromSeconds(5)));
        Assert.True(ClipPictureSourceRule.GaveUpWaiting(TimeSpan.FromSeconds(30)));
    }

    [Theory]
    [InlineData(OlderWayReason.WindowsTooOld, "This version of Windows cannot record VRChat's window, so Clips is using the older way.")]
    [InlineData(OlderWayReason.NotAllowed, "Windows will not record VRChat's window on this PC, so Clips is using the older way.")]
    [InlineData(OlderWayReason.CouldNotStart, "Windows would not start recording VRChat's window, so Clips is using the older way.")]
    [InlineData(OlderWayReason.NoPictureCame, "No picture of VRChat's window came, so Clips is using the older way.")]
    public void EveryReasonHasItsOwnSentence(OlderWayReason reason, string sentence)
    {
        Assert.Equal(sentence, ClipPictureSourceRule.Sentence(reason));
    }

    private static RecorderFacts Facts(
        bool isRecording = false,
        bool anyPictureTaken = false,
        bool hasProblem = false,
        bool windowFound = true,
        bool windowMinimised = false,
        ClipPictureSource? source = ClipPictureSource.WindowCapture)
        => new(isRecording, anyPictureTaken, hasProblem, windowFound, windowMinimised, source);

    [Fact]
    public void NoRecorderMeansClipsIsNotRunning()
    {
        Assert.Equal("Clips is not running", ClipWhyNotRecording.For(null));
    }

    [Fact]
    public void ARecorderWithAPictureHasNothingToExplain()
    {
        Assert.Null(ClipWhyNotRecording.For(Facts(isRecording: true, anyPictureTaken: true)));
    }

    [Fact]
    public void ARecorderThatStoppedWithAProblemIsNotRunning()
    {
        Assert.Equal(
            "Clips is not running",
            ClipWhyNotRecording.For(Facts(hasProblem: true, windowFound: false)));
    }

    [Fact]
    public void AWindowThatWasNotFoundIsSaidSo()
    {
        Assert.Equal(
            "VRChat's window was not found",
            ClipWhyNotRecording.For(Facts(windowFound: false)));
    }

    [Fact]
    public void AWindowMinimisedFromTheStartIsMinimisedNotNotRunning()
    {
        // The recorder has not taken a picture, so it has not opened an encoder and is not
        // "recording" yet. It used to be reported as not running.
        Assert.Equal(
            "VRChat is minimised",
            ClipWhyNotRecording.For(Facts(isRecording: false, windowMinimised: true)));
    }

    [Fact]
    public void AMinimisedWindowIsSaidSoWhileRecordingToo()
    {
        Assert.Equal(
            "VRChat is minimised",
            ClipWhyNotRecording.For(Facts(isRecording: true, windowMinimised: true)));
    }

    [Fact]
    public void AThreadThatIsNotUpIsNotRunning()
    {
        Assert.Equal("Clips is not running", ClipWhyNotRecording.For(Facts(isRecording: false)));
    }

    [Fact]
    public void TheOlderWayBeforeVRChatHasBeenInFrontSaysSo()
    {
        Assert.Equal(
            "VRChat's window has not been in front yet, so nothing has been recorded",
            ClipWhyNotRecording.For(Facts(isRecording: true, source: ClipPictureSource.DesktopCopy)));
    }

    [Fact]
    public void WindowCaptureBeforeTheFirstPictureSaysNoPictureHasArrived()
    {
        Assert.Equal(
            "No picture of VRChat's window has arrived yet",
            ClipWhyNotRecording.For(Facts(isRecording: true, source: ClipPictureSource.WindowCapture)));
    }

    [Fact]
    public void TheLogLineSaysWhereThePicturesComeFromAndWhetherTheyArrive()
    {
        var line = ClipLogText.For(new ClipLogText.Minute(
            ClipPictureSource.WindowCapture,
            PicturesThisMinute: 900,
            PicturesCopied: 1800,
            FramesHeld: 12,
            FramesWritten: 1812,
            WindowFound: true,
            InFront: false,
            Minimised: false,
            Width: 1920,
            Height: 1080,
            Left: 10,
            Top: 20));

        Assert.Contains("source VRChat's window", line);
        Assert.Contains("pictures are arriving (900 in the last minute)", line);
        Assert.Contains("1800 pictures copied, 12 held, 1812 written", line);
        Assert.Contains("is there, not in front, 1920×1080 at (10, 20)", line);
    }

    [Fact]
    public void TheLogLineSaysWhenNothingArrivedAndWhenTheWindowIsMinimised()
    {
        var line = ClipLogText.For(new ClipLogText.Minute(
            ClipPictureSource.DesktopCopy,
            PicturesThisMinute: 0,
            PicturesCopied: 0,
            FramesHeld: 0,
            FramesWritten: 0,
            WindowFound: true,
            InFront: false,
            Minimised: true,
            Width: 0,
            Height: 0,
            Left: 0,
            Top: 0));

        Assert.Contains("source the older way", line);
        Assert.Contains("no pictures arrived in the last minute", line);
        Assert.Contains("is there, minimised", line);
        Assert.DoesNotContain("not in front", line);
    }
}
