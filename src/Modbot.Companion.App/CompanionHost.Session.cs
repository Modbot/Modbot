using Avalonia.Threading;
using Modbot.Companion.App.Dictation;
using Modbot.Companion.App.Feedback;
using Modbot.Companion.Chat;
using Modbot.Companion.Dictation;
using Modbot.Companion.Feedback;
using Modbot.Companion.Listening;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Views;
using Serilog;

namespace Modbot.Companion.App;

/// <summary>
/// Owns the listening session: "start listening", "stop listening" and "send it".
/// </summary>
/// <remarks>
/// <para>Its two sides are the moderator's microphone (<see cref="SessionMicrophone"/>) and VRChat's
/// own sound (<see cref="GameSound"/>). The speech model, its download and the turn on the
/// microphone are the ones Dictate and Feedback use.</para>
/// <para>What leaves the machine: the words of a session, as text, to the paired server only, as
/// Feedback's do: first to be summed up and then, once the draft is sent, to be saved. No sound
/// goes anywhere.</para>
/// <para>A session is started only while the Feedback button is offered. It is thrown away when
/// that stops, when listening is switched off and when the client quits, and it stops when VRChat
/// closes.</para>
/// </remarks>
internal sealed partial class CompanionHost
{
    private ListeningSession? _session;

    /// <summary>
    /// The listening session: its <c>State</c>, <c>Draft</c>, <c>Problem</c> and <c>Changed</c>, and
    /// send, replace and drop. Built the first time it is asked for, which opens nothing.
    /// </summary>
    internal ListeningSession Session => _session ??= MakeSession();

    private ListeningSession MakeSession()
    {
        var model = DictationModel.Default;
        var folder = DictationModel.DictationFolder(_directory);

        var made = new ListeningSession(
            new SessionMicrophone(DictationMicrophone, _clock, LogSession),
            _sessionGame = new GameSound(SessionVRChat, _clock, LogSession),
            SpeechListening(),
            () => model.IsPresent(folder),
            progress => PrepareSpeechModel(model, folder, progress),
            _feedbackClient!,
            () => _chatPairing,
            _microphoneTurns,
            LogSession);

        // It changes on whichever thread changed it, so what it draws is handed to the window's.
        made.Changed += () => Dispatcher.UIThread.Post(SessionChanged);

        _sessionNotice.Tick += (_, _) =>
        {
            _sessionNotice.Stop();
            _sessionSays = null;
            ShowButton();
        };

        return made;
    }

    private GameSound? _sessionGame;

    /// <summary>VRChat's window, as it was when the session's sound was last attached to its process.</summary>
    private nint _sessionWindow;

    /// <summary>The process VRChat's window belongs to now, for the session's sound.</summary>
    private uint SessionVRChat()
    {
        var look = VRChatWindow.Look(0);
        _sessionWindow = look.Handle;
        return look.Owner;
    }

    /// <summary>
    /// Whether the VRChat whose sound the session is taking has closed: its window has gone. Asked of
    /// that window first, so a second client coming to the front is not taken for it.
    /// </summary>
    private bool SessionVRChatClosed()
    {
        if (_sessionGame?.Attached is not { } attached || attached == 0)
            return false;

        var look = VRChatWindow.Look(_sessionWindow);
        return !look.Window.Found || (look.Owner != 0 && look.Owner != attached);
    }

    /// <summary>What the session failed at, on the AI button for a few seconds.</summary>
    private readonly DispatcherTimer _sessionNotice = new() { Interval = TimeSpan.FromSeconds(8) };

    private string? _sessionSays;

    /// <summary>The AI button with the ear on it while a session listens, or with what the session failed at.</summary>
    private ButtonScreen WithSessionShown(ButtonScreen card)
        => card.WithSession(_session?.State is ListeningSessionState.Listening, _sessionSays);

