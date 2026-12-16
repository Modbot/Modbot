namespace Modbot.Overlay;

/// <summary>
/// Which of the headset panels this is.
/// </summary>
/// <remarks>
/// They are separate overlays, not two states of one: separate settings, separate on/off
/// switches, separate handles in the VR runtime (two overlay modes design §1). Every one of them
/// can be grabbed, locked and made click-through.
/// </remarks>
public enum OverlayKind
{
    /// <summary>
    /// The panel a moderator reads and moves around: the roster, recent events, a person's card.
    /// Fixed to the head, a hand or the room, and pointed at with a controller.
    /// </summary>
    Main,

    /// <summary>
    /// The pop-ups, fixed to a corner of the view. Pointed at and grabbed like the others, and
    /// shown even when the main panel is switched off.
    /// </summary>
    Notification,

    /// <summary>
    /// The small show and hide button, fixed to a corner of the view or a wrist. Pointed at and
    /// clicked, never grabbed, and shown even when the main panel is hidden.
    /// </summary>
    Button,

    /// <summary>
    /// The chat panel: your dictated message and the AI's answer streaming in. Hidden until a
    /// dictation opens it, grabbed, moved, resized and closed with the X, like the others.
    /// </summary>
    Chat,
}
