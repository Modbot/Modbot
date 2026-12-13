using Modbot.Companion.Clips;
using Modbot.Companion.Dictation;
using Modbot.Companion.Feedback;
using Modbot.Companion.Ingest;

namespace Modbot.Companion.Listening;

/// <summary>Where a listening session has got to.</summary>
public enum ListeningSessionState
{
    /// <summary>Nothing going on. No draft.</summary>
    Idle,

    /// <summary>Hearing both sides. The overlay shows the ear.</summary>
    Listening,

    /// <summary>Stopped; the rest is being written out and summarised.</summary>
    Writing,

    /// <summary>A draft is up, waiting for Send, Change or Drop.</summary>
    Draft,

    /// <summary>The draft is being saved on the server.</summary>
    Sending,
}

/// <summary>
/// A hands-free listening session: from "Modbot, start listening" to "Modbot, stop listening", both
/// sides are written out, summarised, and offered as feedback.
/// </summary>
/// <remarks>
/// <para><strong>No time limit.</strong> It runs until it is told to stop or VRChat closes. The
/// sound is written out in pieces of at most half a minute as it arrives, and each piece is thrown
/// away once it is text, so a long session holds no more sound than a short one.</para>
/// <para><strong>What is kept.</strong> Nothing on disk. The lines are held in memory until the
/// draft is made, and the draft until it is sent or dropped.</para>
/// <para><strong>What leaves the machine.</strong> The words, never the sound: to the paired server
/// to be summarised, and the draft the moderator confirmed, the way Feedback sends.</para>
/// </remarks>
public sealed class ListeningSession
{
    /// <summary>Who holds the microphone, as <see cref="MicrophoneTurns"/> names it to the others.</summary>
    public const string TurnName = "Modbot";

    /// <summary>The rate both sides are handed over at.</summary>
    public const int SampleRate = 16_000;

    public const string NothingHeard = "Nothing was heard.";

    public const string PartNotWritten = "Part of it could not be written out.";

    public const string CouldNotListen = "Could not listen.";

    public const string GettingReady = "Getting the speech model ready.";

    /// <summary>How many times over the summaries are summarised; sending splits what is still too long.</summary>
    private const int MostSummaryRounds = 4;

    private const int MostPieceSamples = ClipTranscript.MostPieceSeconds * SampleRate;

    private readonly ISessionSound _you;
    private readonly ISessionSound _game;
    private readonly IDictationRecognizer _recognizer;
    private readonly Func<bool> _modelPresent;
    private readonly Func<IProgress<double>, Task<string?>> _prepare;
    private readonly IFeedbackClient _client;
    private readonly Func<ServerPairing?> _pairing;
    private readonly MicrophoneTurns _turns;
    private readonly Action<string, Exception?> _log;

    // Starting and stopping. Never taken by the sound's own threads, so a side may wait for its
    // thread inside Stop.
    private readonly Lock _control = new();
    private readonly Lock _gate = new();
    private readonly Side[] _sides = [new(SessionSpeaker.You), new(SessionSpeaker.Game)];
    private readonly List<SessionLine> _lines = [];

    private ListeningSessionState _state;
    private FeedbackDraft? _draft;
    private IReadOnlyList<(string Title, string Details)>? _items;
    private string? _problem;
    private int _turn;
    private long _held;
    private CancellationTokenSource _cancel = new();
    private Task _work = Task.CompletedTask;

    // What writes this session's pieces out, loaded once for all of them.
    private IDictationRecognizer? _engine;

    /// <param name="modelPresent">Whether the speech model is on the disk.</param>
    /// <param name="prepare">Fetches the model, reporting 0 to 1. Answers null when it is ready, otherwise a sentence saying why not.</param>
    public ListeningSession(
        ISessionSound you,
        ISessionSound game,
        IDictationRecognizer recognizer,
        Func<bool> modelPresent,
        Func<IProgress<double>, Task<string?>> prepare,
        IFeedbackClient client,
        Func<ServerPairing?> pairing,
        MicrophoneTurns turns,
        Action<string, Exception?> log)
    {
        ArgumentNullException.ThrowIfNull(you);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(recognizer);
        ArgumentNullException.ThrowIfNull(modelPresent);
        ArgumentNullException.ThrowIfNull(prepare);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(pairing);
        ArgumentNullException.ThrowIfNull(turns);
        ArgumentNullException.ThrowIfNull(log);

        _you = you;
        _game = game;
        _recognizer = recognizer;
        _modelPresent = modelPresent;
        _prepare = prepare;
        _client = client;
        _pairing = pairing;
        _turns = turns;
        _log = log;
    }

