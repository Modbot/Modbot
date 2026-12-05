using Avalonia.Controls;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App;

/// <summary>
/// The SteamVR page: two cards side by side, one for the main panel's status and one for the
/// pop-ups'.
/// </summary>
/// <remarks>
/// The numbers change about once a second while a panel draws. So the cards are filled where they
/// stand (<see cref="Parts.PanelStatus"/>): a page built again for them would cut a slider drag
/// short.
/// </remarks>
public sealed partial class MainWindow
{
    internal const string PanelCardTitle = "Panel";

    // The places the last build of the SteamVR page made for what changes. The pop-ups' pill is not
    // the Settings card's: the palette draws other pages into a spare panel, which would take it.
    private Border? _steamVrPill;
    private Button? _steamVrLook;
    private StackPanel? _steamVrStatus;
    private Border? _steamVrPopUpsPill;
    private StackPanel? _steamVrPopUpsStatus;

    /// <summary>
    /// Adds the two cards to the page. <see cref="FillSteamVrStatus"/> fills both. While the
    /// headset overlay is off, the main panel's card carries its switch in the header.
    /// </summary>
    private void RenderSteamVrStatus(bool on)
    {
        _steamVrPill = new Border();
        _steamVrStatus = new StackPanel { Spacing = 12 };
        _steamVrPopUpsPill = new Border();
        _steamVrPopUpsStatus = new StackPanel { Spacing = 12 };
        _steamVrLook = null;

        var head = Ui.WithStatus(_steamVrPill);

        if (on)
        {
            _steamVrLook = Ui.Button("Look for SteamVR now");
            _steamVrLook.Click += (_, _) => _actions.AttachSteamVr();
            _steamVrLook.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            head.Children.Add(_steamVrLook);
        }
        else
        {
            Quietly(() => _steamVrOnBox.IsChecked = false);
        }

        var panel = Ui.Card(
            new StackPanel { Spacing = 12, Children = { head, _steamVrStatus } },
            PanelCardTitle,
            on ? null : HeaderSwitch(_steamVrOnBox));

        var popUps = Ui.Card(
            new StackPanel { Spacing = 12, Children = { Ui.WithStatus(_steamVrPopUpsPill), _steamVrPopUpsStatus } },
            PopUpsCardTitle);

        Grid.SetColumn(popUps, 1);
        _body.Children.Add(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ColumnSpacing = 12,
            Children = { panel, popUps },
        });
    }

    /// <summary>What the two cards say right now. None of it takes a click.</summary>
    private void FillSteamVrStatus()
    {
        if (_steamVrPill is null || _steamVrStatus is null)
            return;

        var overlay = _snapshot.OverlayOrNone;

        _steamVrPill.Child = StatePill(overlay.On, overlay.Attached, overlay.State);

        // Looking again while the panel is attached does nothing.
        if (_steamVrLook is not null)
            _steamVrLook.IsVisible = !overlay.Attached;

        _steamVrStatus.Children.Clear();

        if (overlay.On)
        {
            var lines = new List<(string, string)>
            {
                ("Attached since", Clock(overlay.AttachedAt)),
                ("Screen", overlay.Showing),
                ("People", $"{overlay.People:N0}"),
            };

            if (overlay.Alert is { } alert)
                lines.Add(("Alert", alert));

            if (overlay.Problem is { } problem)
                lines.Add(("Problem", problem));

            // The pill already says attached. The sentence is for when it is not; the Debug page keeps it.
            if (!overlay.Attached)
                _steamVrStatus.Children.Add(Ui.Text(overlay.Detail, Ui.T.Density.TextSmall, Ui.T.TextBrush));

            _steamVrStatus.Children.Add(ShortLines(lines));
        }

        // Hidden while empty, so it leaves no gap of its own.
        _steamVrStatus.IsVisible = _steamVrStatus.Children.Count > 0;

        FillNotifyStatus();
    }

    /// <summary>
    /// A status card's lines: names in one column, values in the other, wrapping in what room a
    /// card half the window wide has.
    /// </summary>
    private static Control ShortLines(IReadOnlyList<(string Label, string Value)> lines)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10, RowSpacing = 6 };

        for (var row = 0; row < lines.Count; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            var caption = Ui.Label(lines[row].Label);
            caption.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            var value = Ui.Text(lines[row].Value, Ui.T.Density.TextSmall, Ui.T.TextBrush);

            Grid.SetRow(caption, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            grid.Children.Add(caption);
            grid.Children.Add(value);
        }

        return grid;
    }

    /// <summary>The SteamVR page's part that is put in where it stands: both panels' status.</summary>
    private void RefreshSteamVr() => FillSteamVrStatus();

    /// <summary>
    /// <paramref name="next"/> with what <see cref="RefreshSteamVr"/> and
    /// <see cref="RefreshOverlayPage"/> put in taken from the snapshot the page was drawn from.
    /// What changes a control is left to be compared: either switch, what the panel is fixed to,
    /// and what is holding it.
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
}
