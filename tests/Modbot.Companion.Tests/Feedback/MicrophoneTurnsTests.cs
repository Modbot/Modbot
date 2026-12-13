using Modbot.Companion.Dictation;

namespace Modbot.Companion.Tests.Feedback;

/// <summary>Dictate and Feedback sharing one microphone: one holds it at a time.</summary>
public class MicrophoneTurnsTests
{
    [Fact]
    public void TheSecondToAskIsRefusedWhileTheFirstHoldsTheMicrophone()
    {
        var inner = new FakeRecorder();
        var turns = new MicrophoneTurns();
        var dictate = turns.Wrap(inner, "Dictate");
        var feedback = turns.Wrap(inner, "Feedback");

        Assert.Null(dictate.Start());
        Assert.Equal("Dictate is listening.", feedback.Start());
        Assert.Equal(1, inner.Starts);
    }

    [Fact]
    public void StoppingHandsTheMicrophoneToTheOther()
    {
        var inner = new FakeRecorder();
        var turns = new MicrophoneTurns();
        var dictate = turns.Wrap(inner, "Dictate");
        var feedback = turns.Wrap(inner, "Feedback");

        dictate.Start();
        dictate.Stop();

        Assert.Null(feedback.Start());
        Assert.Equal(2, inner.Starts);
    }

    [Fact]
    public void AnotherUserCannotStopTheMicrophoneItDoesNotHold()
    {
        var inner = new FakeRecorder();
        var turns = new MicrophoneTurns();
        var dictate = turns.Wrap(inner, "Dictate");
        var feedback = turns.Wrap(inner, "Feedback");

        dictate.Start();

        Assert.Empty(feedback.Stop());
        Assert.Equal(0, inner.Stops);
    }

    [Fact]
    public void TheLimitIsToldOnlyToTheOneThatHoldsTheMicrophone()
    {
        var inner = new FakeRecorder();
        var turns = new MicrophoneTurns();
        var dictate = turns.Wrap(inner, "Dictate");
        var feedback = turns.Wrap(inner, "Feedback");
        var dictateLimits = 0;
        var feedbackLimits = 0;
        dictate.LimitReached += () => dictateLimits++;
        feedback.LimitReached += () => feedbackLimits++;

        feedback.Start();
        inner.RaiseLimit();

        Assert.Equal(0, dictateLimits);
        Assert.Equal(1, feedbackLimits);
    }

    [Fact]
    public void TheFirstSoundIsToldOnlyToTheOneThatHoldsTheMicrophone()
    {
        var inner = new FakeRecorder();
        var turns = new MicrophoneTurns();
        var dictate = turns.Wrap(inner, "Dictate");
        var feedback = turns.Wrap(inner, "Feedback");
        var dictateSounds = 0;
        var feedbackSounds = 0;
        dictate.Flowing += () => dictateSounds++;
        feedback.Flowing += () => feedbackSounds++;

        feedback.Start();
        inner.RaiseFlowing();

        Assert.Equal(0, dictateSounds);
        Assert.Equal(1, feedbackSounds);
    }

    [Fact]
    public void ATurnTakenByNameKeepsTheRecordersOffUntilItIsReleased()
    {
        var turns = new MicrophoneTurns();
        var dictate = turns.Wrap(new FakeRecorder(), "Dictate");

        Assert.Null(turns.Take("Modbot"));
        Assert.Equal("Modbot is listening.", dictate.Start());

        turns.Release("Dictate");
        Assert.Equal("Modbot is listening.", dictate.Start());

        turns.Release("Modbot");
        Assert.Null(dictate.Start());
        Assert.Equal("Dictate is listening.", turns.Take("Modbot"));
    }
}
