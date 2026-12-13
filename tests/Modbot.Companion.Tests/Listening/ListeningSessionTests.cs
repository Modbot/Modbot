using Modbot.Companion.Dictation;
using Modbot.Companion.Feedback;
using Modbot.Companion.Ingest;
using Modbot.Companion.Listening;
using Modbot.Companion.Tests.Feedback;

namespace Modbot.Companion.Tests.Listening;

/// <summary>A listening session with both sides, the recogniser and the server faked.</summary>
public sealed class ListeningSessionTests
{
    private readonly FakeSide _you = new();
    private readonly FakeSide _game = new();
    private readonly Words _words = new();
    private readonly Server _server = new();
    private readonly MicrophoneTurns _turns = new();
    private readonly ListeningSession _session;

    private bool _modelPresent = true;
    private int _prepares;

    public ListeningSessionTests()
    {
        _session = new ListeningSession(
            _you,
            _game,
            _words,
            () => _modelPresent,
            _ =>
            {
                _prepares++;
                return Task.FromResult<string?>(null);
            },
            _server,
            () => new ServerPairing("cats", new Uri("https://modbot.example"), "token", "grp_cats"),
            _turns,
            (_, _) => { });
    }

    private static float[] Sound(int seconds, float level = 0.3f)
        => Enumerable.Repeat(level, seconds * ListeningSession.SampleRate).ToArray();

    private async Task StopAsync()
    {
        _session.Heard(WhatToDo.StopListening);
        await _session.Work;
    }

    [Fact]
    public async Task StopEndsItAndTheDraftHasBothSidesLabelled()
    {
        _words.Say("the door is broken", "yes it is. Mod bot, stop listening.");
        _session.Heard(WhatToDo.StartListening);
        _game.Hear(Sound(2));
        _you.Hear(Sound(2));

        await StopAsync();

        Assert.Equal(ListeningSessionState.Draft, _session.State);
        Assert.Equal("You: yes it is.\nGame: the door is broken", _session.Draft!.Details);
        Assert.False(_you.Recording);
        Assert.False(_game.Recording);
        Assert.Equal(0, _session.SoundHeld);
    }

    [Fact]
    public async Task ThereIsNoTimeLimitAndTheSoundHeldStaysSmall()
    {
        _session.Start();

        for (var i = 0; i < 720; i++)
        {
            _you.Hear(Sound(5));
            await _session.Work;
            Assert.True(_session.SoundHeld <= 35 * ListeningSession.SampleRate);
        }

        Assert.Equal(ListeningSessionState.Listening, _session.State);
    }

    [Fact]
    public async Task SendItActsOnlyWhileADraftIsUp()
    {
        _session.Heard(WhatToDo.SendDraft);
        _session.Start();
        _session.Heard(WhatToDo.SendDraft);
        Assert.Empty(_server.Saved);

        _you.Hear(Sound(2));
        await StopAsync();
        _session.Heard(WhatToDo.SendDraft);
        await _session.Work;

        Assert.Equal(FeedbackKinds.Idea, Assert.Single(_server.Saved).Kind);
        Assert.Equal(ListeningSessionState.Idle, _session.State);
    }

    [Fact]
    public async Task ALongTranscriptIsSummarisedWholeAndThenTheSummaries()
    {
        _words.Always = new string('a', 1_500);
        _server.Summarise = piece => new FeedbackDraft(FeedbackKinds.Bug, "Doors", new string('s', 2_500), true);
        _session.Start();
        _you.Hear(Sound(200));

        await StopAsync();

        Assert.All(_server.Heard, piece => Assert.True(piece.Length <= FeedbackController.MaxDetails));
        Assert.Equal(_words.Calls * 1_500, _server.Heard.Sum(p => p.Count(c => c == 'a')));
        Assert.Equal(("Doors", FeedbackKinds.Bug), (_session.Draft!.Title, _session.Draft.Kind));
    }

    [Fact]
    public async Task WithoutASummaryALongDraftIsSentAsNumberedItems()
    {
        _words.Always = string.Join(' ', Enumerable.Repeat("word", 600));
        _session.Start();
        _you.Hear(Sound(70));
        await StopAsync();

        _server.FailAfter = 1;
        await _session.SendAsync();
        Assert.Equal(ListeningSessionState.Draft, _session.State);

        _server.FailAfter = int.MaxValue;
        await _session.SendAsync();

        var saved = _server.Saved;
        Assert.True(saved.Count > 1);
        Assert.All(saved, s => Assert.True(s.Details.Length <= FeedbackController.MaxDetails));
        Assert.EndsWith($"(1/{saved.Count})", saved[0].Title, StringComparison.Ordinal);
        Assert.EndsWith($"({saved.Count}/{saved.Count})", saved[^1].Title, StringComparison.Ordinal);
        Assert.Equal(
            _words.Calls * 600,
            saved.Sum(s => s.Details.Split([' ', '\n']).Count(w => w == "word")));
    }

