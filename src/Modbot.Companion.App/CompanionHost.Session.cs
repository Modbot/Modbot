using Avalonia.Threading;
using Modbot.Companion.App.Dictation;
using Modbot.Companion.Dictation;
using Modbot.Companion.Listening;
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
            new GameSound(() => VRChatWindow.Look(0).Owner, _clock, LogSession),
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

    /// <summary>Draws what the session is at now. On the window's thread.</summary>
    private void SessionChanged()
    {
        if (_session is not { } session)
            return;

        // Said only while nothing is going on; a draft has its own place for it.
        var says = session.State is ListeningSessionState.Idle ? session.Problem : null;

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
            _session?.Abandon();
        else if (state is ListeningState.Waiting && _session?.State is ListeningSessionState.Listening)
            _session.VRChatClosed();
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