    /// <summary>Something the overlay shows has changed. Raised on whichever thread changed it.</summary>
    public event Action? Changed;

    /// <summary>The whole draft was saved on the server.</summary>
    public event Action? Sent;

    public ListeningSessionState State
    {
        get
        {
            lock (_gate)
                return _state;
        }
    }

    /// <summary>The draft, while one is up or being sent.</summary>
    public FeedbackDraft? Draft
    {
        get
        {
            lock (_gate)
                return _draft;
        }
    }

    /// <summary>One sentence saying what failed, or null.</summary>
    public string? Problem
    {
        get
        {
            lock (_gate)
                return _problem;
        }
    }

    /// <summary>How many samples of sound are held, waiting to be written out.</summary>
    public long SoundHeld
    {
        get
        {
            lock (_gate)
                return _held;
        }
    }

    /// <summary>The writing, summarising or sending going on; finished when there is none.</summary>
    public Task Work
    {
        get
        {
            lock (_gate)
                return _work;
        }
    }

    /// <summary>
    /// One of the three phrases was said. "Send it" does nothing unless a draft is up; the other
    /// commands are not this class's and do nothing.
    /// </summary>
    public void Heard(WhatToDo what)
    {
        switch (what)
        {
            case WhatToDo.StartListening:
                Start();
                break;
            case WhatToDo.StopListening:
                Stop(saidStop: true);
                break;
            case WhatToDo.SendDraft:
                _ = SendAsync();
                break;
        }
    }

    /// <summary>
    /// Starts a session. Nothing while one is going on or a draft is still up. Without the speech
    /// model on the disk it is fetched instead, and nothing is heard until it is asked for again.
    /// </summary>
    public void Start()
    {
        lock (_control)
        {
            lock (_gate)
            {
                if (_state is not ListeningSessionState.Idle)
                    return;
            }

            if (!_modelPresent())
            {
                lock (_gate)
                {
                    Clear();
                    _problem = GettingReady;

                    var fetching = _turn;
                    _work = Task.Run(() => PrepareAsync(fetching));
                }

                _log("getting the speech model ready (first use)", null);
            }
            else
            {
                Open();
            }
        }

        Changed?.Invoke();
    }

    /// <summary>Takes the microphone's turn and starts both sides. Held under <see cref="_control"/> by the caller.</summary>
    private void Open()
    {
        var why = _turns.Take(TurnName);

        if (why is null)
        {
            int turn;

            lock (_gate)
            {
                Clear();
                _engine = _recognizer.KeepLoaded();
                _state = ListeningSessionState.Listening;
                turn = _turn;
            }

            why = Open(_you, SessionSpeaker.You, turn) ?? Open(_game, SessionSpeaker.Game, turn);

            // Closes whichever side did start and gives the turn back.
            if (why is not null)
                StopHearing();
        }

        if (why is not null)
        {
            lock (_gate)
            {
                Clear();
                LetEngineGo();
                _state = ListeningSessionState.Idle;
                _problem = why;
            }
        }

        _log(why is null ? "listening session started" : $"listening session did not start: {why}", null);
    }

    private string? Open(ISessionSound side, SessionSpeaker speaker, int turn)
    {
        try
        {
            // Told on whichever thread found out, which may be one that Stop waits for.
            return side.Start(sound => Hear(speaker, sound), why => _ = Task.Run(() => End(saidStop: false, turn, why)));
        }
        catch (Exception ex)
        {
            _log("a side of a listening session could not be started", ex);
            return CouldNotListen;
        }
    }

