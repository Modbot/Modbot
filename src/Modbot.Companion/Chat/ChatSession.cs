using Modbot.Companion.Ingest;

namespace Modbot.Companion.Chat;

/// <summary>Where one line of the chat panel is.</summary>
public enum ChatLineState
{
    /// <summary>The AI has not written anything yet; the panel shows its typing animation.</summary>
    Typing,

    /// <summary>The answer is arriving and is not finished.</summary>
    Streaming,

    /// <summary>Nothing more will change in this line.</summary>
    Done,

    /// <summary>The text is the one short line saying what went wrong.</summary>
    Error,
}

/// <summary>One line of the chat panel: what the moderator said, or what the AI answered.</summary>
public sealed record ChatLine(bool Mine, string Text, ChatLineState State);

/// <summary>
/// What the chat panel shows and the conversation behind it, with nothing in it that draws or that
/// knows about a headset or a desktop window, so any way of opening the panel can use it.
/// </summary>
/// <remarks>
/// <para><strong>The conversation.</strong> The first message starts one on the server, the way the
/// Chat page does, and the id it answers with is kept so a second dictation while the panel is open
/// goes into the same conversation. <see cref="Close"/> forgets it: the next message starts a new one.
/// The conversation is a normal one and stays in the Chat page's list.</para>
/// <para><strong>One at a time.</strong> A message sent while an answer is still arriving waits for it,
/// so the two do not both hang off the same earlier message. Its lines are on the panel at once, with
/// the typing animation.</para>
/// <para><strong>Threads.</strong> Safe to call from any thread. <see cref="Changed"/> is raised outside
/// the lock, on whichever thread caused it, so a caller that draws must hand it to its own.</para>
/// </remarks>
public sealed class ChatSession
{
    private readonly IChatClient _client;
    private readonly Func<ServerPairing?> _pairing;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly Action<string, Exception?>? _log;
    private readonly List<Entry> _entries = [];

    private CancellationTokenSource _cancel = new();
    private int _generation;
    private Guid? _conversationId;
    private bool _ended;

    /// <param name="client">The way to AI Chat.</param>
    /// <param name="pairing">The server the messages go to.</param>
    /// <param name="log">One-line notes for the log: a message sent, the answer started, finished or failed. Never the words.</param>
    public ChatSession(IChatClient client, Func<ServerPairing?> pairing, Action<string, Exception?>? log = null)
    {
        _client = client;
        _pairing = pairing;
        _log = log;
    }

    /// <summary>Something on the panel changed. Raised on whichever thread caused it.</summary>
    public event Action? Changed;

    /// <summary>
    /// Raised once for each message when it is no longer waiting for the answer to begin: with null when
    /// the first words came (or the panel was closed, so nothing is waiting), with the one short line
    /// when the message could not be answered. Raised on whichever thread caused it.
    /// </summary>
    public event Action<string?>? AnswerStarted;

    /// <summary>The lines, oldest first, as they stand now.</summary>
    public IReadOnlyList<ChatLine> Lines
    {
        get
        {
            lock (_lock)
                return [.. _entries.Select(e => new ChatLine(e.Mine, e.Text, e.State))];
        }
    }

    /// <summary>The conversation the next message goes into; null before the first answer and after <see cref="Close"/>.</summary>
    public Guid? ConversationId
    {
        get
        {
            lock (_lock)
                return _conversationId;
        }
    }

    /// <summary>An answer is still on its way.</summary>
    public bool Busy
    {
        get
        {
            lock (_lock)
                return _entries.Any(e => !e.Mine && e.State is ChatLineState.Typing or ChatLineState.Streaming);
        }
    }

