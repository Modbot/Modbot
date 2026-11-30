using Avalonia.Controls;
using Avalonia.Layout;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;
using Modbot.Overlay;

namespace Modbot.Companion.App;

/// <summary>
/// The status block at the top of the SteamVR page: whether the panel is up, its numbers, where it
/// sits and what it shows.
/// </summary>
/// <remarks>
/// The numbers change about once a second while the panel draws. So the block is filled where it
/// stands, and so is the notification overlay's status on its card
/// (<see cref="Parts.PanelStatus"/>): a page built again for them would cut a slider drag short.
/// </remarks>
public sealed partial class MainWindow
{
    // The places the last build of the SteamVR page made for what changes.
    private Border? _steamVrPill;
    private StackPanel? _steamVrStatus;
    private StackPanel? _steamVrShowing;

    /// <summary>
    /// Adds the block to the page: a card for the status and, while the overlay is on, the Showing
    /// card under it. <see cref="FillSteamVrStatus"/> fills both.
    /// </summary>
    private void RenderSteamVrStatus(bool on)
    {
        _steamVrPill = new Border { VerticalAlignment = VerticalAlignment.Center };
        _steamVrStatus = new StackPanel { Spacing = 12 };

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _steamVrPill } };

        if (on)
        {
            var attach = Ui.Button("Look for SteamVR now");
            attach.Click += (_, _) => _actions.AttachSteamVr();
            head.Children.Add(attach);
        }

        _body.Children.Add(Ui.Card(new StackPanel { Spacing = 12, Children = { head, _steamVrStatus } }, "Status"));

        if (!on)
        {
            _steamVrShowing = null;
            return;
        }

        _steamVrShowing = new StackPanel { Spacing = 6 };
        _body.Children.Add(Ui.Card(_steamVrShowing, "Showing"));
    }

    /// <summary>What the block says right now. None of it takes a click.</summary>
    private void FillSteamVrStatus()
    {
        if (_steamVrPill is null || _steamVrStatus is null)
            return;

        var overlay = _snapshot.OverlayOrNone;

        _steamVrPill.Child = StatePill(overlay.On, overlay.Attached, overlay.State);
        _steamVrStatus.Children.Clear();

        if (overlay.On)
        {
            _steamVrStatus.Children.Add(Ui.Text(overlay.Detail, Ui.T.Density.TextSmall, Ui.T.TextBrush));
            _steamVrStatus.Children.Add(StatTiles(
                Ui.Stat("attached since", Clock(overlay.AttachedAt)),
                Ui.Stat("frames drawn", $"{overlay.FramesDrawn:N0}"),
                Ui.Stat("last drawn", Clock(overlay.LastDrawnAt))));
        }

        var placement = overlay.PlacementOrDefault;
        var offset = placement.Offset;
        var where = placement.Anchor switch
        {
            OverlayAnchor.World => $"{offset.X:0.00} m, {offset.Y:0.00} m up, {-offset.Z:0.00} m into the room",
            _ => $"{offset.X:0.00} m right, {-offset.Y:0.00} m down, {-offset.Z:0.00} m ahead",
        };

        _steamVrStatus.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Line("Offset", where),
                Line("Picture", $"{OverlayHost.DefaultResolution}×{OverlayHost.DefaultResolution}"),
            },
        });

        if (_steamVrShowing is null)
            return;

        _steamVrShowing.Children.Clear();
        _steamVrShowing.Children.AddRange(
        [
            Line("Screen", overlay.Showing),
            Line("People", $"{overlay.People:N0}"),
            Line("Roster", overlay.RosterAge),
            Line("Alert", overlay.Alert ?? "none"),
            Line("Problem", overlay.Problem ?? "none"),
            Line("Reading from", overlay.FollowingServer ?? "no server"),
        ]);

        if (overlay.PinnedSample is { } pinned)
            _steamVrShowing.Children.Add(Line("Pinned sample", pinned));
    }

    /// <summary>
    /// The SteamVR page's parts that are put in where they stand: both panels' status, and the
    /// sliders, so that saving what one is dragged to does not build the page again under the hand.
    /// </summary>
    private void RefreshSteamVr()
    {
        var placement = _snapshot.OverlayOrNone.PlacementOrDefault;

        Quietly(() =>
        {
            _pushSpeed.Follow(_snapshot.OverlayPushSpeed);
            _gripSensitivity.Follow(_snapshot.OverlayGripSensitivity);
            _widthSlider.Follow(placement.Width);
            _curveSlider.Follow(placement.Curve);
            FollowNotifySliders();
        });

        FillSteamVrStatus();
        FillNotifyStatus();
    }

    /// <summary>
    /// <paramref name="next"/> with what <see cref="RefreshSteamVr"/> puts in taken from the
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

    /// <summary>A panel's state in a word or two, for either panel on the page.</summary>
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

    /// <summary>Three numbers side by side, each as wide as the others.</summary>
    private static Control StatTiles(params Control[] tiles)
    {
        var stats = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 10 };

        for (var index = 0; index < tiles.Length; index++)
        {
            Grid.SetColumn(tiles[index], index);
            stats.Children.Add(tiles[index]);
        }

        return stats;
    }
}
