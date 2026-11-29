using Modbot.Companion.Clips;

namespace Modbot.Companion.Presentation;

/// <summary>
/// Whether Modbot's bubble is on screen in VRChat's HUD row right now, and if so where, how big,
/// what it says and whether it is lit (<c>2026-10-05-desktop-overlay-escape-menu-design.md</c> §3).
/// </summary>
/// <remarks>
/// Plain code, so the decision can be tested without a screen or a VRChat. The window that draws
/// the bubble only carries it out.
/// </remarks>
/// <param name="Metrics">The bubble's sizes, in pixels of VRChat's picture, for this window size.</param>
/// <param name="ScreenX">Where the window's left edge (the backing panel's) goes across the whole desktop, in pixels.</param>
/// <param name="ScreenY">Where the window's top edge goes down the whole desktop, in pixels.</param>
/// <param name="Label">The shortcut as VRChat writes its own labels, such as <c>Ctrl+Alt+M</c>.</param>
/// <param name="Lit">Whether the desktop overlay is open: Modbot purple, rather than grey.</param>
public sealed record EscapeBubblePlan(EscapeBubbleMetrics Metrics, int ScreenX, int ScreenY, string Label, bool Lit)
{
    /// <summary>The shortest a backing panel may come out, in pixels, before there is no bubble.</summary>
    public const int MinPanelHeight = 4;

    /// <summary>Where the bubble goes in edit mode with no VRChat row to put it in: about where the row is on a full screen.</summary>
    public static (int X, int Y) EditModeSpot => (40, 124);

    /// <summary>
    /// The bubble for what is known now, or null when there should be none: the desktop overlay is
    /// off, VRChat's window is not there or is minimised, its picture is too small to place
    /// anything in, the button is switched off in the settings, the panel would start past the picture's right edge, or the panel would be
    /// under <see cref="MinPanelHeight"/> pixels tall. VRChat does not have to be the window in front.
    /// In edit mode, with the overlay and the button on, there is a bubble even with no row to put it
    /// in, so it can be moved without VRChat, as the pop-ups can: it goes at
    /// <see cref="EditModeSpot"/>.
    /// </summary>
    /// <param name="overlayOn">The desktop overlay setting.</param>
    /// <param name="overlayVisible">Whether the overlay's window is up now.</param>
    /// <param name="window">VRChat's window as Windows last described it.</param>
    /// <param name="clientLeft">Where VRChat's picture starts across the desktop.</param>
    /// <param name="clientTop">Where VRChat's picture starts down the desktop.</param>
    /// <param name="shortcut">The overlay's shortcut as saved, such as <c>mod+alt+m</c>.</param>
    /// <param name="buttonShown">The setting for showing the button in VRChat; off means no bubble, whatever else is true.</param>
    /// <param name="editMode">Whether edit mode is on.</param>
    public static EscapeBubblePlan? For(
        bool overlayOn,
        bool overlayVisible,
        GameWindow window,
        int clientLeft,
        int clientTop,
        string? shortcut,
        bool buttonShown = true,
        bool editMode = false)
    {
        if (!overlayOn || !buttonShown)
            return null;

        var label = EscapeBubbleLayout.Label(shortcut) ?? string.Empty;

        return InTheRow(window, clientLeft, clientTop, label, overlayVisible)
            ?? (editMode
                ? new EscapeBubblePlan(
                    EscapeBubbleLayout.For(1918, 1030)!, EditModeSpot.X, EditModeSpot.Y, label, overlayVisible)
                : null);
    }

    private static EscapeBubblePlan? InTheRow(GameWindow window, int clientLeft, int clientTop, string label, bool lit)
    {
        if (!window.HasPicture || EscapeBubbleLayout.For(window.Width, window.Height) is not { } metrics)
            return null;

        // The window is the bubble's backing panel, which is larger than the bubble, so the
        // window's origin is the panel's top-left. The bubble inside keeps its place on the row.
        var (x, y) = metrics.PanelOrigin();

        // A window too narrow for the panel to start inside it, or so short the panel is a sliver,
        // has no row to put a bubble in.
        if (x >= window.Width || metrics.PanelHeight < MinPanelHeight)
            return null;

        return new EscapeBubblePlan(metrics, clientLeft + x, clientTop + y, label, lit);
    }
}