    /// <summary>
    /// Puts <paramref name="text"/> on the panel, with the typing animation under it, sends it, and
    /// lets the answer grow in that line. Finishes when the answer has, or has failed, or the panel
    /// was closed. After <see cref="End"/> nothing is shown or sent.
    /// </summary>
    public async Task AskAsync(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
            return;

        Entry? answer = null;
        var generation = 0;
        CancellationToken token = default;

        lock (_lock)
        {
            if (!_ended)
            {
                generation = _generation;
                token = _cancel.Token;
                _entries.Add(new Entry(true, text, ChatLineState.Done));
                answer = new Entry(false, string.Empty, ChatLineState.Typing);
                _entries.Add(answer);
            }
        }

        if (answer is null)
        {
            // A microphone still writing out its words when the chat went: it must not stay on Sending.
            Note("the message was not sent: the chat was closed");
            AnswerStarted?.Invoke(null);
            return;
        }

        Changed?.Invoke();

        Note("sent");

        try
        {
            try
            {
                await _oneAtATime.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await SendAsync(text, answer, generation, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The panel was closed while the answer was coming: nothing is left to show.
            }
            catch (Exception ex)
            {
                // Whatever it was, the line must not stay on the typing animation for good.
                Note("the answer failed unexpectedly", ex);
                Set(answer, generation, ChatProblems.Failed, ChatLineState.Error);
            }
            finally
            {
                _oneAtATime.Release();
            }
        }
        finally
        {
            // Closed, or ended some way not covered above: nothing is waiting any more.
            Report(answer, null);
        }
    }

    /// <summary>
    /// Closes the panel's conversation: the lines go, an answer still arriving is dropped, and the next
    /// message starts a new conversation.
    /// </summary>
    public void Close()
    {
        CancellationTokenSource old;

        lock (_lock)
        {
            old = _cancel;
            _cancel = new CancellationTokenSource();
            _generation++;
            _entries.Clear();
            _conversationId = null;
        }

        old.Cancel();
        old.Dispose();
        Changed?.Invoke();
    }

    /// <summary>
    /// <see cref="Close"/> for good: the panel is gone, so words that arrive later, typed or still
    /// being written out from the microphone, are not sent.
    /// </summary>
    public void End()
    {
        lock (_lock)
            _ended = true;

        Close();
    }

    private async Task SendAsync(string text, Entry answer, int generation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var pairing = _pairing();
        if (pairing is null)
        {
            Note("the message was not sent: this device is not paired");
            Set(answer, generation, ChatProblems.Unreachable, ChatLineState.Error);
            return;
        }

        Guid? conversation;
        lock (_lock)
            conversation = _conversationId;

        var result = await _client
            .SendAsync(pairing, text, conversation, whole => Set(answer, generation, whole, ChatLineState.Streaming), token)
            .ConfigureAwait(false);

        lock (_lock)
        {
            if (generation != _generation)
                return;

            if (result.ConversationGone)
                _conversationId = null;
            else if (result.ConversationId is { } id)
                _conversationId = id;
        }

        if (result.Problem is { } problem)
        {
            Note($"the answer failed: {problem}" + (result.Detail is { } detail ? $" ({detail})" : string.Empty));
            Set(answer, generation, problem, ChatLineState.Error);
        }
        else
        {
            Set(answer, generation, null, ChatLineState.Done);
            Note("answer finished");
        }
    }

    /// <summary>Changes the line, unless the panel was closed since the message was sent. A null text keeps the words.</summary>
    private void Set(Entry entry, int generation, string? text, ChatLineState state)
    {
        lock (_lock)
        {
            if (generation != _generation)
                return;

            // An answer that arrives after the line was settled changes nothing.
            if (entry.State is ChatLineState.Done or ChatLineState.Error)
                return;

            if (text is not null)
                entry.Text = text;

            entry.State = state;
        }

        Changed?.Invoke();

        Report(entry, state is ChatLineState.Error ? text : null, began: state is not ChatLineState.Error);
    }

    /// <summary>Says once, for each answer line, that its message is no longer waiting to be answered.</summary>
    private void Report(Entry entry, string? problem, bool began = false)
    {
        lock (_lock)
        {
            if (entry.Reported)
                return;

            entry.Reported = true;
        }

        if (began)
            Note("answer started");

        AnswerStarted?.Invoke(problem);
    }

    private void Note(string line, Exception? ex = null) => _log?.Invoke(line, ex);

    private sealed class Entry(bool mine, string text, ChatLineState state)
    {
        public bool Mine { get; } = mine;

        public string Text { get; set; } = text;

        public ChatLineState State { get; set; } = state;

        public bool Reported { get; set; }
    }
}
