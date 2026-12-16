using Modbot.Companion.Clips;

namespace Modbot.Companion.Tests.Clips;

/// <summary>
/// When a saved clip's speech may be written out: never while the last few minutes are being
/// recorded, one clip at a time, in the order they were saved.
/// </summary>
public class ClipTranscriptQueueTests
{
    [Fact]
    public void NothingIsTakenWhileTheRecorderIsKeepingTheLastFewMinutes()
    {
        var queue = new ClipTranscriptQueue();
        queue.Add("a.mp4");

        Assert.Null(queue.TakeNext(ClipRecordingState.Recording));
        Assert.Equal(1, queue.Waiting);
    }

    [Theory]
    [InlineData(ClipRecordingState.Waiting)]
    [InlineData(ClipRecordingState.Off)]
    public void AClipIsTakenOnceVRChatIsClosedOrClipsIsOff(ClipRecordingState recorder)
    {
        var queue = new ClipTranscriptQueue();
        queue.Add("a.mp4");

        Assert.Equal("a.mp4", queue.TakeNext(recorder));
        Assert.Equal(0, queue.Waiting);
    }

    [Fact]
    public void ANewClipWaitsWhileRecordingAndIsTakenAfterwards()
    {
        var queue = new ClipTranscriptQueue();
        queue.Add("a.mp4");

        Assert.Null(queue.TakeNext(ClipRecordingState.Recording));
        Assert.Equal("a.mp4", queue.TakeNext(ClipRecordingState.Waiting));
    }

    [Fact]
    public void OneClipIsWrittenOutAtATimeUntilItIsFinished()
    {
        var queue = new ClipTranscriptQueue();
        queue.Add("a.mp4");
        queue.Add("b.mp4");

        Assert.Equal("a.mp4", queue.TakeNext(ClipRecordingState.Waiting));
        Assert.Null(queue.TakeNext(ClipRecordingState.Waiting));

        queue.Finish();

        Assert.Equal("b.mp4", queue.TakeNext(ClipRecordingState.Waiting));
    }

    [Fact]
    public void ClipsAreTakenInTheOrderTheyWereSaved()
    {
        var queue = new ClipTranscriptQueue();
        queue.Add("first.mp4");
        queue.Add("second.mp4");
        queue.Add("third.mp4");

        var taken = new List<string?>();
        for (var turn = 0; turn < 3; turn++)
        {
            taken.Add(queue.TakeNext(ClipRecordingState.Off));
            queue.Finish();
        }

        Assert.Equal(["first.mp4", "second.mp4", "third.mp4"], taken);
        Assert.Null(queue.TakeNext(ClipRecordingState.Off));
    }
}
