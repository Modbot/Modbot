using Modbot.Companion.Dictation;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;

namespace Modbot.Overlay.Views;

/// <summary>How far a stick hold has got, as the button shows it.</summary>
/// <param name="SecondsLeft">Whole seconds still to go: 5, 4, 3, 2, 1.</param>
/// <param name="Progress">How far through, 0 to 1, in the steps <see cref="StickHold.ProgressSteps"/> sets.</param>
public sealed record ButtonCountdown(int SecondsLeft, float Progress);

/// <summary>What the Dictate button on the button's second row is doing.</summary>
public enum DictateState
{
    /// <summary>No Dictate button: the card is the show and hide button alone.</summary>
    Off,

    /// <summary>Ready to listen: a microphone.</summary>
    Idle,

    /// <summary>The microphone is starting and not yet hearing: the same ring, labelled Starting.</summary>
    Starting,

    /// <summary>Listening: the microphone, with sound arcs and a meter that follow how loud the voice is.</summary>
    Listening,

    /// <summary>Writing out what was said: a ring of dots that turns.</summary>
    Writing,

    /// <summary>The words are on their way to AI Chat and the answer has not begun: the same ring, labelled Sending.</summary>
    Sending,

    /// <summary>Fetching the speech model the first time: the ring and how far it has got.</summary>
    GettingReady,

    /// <summary>A listening session is hearing both sides: an ear. A tap stops it.</summary>
    Ear,
}

/// <summary>
/// Everything the show and hide button draws: whether the headset panel is up, the shortcut written
/// under the label, and the count while the shortcut stick is being held.
/// </summary>
/// <param name="PanelShown">
/// Whether the headset panel is showing. The eye is struck through while it is and open while it is
/// not; the countdown says "Hide" or "Show" to match.
/// </param>
/// <param name="Shortcut">The words under the label. Empty while the shortcut is off. One place holds the default (<see cref="OverlayButton.DefaultShortcut"/>).</param>
/// <param name="Countdown">Set while the stick is held, which puts the seconds left and a filling bar on the face.</param>
/// <param name="Dictate">The Dictate button under the show and hide button. <see cref="DictateState.Off"/> leaves the card as it was.</param>
/// <param name="Percent">How much of the speech model has come, 0 to 100, while <paramref name="Dictate"/> is getting ready.</param>
/// <param name="Level">How loud the voice is, 0 to <see cref="DictationController.LevelSteps"/>, while <paramref name="Dictate"/> is listening.</param>
/// <param name="Notice">A few words that take the place of the Dictate label for a few seconds ("Nothing heard", "Could not send"), or null.</param>
/// <param name="Frame">Which of 8 steps the moving picture is at. Set by the button's host while something moves, never by the caller.</param>
public sealed record ButtonScreen(
    bool PanelShown,
    string Shortcut,
    ButtonCountdown? Countdown = null,
    DictateState Dictate = DictateState.Off,
    int Percent = 0,
    int Frame = 0,
    int Level = 0,
    string? Notice = null)
{
    /// <summary>The panel is up: the button offers to hide it.</summary>
    public static ButtonScreen Shown { get; } = new(true, OverlayButton.DefaultShortcut);

    /// <summary>The panel is down: the button offers to bring it back.</summary>
    public static ButtonScreen Hidden { get; } = new(false, OverlayButton.DefaultShortcut);

    /// <summary>What the button says beside its eye. The eye, open or struck through, says what a click will do.</summary>
    public string Label => "HUD/UI";

    /// <summary>What a click, or a finished stick hold, will do.</summary>
    private string Verb => PanelShown ? "Hide" : "Show";

    /// <summary>
    /// The line under the label: the shortcut, or while the stick is held what it will do and when
    /// ("Hide in 3"), so the hold can be seen counting down.
    /// </summary>
    public string Line => Countdown is { } count ? $"{Verb} in {count.SecondsLeft}" : Shortcut;

    /// <summary>
    /// The screen with the Dictate row set from where the controller is. A <paramref name="state"/> of
    /// null leaves the row off.
    /// </summary>
    public ButtonScreen WithDictate(DictationState? state, int percent, int level = 0, string? notice = null) => state switch
    {
        null => this with { Dictate = DictateState.Off, Percent = 0, Level = 0, Notice = null },
        DictationState.Listening => this with
        {
            Dictate = DictateState.Listening, Percent = 0, Level = Math.Clamp(level, 0, DictationController.LevelSteps), Notice = null,
        },
        DictationState.Starting => this with { Dictate = DictateState.Starting, Percent = 0, Level = 0, Notice = null },
        DictationState.Writing => this with { Dictate = DictateState.Writing, Percent = 0, Level = 0, Notice = null },
        DictationState.Sending => this with { Dictate = DictateState.Sending, Percent = 0, Level = 0, Notice = null },
        DictationState.Preparing => this with { Dictate = DictateState.GettingReady, Percent = percent, Level = 0, Notice = null },
        _ => this with { Dictate = DictateState.Idle, Percent = 0, Level = 0, Notice = notice },
    };

    /// <summary>
    /// The screen with what a listening session has to show: the ear while it listens, otherwise
    /// <paramref name="notice"/> on the button for as long as one is given. Either puts the row there
    /// when Dictate is not offered; with neither the screen is as it was.
    /// </summary>
    public ButtonScreen WithSession(bool listening, string? notice = null)
    {
        if (listening)
            return this with { Dictate = DictateState.Ear, Percent = 0, Level = 0, Notice = null };

        // A dictation going on keeps saying what it is doing.
        return notice is { Length: > 0 } && Dictate is DictateState.Off or DictateState.Idle
            ? this with { Dictate = DictateState.Idle, Notice = notice }
            : this;
    }

    /// <summary>What the Dictate button says: "AI" while it waits for a tap, otherwise what it is doing. A notice takes its place while there is one.</summary>
    public string DictateLabel => Notice is { Length: > 0 } notice && Dictate is DictateState.Idle
        ? notice
        : Dictate switch
        {
            DictateState.Starting => "Starting",
            DictateState.Listening or DictateState.Ear => "Listening",
            DictateState.Writing => "Writing",
            DictateState.Sending => "Sending",
            DictateState.GettingReady => "Getting ready",
            _ => "AI",
        };

    /// <summary>The words beside the Dictate label while the model comes down, or empty.</summary>
    public string DictatePercent => Dictate is DictateState.GettingReady ? $"{Math.Clamp(Percent, 0, 100)}%" : "";

    /// <summary>
    /// Whether the Dictate button has a picture that turns on its own, which the host redraws each step.
    /// Listening is not one: it changes only as the voice does, when the screen itself changes.
    /// </summary>
    public bool DictateMoves => Dictate is DictateState.Starting or DictateState.Writing or DictateState.Sending or DictateState.GettingReady;
}