    private async Task PrepareAsync(int turn)
    {
        string? problem;

        try
        {
            problem = await _prepare(new Progress<double>()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log("The speech model could not be set up.", ex);
            problem = $"The speech model could not be set up: {ex.Message}";
        }

        lock (_gate)
        {
            if (turn != _turn)
                return;

            _problem = problem;
        }

        _log(problem is null ? "the speech model is ready" : $"the speech model could not be got ready: {problem}", null);
        Changed?.Invoke();
    }

    /// <summary>VRChat closed: the session ends as if stopped, with nothing to take off the end.</summary>
    public void VRChatClosed() => Stop(saidStop: false);

    /// <summary>Ends the session and makes the draft. Nothing when none is going on.</summary>
    /// <param name="saidStop">Whether the stop phrase ended it, so it is kept out of the words.</param>
    public void Stop(bool saidStop) => End(saidStop, turn: null, why: null);

    /// <param name="turn">The session that is meant, or null for whichever is going on.</param>
    /// <param name="why">What ended it that nobody asked for, or null.</param>
    private void End(bool saidStop, int? turn, string? why)
    {
        lock (_control)
        {
            lock (_gate)
            {
                if (_state is not ListeningSessionState.Listening || (turn is { } meant && meant != _turn))
                    return;
            }

            StopHearing();

            lock (_gate)
            {
                _state = ListeningSessionState.Writing;
                _problem = why ?? _problem;

                foreach (var side in _sides)
                {
                    if (side.Waiting.Count > 0)
                        Queue(side, side.Waiting.Count);
                }

                LetEngineGo();

                var session = _turn;
                var cancel = _cancel.Token;
                _work = _work
                    .ContinueWith(_ => FinishAsync(session, saidStop, cancel), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default)
                    .Unwrap();
            }

            _log(why is null ? "listening session stopped" : $"listening session stopped: {why}", null);
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Change: the draft's words are replaced by <paramref name="text"/>. Empty words are not taken. A
    /// title or kind given with them replaces the draft's own.
    /// </summary>
    public void ReplaceText(string text, string? title = null, string? kind = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        lock (_gate)
        {
            if (_state is not ListeningSessionState.Draft || _draft is null || string.IsNullOrWhiteSpace(text))
                return;

            _draft = _draft with
            {
                Details = text.Trim(),
                Title = string.IsNullOrWhiteSpace(title) ? _draft.Title : title.Trim(),
                Kind = FeedbackKinds.Known(kind) ?? _draft.Kind,
            };
            _items = null;
            _problem = null;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Send: saves the draft as feedback, as an idea when no kind was chosen, and as several
    /// numbered items when it is too long for one. What could not be saved stays up as the draft.
    /// </summary>
    public Task SendAsync()
    {
        Task sending;

        lock (_gate)
        {
            if (_state is not ListeningSessionState.Draft || _draft is null)
                return Task.CompletedTask;

            var items = _items ??= SessionText.Items(
                _draft.Title, _draft.Details, FeedbackController.MaxTitle, FeedbackController.MaxDetails);
            var kind = FeedbackKinds.Known(_draft.Kind) ?? FeedbackKinds.Idea;

            _state = ListeningSessionState.Sending;
            _problem = null;

            var turn = _turn;
            sending = _work = Task.Run(() => PostAsync(turn, kind, items));
        }

        Changed?.Invoke();
        return sending;
    }

    /// <summary>Drop: the draft, or the one being made, is thrown away and nothing is sent.</summary>
    public void Drop()
    {
        lock (_gate)
        {
            if (_state is not (ListeningSessionState.Writing or ListeningSessionState.Draft))
                return;

            Clear();
            _state = ListeningSessionState.Idle;
        }

        _log("listening draft dropped; nothing was sent", null);
        Changed?.Invoke();
    }

    /// <summary>
    /// Throws everything away, for shutting down or listening being switched off. A send already on
    /// its way cannot be called back.
    /// </summary>
    public void Abandon()
    {
        lock (_control)
        {
            if (State is ListeningSessionState.Listening)
                StopHearing();

            lock (_gate)
            {
                // Looked at under the lock that sends take, so one starting now is not cleared under.
                if (_state is ListeningSessionState.Idle or ListeningSessionState.Sending)
                    return;

                Clear();
                LetEngineGo();
                _state = ListeningSessionState.Idle;
            }
        }

        Changed?.Invoke();
    }

    private void StopHearing()
    {
        Close(_you);
        Close(_game);
        _turns.Release(TurnName);
    }

    private void Close(ISessionSound side)
    {
        try
        {
            side.Stop();
        }
        catch (Exception ex)
        {
            _log("a side of a listening session could not be stopped", ex);
        }
    }

    /// <summary>
    /// Puts letting the engine go in line behind the pieces it has still to write, so it never goes
    /// while it is writing. Held under the lock by the caller.
    /// </summary>
    private void LetEngineGo()
    {
        var engine = _engine;
        _engine = null;

        if (ReferenceEquals(engine, _recognizer) || engine is not IDisposable loaded)
            return;

        _work = _work.ContinueWith(
            _ => loaded.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private void Hear(SessionSpeaker speaker, float[] sound)
    {
        lock (_gate)
        {
            if (_state is not ListeningSessionState.Listening)
                return;

            var side = _sides[(int)speaker];
            side.Waiting.AddRange(sound);
            _held += sound.Length;

            while (side.Waiting.Count > MostPieceSamples)
                Queue(side, ClipTranscript.Pieces([.. side.Waiting], SampleRate)[0].Length);
        }
    }

    /// <summary>Cuts the next piece off one side and puts it in line to be written out. Held under the lock by the caller.</summary>
    private void Queue(Side side, int length)
    {
        var sound = side.Waiting.GetRange(0, length).ToArray();
        side.Waiting.RemoveRange(0, length);

        var start = side.Cut;
        side.Cut += length;

        var turn = _turn;
        var speaker = side.Speaker;
        var engine = _engine ?? _recognizer;
        _work = _work.ContinueWith(
            _ => Write(turn, engine, speaker, start, sound), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private void Write(int turn, IDictationRecognizer engine, SessionSpeaker speaker, long start, float[] sound)
    {
        lock (_gate)
        {
            if (turn != _turn)
                return;
        }

        var text = string.Empty;
        var failed = false;

        if (sound.Length >= DictationController.FewestSamples && !DictationController.IsQuiet(sound))
        {
            try
            {
                text = engine.Recognize(DictationController.Loudened(sound, out _)).Trim();
            }
            catch (Exception ex)
            {
                _log("could not write part of a listening session out as words", ex);
                failed = true;
            }
        }

        var news = false;

        lock (_gate)
        {
            if (turn != _turn)
                return;

            _held -= sound.Length;

            if (failed && _problem != PartNotWritten)
            {
                _problem = PartNotWritten;
                news = true;
            }

            if (text.Length > 0)
                _lines.Add(new SessionLine(speaker, start, text));
        }

        if (news)
            Changed?.Invoke();
    }

    private async Task FinishAsync(int turn, bool saidStop, CancellationToken cancel)
    {
        string transcript;

        lock (_gate)
        {
            if (turn != _turn)
                return;

            transcript = SessionText.Transcript(_lines, saidStop);
            _lines.Clear();

            if (transcript.Length == 0)
            {
                _state = ListeningSessionState.Idle;
                _problem ??= NothingHeard;
            }
        }

        if (transcript.Length == 0)
        {
            Changed?.Invoke();
            return;
        }

        FeedbackDraft draft;

        try
        {
            draft = await SummariseAsync(transcript, cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // Dropped while waiting: nothing to show.
            return;
        }

        lock (_gate)
        {
            if (turn != _turn)
                return;

            _draft = draft;
            _items = null;
            _state = ListeningSessionState.Draft;
        }

        _log(draft.Tidied ? "listening draft ready (summarised by the server)" : "listening draft ready (words as said)", null);
        Changed?.Invoke();
    }

    /// <summary>
    /// The whole transcript, in pieces the server takes whole; while the summaries together are
    /// still too long for one item, they are summarised in turn, a few times over at most. A piece
    /// the server could not summarise is kept as it was, so nothing is lost.
    /// </summary>
    private async Task<FeedbackDraft> SummariseAsync(string transcript, CancellationToken cancel)
    {
        var text = transcript;
        var tidied = true;
        string? kind = null;
        string? title = null;
        var rounds = 0;
        bool again;

        do
        {
            var summaries = new List<string>();
            FeedbackDraft? first = null;

            foreach (var piece in SessionText.Split(text, FeedbackController.MaxDetails))
            {
                cancel.ThrowIfCancellationRequested();

                if (await TidyAsync(piece, cancel).ConfigureAwait(false) is { Tidied: true } answer
                    && !string.IsNullOrWhiteSpace(answer.Details))
                {
                    first ??= answer;
                    summaries.Add(answer.Details.Trim());
                }
                else
                {
                    tidied = false;
                    summaries.Add(piece);
                }
            }

            again = false;

            if (first is not null)
            {
                var next = string.Join('\n', summaries);
                again = ++rounds < MostSummaryRounds
                    && next.Length > FeedbackController.MaxDetails && next.Length < text.Length;
                text = next;
                kind = first.Kind;
                title = first.Title?.Trim();
            }
        }
        while (again);

        if (title is { Length: > FeedbackController.MaxTitle })
            title = title[..FeedbackController.MaxTitle];

        return new FeedbackDraft(kind, title, text, tidied);
    }

    private async Task<FeedbackDraft?> TidyAsync(string piece, CancellationToken cancel)
    {
        try
        {
            return _pairing() is { } pairing
                ? await _client.TidyConversationAsync(pairing, piece, cancel).ConfigureAwait(false)
                : null;
        }
        // A request that timed out is a failure like any other; only a drop is a cancel.
        catch (Exception ex) when (ex is not OperationCanceledException || !cancel.IsCancellationRequested)
        {
            _log("a listening session could not be summarised; its words are kept as said", ex);
            return null;
        }
    }

    private async Task PostAsync(int turn, string kind, IReadOnlyList<(string Title, string Details)> items)
    {
        for (var index = 0; index < items.Count; index++)
        {
            lock (_gate)
            {
                if (turn != _turn)
                    return;
            }

            FeedbackSendResult result;

            try
            {
                result = _pairing() is { } pairing
                    ? await _client.SendAsync(pairing, kind, items[index].Title, items[index].Details, CancellationToken.None).ConfigureAwait(false)
                    : new FeedbackSendResult(HttpFeedbackClient.CouldNotSend);
            }
            catch (Exception ex)
            {
                _log("the listening draft could not be sent", ex);
                result = new FeedbackSendResult(HttpFeedbackClient.CouldNotSend);
            }

            if (result.Problem is null)
                continue;

            lock (_gate)
            {
                if (turn != _turn)
                    return;

                // Some are saved already: only the rest stays up, so sending again repeats nothing.
                if (index > 0)
                {
                    var left = items.Skip(index).ToList();
                    _items = left;
                    _draft = _draft! with { Details = string.Join('\n', left.Select(i => i.Details)) };
                }

                _problem = result.Problem;
                _state = ListeningSessionState.Draft;
            }

            _log($"the listening draft could not be sent: {result.Problem}", null);
            Changed?.Invoke();
            return;
        }

        lock (_gate)
        {
            if (turn != _turn)
                return;

            Clear();
            _state = ListeningSessionState.Idle;
        }

        _log("listening draft sent", null);
        Changed?.Invoke();
        Sent?.Invoke();
    }

    /// <summary>Forgets the sound, the words and the draft. Held under the lock by the caller.</summary>
    private void Clear()
    {
        _turn++;
        _cancel.Cancel();
        _cancel = new CancellationTokenSource();
        _lines.Clear();

        foreach (var side in _sides)
        {
            side.Waiting.Clear();
            side.Cut = 0;
        }

        _held = 0;
        _draft = null;
        _items = null;
        _problem = null;
    }

    /// <summary>One side's sound that has not been cut into a piece yet.</summary>
    private sealed class Side(SessionSpeaker speaker)
    {
        public SessionSpeaker Speaker { get; } = speaker;

        public List<float> Waiting { get; } = [];

        /// <summary>How many samples have been cut off before the first one waiting.</summary>
        public long Cut { get; set; }
    }
}
