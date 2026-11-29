namespace Modbot.Companion.App;

/// <summary>
/// What the desktop pop-up window (<see cref="DesktopNotifyWindow"/>) does with the mouse, kept apart
/// from the window so it can be checked without one.
/// </summary>
/// <remarks>
/// The hand has one rule, the same as on the headset's pop-up panel: with the plain hand the pop-up
/// and its buttons take clicks; with the slashed hand, which is <paramref name="ClickThrough"/>, a
/// click passes through the pop-up, its buttons included. The edit mode bar always takes clicks, so
/// the hand can be switched back.
/// </remarks>
/// <param name="AskUp">Whether a card with buttons is up.</param>
internal readonly record struct DesktopNotifyClicks(bool ClickThrough, bool EditMode, bool Locked, bool AskUp)
{
    /// <summary>
    /// Whether only parts of the window take clicks: with the hand slashed, or locked in edit mode,
    /// when the empty parts of the window have nothing to answer with.
    /// </summary>
    public bool PartsOnly => ClickThrough || (EditMode && Locked);

    /// <summary>
    /// Whether the mouse has to be watched to know which part it is over. Outside edit mode there is
    /// no bar, so with the hand slashed there is no part left to find.
    /// </summary>
    public bool NeedsWatch => PartsOnly && EditMode;

    /// <summary>Whether a card's button answers a press.</summary>
    public bool ButtonsAnswer => !ClickThrough;

    /// <summary>Whether the mouse is over a part that takes clicks while only parts do.</summary>
    public bool IsPart(bool overBar, bool overCards) => overBar || (!ClickThrough && overCards);

    /// <summary>Whether a click lands on the window; otherwise it goes through to the game.</summary>
    /// <param name="overPart">The last answer of <see cref="IsPart"/> while the mouse is watched.</param>
    public bool TakesClicks(bool overPart) => PartsOnly ? overPart : EditMode || AskUp;
}
