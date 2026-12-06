using Avalonia.Controls;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App;

/// <summary>
/// The headset panels' status: the state pill the Headset and Pop-ups cards carry, and what of the
/// status is put in where it stands.
/// </summary>
/// <remarks>
/// The numbers change about once a second while a panel draws. So the status is filled where it
/// stands (<see cref="Parts.PanelStatus"/>): a page built again for it would cut a slider drag
/// short.
/// </remarks>
public sealed partial class MainWindow
{
    /// <summary>
    /// <paramref name="next"/> with what <see cref="RefreshOverlayPage"/> puts in taken from the
    /// snapshot the page was drawn from. What changes a control is left to be compared: either
    /// switch, what the panel is fixed to, and what is holding it.
    /// </summary>
    private static CompanionAppSnapshot IgnoringPanelStatus(CompanionAppSnapshot next, CompanionAppSnapshot drawn)
        => next with
        {
            Overlay = WithDrawnStatus(next.Overlay, drawn.Overlay),
            NotifyOverlay = WithDrawnStatus(next.NotifyOverlay, drawn.NotifyOverlay),
            OverlayPushSpeed = drawn.OverlayPushSpeed,
            OverlayGripSensitivity = drawn.OverlayGripSensitivity,
        };

    private static OverlayStatus? WithDrawnStatus(OverlayStatus? next, OverlayStatus? drawn)
    {
        if (next is null || drawn is null)
            return next;

        return next with
        {
            Attached = drawn.Attached,
            State = drawn.State,
            Detail = drawn.Detail,
            AttachedAt = drawn.AttachedAt,
            FramesDrawn = drawn.FramesDrawn,
            LastDrawnAt = drawn.LastDrawnAt,
            Showing = drawn.Showing,
            People = drawn.People,
            RosterAge = drawn.RosterAge,
            Alert = drawn.Alert,
            Problem = drawn.Problem,
            FollowingServer = drawn.FollowingServer,
            PinnedSample = drawn.PinnedSample,
            Placement = next.Placement is { } now && drawn.Placement is { } was
                ? now with { Offset = was.Offset, Width = was.Width, Curve = was.Curve }
                : next.Placement,
        };
    }

    private static NotifyOverlayStatus? WithDrawnStatus(NotifyOverlayStatus? next, NotifyOverlayStatus? drawn)
    {
        if (next is null || drawn is null)
            return next;

        return next with
        {
            Attached = drawn.Attached,
            State = drawn.State,
            Detail = drawn.Detail,
            AttachedAt = drawn.AttachedAt,
            FramesDrawn = drawn.FramesDrawn,
            LastDrawnAt = drawn.LastDrawnAt,
            PopUps = drawn.PopUps,
            Settings = next.Settings is { } now && drawn.Settings is { } was
                ? now with { Across = was.Across, Down = was.Down, Distance = was.Distance, Width = was.Width }
                : next.Settings,
        };
    }

    /// <summary>A panel's state in a word or two, for either headset panel.</summary>
    private static Control StatePill(bool on, bool attached, string state)
        => !on
            ? Ui.Pill("Off", Ui.T.Palette.TextFaint, Ui.T.Palette.Surface2)
            : attached
                ? Ui.Pill("Attached", Ui.T.Palette.Ok, Ui.T.Palette.OkDim)
                : state switch
                {
                    "refused" => Ui.Pill("Refused", Ui.T.Palette.Danger, Ui.T.Palette.DangerDim),
                    OverlayStatus.CouldNotStartState => Ui.Pill("Could not start", Ui.T.Palette.Danger, Ui.T.Palette.DangerDim),
                    "SteamVR not installed" or "not set up" => Ui.Pill("No SteamVR", Ui.T.Palette.Info, Ui.T.Palette.InfoDim),
                    _ => Ui.Pill("Not running", Ui.T.Palette.Warn, Ui.T.Palette.WarnDim),
                };
}