    [Fact]
    public async Task ChangeReplacesTheWordsAndDropSendsNothing()
    {
        _session.Start();
        _you.Hear(Sound(2));
        await StopAsync();

        _session.ReplaceText("new words");
        Assert.Equal("new words", _session.Draft!.Details);

        _session.Drop();

        Assert.Equal(ListeningSessionState.Idle, _session.State);
        Assert.Null(_session.Draft);
        Assert.Empty(_server.Saved);
    }

    [Fact]
    public void TheMicrophoneIsNeverSharedWithDictateOrFeedback()
    {
        var dictate = _turns.Wrap(new FakeRecorder(), "Dictate");
        Assert.Null(dictate.Start());

        _session.Start();
        Assert.Equal("Dictate is listening.", _session.Problem);
        Assert.False(_you.Recording);

        dictate.Stop();
        _session.Start();
        Assert.Equal("Modbot is listening.", dictate.Start());

        _session.VRChatClosed();
        Assert.Null(dictate.Start());
    }

    [Fact]
    public void WhenVRChatsSoundCannotBeHeardNothingIsLeftRecording()
    {
        _game.Refuses = "No sound.";

        _session.Start();

        Assert.Equal(ListeningSessionState.Idle, _session.State);
        Assert.Equal("No sound.", _session.Problem);
        Assert.False(_you.Recording);
        Assert.Null(_turns.Take("Dictate"));
    }

    [Fact]
    public async Task ASideThatDiesStopsTheSessionAndKeepsItsLines()
    {
        _words.Say("the door is broken");
        _session.Start();
        _you.Hear(Sound(2));

        _game.Lose("VRChat's sound could not be heard.");
        Assert.True(SpinWait.SpinUntil(() => _session.State is not ListeningSessionState.Listening, TimeSpan.FromSeconds(10)));
        await _session.Work;

        Assert.Equal(ListeningSessionState.Draft, _session.State);
        Assert.Equal("You: the door is broken", _session.Draft!.Details);
        Assert.Equal("VRChat's sound could not be heard.", _session.Problem);
        Assert.False(_you.Recording);
        Assert.False(_game.Recording);
    }

    [Fact]
    public async Task SummariesThatStayTooLongStopAfterFourRounds()
    {
        // Only the first piece of each round carries the mark, and every summary is one letter shorter.
        _words.Say("FIRST " + new string('a', 1_500));
        _words.Always = new string('a', 1_500);
        _server.Summarise = piece => new FeedbackDraft(FeedbackKinds.Bug, "Doors", piece[..^1], true);
        _session.Start();
        _you.Hear(Sound(200));

        await StopAsync();

        Assert.Equal(4, _server.Heard.Count(p => p.Contains("FIRST", StringComparison.Ordinal)));
        Assert.True(_session.Draft!.Details.Length > FeedbackController.MaxDetails);
    }

    [Fact]
    public async Task TheSummaryIsAskedForAsAConversation()
    {
        _session.Start();
        _you.Hear(Sound(2));

        await StopAsync();

        Assert.NotEmpty(_server.Heard);
        Assert.Equal(_server.Heard.Count, _server.Conversations);
    }

    [Fact]
    public async Task ASecondSendWhileOneIsOnItsWaySavesOnce()
    {
        _session.Start();
        _you.Hear(Sound(2));
        await StopAsync();

        var held = new TaskCompletionSource();
        _server.Hold = held.Task;

        var first = _session.SendAsync();
        var second = _session.SendAsync();
        held.SetResult();
        await Task.WhenAll(first, second);

        Assert.Single(_server.Saved);
    }

    [Fact]
    public async Task DropWhileTheWordsAreBeingWrittenLeavesNoDraft()
    {
        using var held = new ManualResetEventSlim();
        _words.Hold = held;
        _session.Start();
        _you.Hear(Sound(2));
        _session.Heard(WhatToDo.StopListening);
        var writing = _session.Work;

        _session.Drop();
        held.Set();
        await writing;

        Assert.Equal(ListeningSessionState.Idle, _session.State);
        Assert.Null(_session.Draft);
        Assert.Empty(_server.Saved);
    }