    /// <summary>A tap on the ear: the session stops listening. False when none is listening.</summary>
    private bool StoppedTheSession()
    {
        if (_session is not { State: ListeningSessionState.Listening } session)
            return false;

        // Off the window's thread: closing a microphone waits on Windows.
        _ = CrashGuard.RunAsync("stopping the listening session", () => Task.Run(() => session.Stop(saidStop: false)));
        return true;
    }

    /// <summary>The pop-up chat that carries the draft, or null.</summary>
    private ChatPopup? _draftChat;

    private ListeningSessionState _sessionWas;

    /// <summary>The window the draft's words are changed in where the headset has no keyboard, or null.</summary>
    private FeedbackDraftWindow? _sessionDraftWindow;

    /// <summary>
    /// Keeps a chat up for the draft while there is one: opened when the writing starts, brought up
    /// again when a draft arrives, and gone with it unless something was asked there in the meantime.
    /// </summary>
    /// <param name="bringUp">Whether a chat that was closed or put away comes back.</param>
    private void FollowDraftChat(ListeningSessionState state, bool bringUp)
    {
        if (state is not (ListeningSessionState.Writing or ListeningSessionState.Draft or ListeningSessionState.Sending))
        {
            if (_draftChat is not { } done)
                return;

            _draftChat = null;

            if (done.Session.Lines.Count == 0)
                ClosePopup(done);
            else
                ShowChat(done);

            return;
        }

        if (_draftChat is { } open && _chatPanels.TryGetValue(open, out var panels))
        {
            if (bringUp)
                ShowDraftChat(panels);
            else
                ShowChat(open);
        }
        else if (bringUp)
        {
            OpenDraftChat();
        }
    }

    /// <summary>A new pop-up chat with nothing asked in it, carrying the draft.</summary>
    private void OpenDraftChat()
    {
        // Nothing could show a chat: no window, and no headset attached. The draft still has to be seen.
        if (_chatPopups is not { } popups || (_desktopOverlay is null && _overlayHost?.Status.State is not OverlayRuntimeState.Running))
        {
            ShowSessionDraftWindow();
            return;
        }

        var popup = popups.Open();
        popup.Session.Changed += () => Dispatcher.UIThread.Post(() => ShowChat(popup));
        _draftChat = popup;

        try
        {
            var panels = MakeChatPanels(popup);

            // Not found when the panel could not start and there is no window: the chat was ended already.
            if (popups.Find(popup.Number) == popup)
                ShowDraftChat(panels);
        }
        catch (Exception ex)
        {
            LogSession("the draft could not be shown in a chat", ex);
            popups.Close(popup.Number);
        }
    }

    private void ShowDraftChat(ChatPanels panels)
    {
        try
        {
            var screen = ScreenFor(panels);
            panels.Host?.Show(screen);
            panels.Window?.Show(screen);
        }
        catch (Exception ex)
        {
            LogSession("the draft could not be shown in a chat", ex);
        }
    }

    private void SendSessionDraft()
    {
        if (_session is { } session)
            _ = CrashGuard.RunAsync("sending the listening draft", session.SendAsync);
    }

    private void DropSessionDraft() => _session?.Drop();