    [Fact]
    public void AbandonClosesBothSidesAndGivesTheMicrophoneBack()
    {
        _session.Start();

        _session.Abandon();

        Assert.Equal(ListeningSessionState.Idle, _session.State);
        Assert.False(_you.Recording);
        Assert.False(_game.Recording);
        Assert.Null(_turns.Take("Dictate"));
    }

    [Fact]
    public async Task WithoutTheSpeechModelItIsFetchedAndNothingIsHeard()
    {
        _modelPresent = false;

        _session.Start();
        await _session.Work;

        Assert.Equal(1, _prepares);
        Assert.Equal(ListeningSessionState.Idle, _session.State);
        Assert.False(_you.Recording);
        Assert.False(_game.Recording);
        Assert.Null(_turns.Take("Dictate"));
    }

    [Theory]
    [InlineData("the lift is stuck, Modbot, stop listening.", "the lift is stuck")]
    [InlineData("the lift is stuck mudbot stop listening", "the lift is stuck")]
    [InlineData("please stop listening to him and carry on with the next one", "please stop listening to him and carry on with the next one")]
    public void TheStopPhraseIsKeptOutOfTheWords(string heard, string kept)
        => Assert.Equal($"You: {kept}", SessionText.Transcript([new(SessionSpeaker.You, 0, heard)], saidStop: true));

    [Fact]
    public void AStopPhraseCutBetweenTwoPiecesIsStillKeptOut()
        => Assert.Equal(
            "You: the lift is stuck\nGame: yes",
            SessionText.Transcript(
                [
                    new(SessionSpeaker.You, 0, "the lift is stuck mod bot"),
                    new(SessionSpeaker.Game, 1, "yes"),
                    new(SessionSpeaker.You, 2, "stop listening"),
                ],
                saidStop: true));

    private sealed class FakeSide : ISessionSound
    {
        private Action<float[]>? _heard;
        private Action<string>? _lost;

        public string? Refuses { get; set; }

        public bool Recording => _heard is not null;

        public string? Start(Action<float[]> heard, Action<string> lost)
        {
            if (Refuses is null)
            {
                _heard = heard;
                _lost = lost;
            }

            return Refuses;
        }

        public void Stop() => _heard = null;

        public void Hear(float[] sound) => _heard?.Invoke(sound);

        public void Lose(string why) => _lost?.Invoke(why);
    }

    private sealed class Words : IDictationRecognizer
    {
        private readonly Queue<string> _say = new();

        public string Always { get; set; } = "the map is broken";

        public int Calls { get; private set; }

        /// <summary>Writing waits for this, when it is set.</summary>
        public ManualResetEventSlim? Hold { get; set; }

        /// <summary>What comes back, in the order the pieces are written out.</summary>
        public void Say(params string[] texts)
        {
            // At the stop the microphone's piece is written out before VRChat's.
            foreach (var text in texts.Reverse())
                _say.Enqueue(text);
        }

        public string Recognize(float[] samples)
        {
            Calls++;
            Hold?.Wait(TimeSpan.FromSeconds(10));
            return _say.Count > 0 ? _say.Dequeue() : Always;
        }
    }

    private sealed class Server : IFeedbackClient
    {
        public Func<string, FeedbackDraft?> Summarise { get; set; } = _ => null;

        public int FailAfter { get; set; } = int.MaxValue;

        public List<string> Heard { get; } = [];

        public int Conversations { get; private set; }

        /// <summary>Saving waits for this.</summary>
        public Task Hold { get; set; } = Task.CompletedTask;

        public List<(string Kind, string Title, string Details)> Saved { get; } = [];

        public Task<bool?> GetAvailableAsync(ServerPairing pairing, CancellationToken cancellationToken)
            => Task.FromResult<bool?>(true);

        public Task<FeedbackDraft?> TidyAsync(ServerPairing pairing, string text, CancellationToken cancellationToken)
        {
            Heard.Add(text);
            return Task.FromResult(Summarise(text));
        }

        public Task<FeedbackDraft?> TidyConversationAsync(ServerPairing pairing, string text, CancellationToken cancellationToken)
        {
            Conversations++;
            return TidyAsync(pairing, text, cancellationToken);
        }

        public async Task<FeedbackSendResult> SendAsync(ServerPairing pairing, string kind, string title, string details, CancellationToken cancellationToken)
        {
            await Hold;

            if (Saved.Count >= FailAfter)
                return new FeedbackSendResult(HttpFeedbackClient.CouldNotSend);

            Saved.Add((kind, title, details));
            return new FeedbackSendResult(null);
        }
    }
}