    /// <summary>The draft's words in a window, to be changed and sent from there. Closing it leaves the draft as it was.</summary>
    private void ShowSessionDraftWindow()
    {
        if (_session is not { State: ListeningSessionState.Draft, Draft: { } draft } session)
            return;

        if (_sessionDraftWindow is { } up)
        {
            up.Activate();
            return;
        }

        var shown = draft with { Kind = FeedbackKinds.Known(draft.Kind) ?? FeedbackKinds.Idea };

        var window = new FeedbackDraftWindow(
            shown,
            () => { },
            (kind, title, details) =>
            {
                // Replacing the words starts the numbered parts again, so a long draft that was only
                // partly sent is replaced only when something was edited.
                if (kind != shown.Kind
                    || (title ?? "") != (shown.Title ?? "")
                    || (details ?? "") != (shown.Details ?? ""))
                {
                    session.ReplaceText(details ?? "", title, kind);
                }

                SendSessionDraft();
            },
            maxDetails: 0,
            drop: DropSessionDraft);

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_sessionDraftWindow, window))
                _sessionDraftWindow = null;
        };

        _sessionDraftWindow = window;

        try
        {
            window.ShowProblem(session.Problem);
            window.Show();
            window.Activate();
        }
        catch (Exception ex)
        {
            _sessionDraftWindow = null;
            LogSession("the draft window could not be shown", ex);
        }
    }

    /// <summary>Draws what the session is at now. On the window's thread.</summary>
    private void SessionChanged()
    {
        if (_session is not { } session)
            return;

        var state = session.State;
        var arrived = state != _sessionWas && state is ListeningSessionState.Writing or ListeningSessionState.Draft;
        _sessionWas = state;

        // A window on a draft that has moved on has nothing left to change.
        if (state is not ListeningSessionState.Draft)
            _sessionDraftWindow?.CloseFromHost();

        FollowDraftChat(state, arrived);

        // Said only while nothing is going on; a draft has its own place for it.
        var says = state is ListeningSessionState.Idle ? session.Problem : null;

        if (says != _sessionSays)
        {
            _sessionSays = says;
            _sessionNotice.Stop();

            // The model download says so for as long as it takes.
            if (says is not null && says != ListeningSession.GettingReady)
                _sessionNotice.Start();
        }

        ShowButton();
    }

    /// <summary>One of the session's three phrases was heard.</summary>
    private async Task HeardForTheSessionAsync(WhatToDo what, string said)
    {
        if (what is WhatToDo.StartListening && (!FeedbackAvailable || _chatPairing is null))
        {
            _journal?.RecordNote("this PC", $"Heard “{said}”, but nothing happened. Feedback is not available.");
            Render();
            return;
        }

        var session = Session;
        var before = session.State;

        // Off the window's thread: opening a microphone waits on Windows.
        await Task.Run(() => session.Heard(what));

        var did = what switch
        {
            WhatToDo.StartListening when before is ListeningSessionState.Idle
                && session.State is ListeningSessionState.Listening => "and started listening",
            WhatToDo.StopListening when before is ListeningSessionState.Listening => "and stopped listening",
            WhatToDo.SendDraft when before is ListeningSessionState.Draft => "and is sending the draft",
            _ => null,
        };

        // A draft whose chat was closed comes back with any of the phrases.
        if (session.State is ListeningSessionState.Writing or ListeningSessionState.Draft && _draftChat is null)
            FollowDraftChat(session.State, bringUp: true);

        _journal?.RecordNote(
            "this PC",
            did is null
                ? $"Heard “{said}”, but nothing happened. {session.Problem}".TrimEnd()
                : $"Heard “{said}” {did}.");

        Render();
    }

    /// <summary>
    /// Ends a session that should not go on: listening switched off throws it away, VRChat closing
    /// stops it.
    /// </summary>
    private void FollowSession(bool listeningOn, ListeningState state)
    {
        if (!listeningOn)
        {
            _session?.Abandon();
            return;
        }

        if (_session is not { State: ListeningSessionState.Listening } session)
            return;

        // The window says so within a second; the log going quiet takes minutes and is the backup.
        if (SessionVRChatClosed() || state is ListeningState.Waiting)
        {
            // Off the window's thread: closing a microphone waits on Windows.
            _ = CrashGuard.RunAsync("stopping the listening session", () => Task.Run(session.VRChatClosed));
        }
    }

    /// <summary>Throws the session away, closing what it has open. Safe when there never was one.</summary>
    private void AbandonSession() => _session?.Abandon();

    private static void LogSession(string line, Exception? ex)
    {
        if (ex is null)
            Log.Information("Listening session: {Line}", line);
        else
            Log.Warning(ex, "Listening session: {Line}", line);
    }
}
