using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App;

/// <summary>
/// The Settings page's Pop-ups card, under Alerts: how long a pop-up stays and where pop-ups
/// appear, the headset's switch, where in the view its pop-up panel sits and how big it is, and the
/// desktop's switch. The pop-ups' opacity is on the Overlay page's Shared card.
/// </summary>
/// <remarks>
/// <para>Its own file because the two overlays are two things with two sets of settings, and the
/// window is long enough already.</para>
/// <para>The settings stay on the page whichever way each switch is set. A moderator setting up for
/// the first time arranges where the pop-ups will appear and then turns them on, and the way to do
/// that used to be to turn them on, arrange them, and turn them off again (two overlay modes
/// design §6.1).</para>
/// </remarks>
public sealed partial class MainWindow
{
    // Built once and re-attached on every render, like the other switches and sliders: the window
    // redraws on a timer, and a control rebuilt every second loses the click or the drag on it.
    internal const string PopUpsCardTitle = "Pop-ups";

    private readonly CheckBox _notifyOnBox = new();
    private SliderRow _notifyAcross = null!;
    private SliderRow _notifyDown = null!;
    private SliderRow _notifyDistance = null!;
    private SliderRow _notifyWidth = null!;
    private bool _notifyWired;

    // Both surfaces' pop-ups: how long one stays, and the spot they appear at.
    private readonly SliderRow _popUpSeconds = new(
        NotifyOverlaySettings.MinSeconds, NotifyOverlaySettings.MaxSeconds, 1, v => $"{v:0} s", buttonStep: 1);

    private readonly Dictionary<ScreenSpot, Button> _popUpSpots = [];

    // The place the last build of the card made in its header for what changes.
    private Border? _notifyPill;

    private NotifyOverlaySettings NotifySettings => _snapshot.NotifyOverlayOrNone.SettingsOrDefault;

    /// <summary>The Pop-ups card, filled by <see cref="RefreshPopUpControls"/> after every build.</summary>
    private Control PopUpsCard()
    {
        WireNotifyControls();
        WireDesktopNotify();

        _notifyPill = new Border { VerticalAlignment = VerticalAlignment.Center };

        // Both switches are kept, so each comes out of the last build's row before going into this one.
        DetachFromParent(_notifyOnBox);
        DetachFromParent(_desktopNotifyOn);

        // Six spots do not fit on one line at the window's narrowest, so this row wraps.
        var spots = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        spots.Classes.Add(Ui.ChoiceRowClass);
        foreach (var spot in Enum.GetValues<ScreenSpot>())
        {
            DetachFromParent(_popUpSpots[spot]);
            spots.Children.Add(_popUpSpots[spot]);
        }

        // What both surfaces' pop-ups share, then the headset's switch with everything that is
        // the headset's alone under it, then the desktop's switch.
        var lines = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                _popUpSeconds.Build("Pop-up stays"),
                Ui.Field("Where pop-ups appear", spots),
                Ui.Hairline(),
                _notifyOnBox,
            },
        };

        lines.Children.Add(_notifyAcross.Build("Across"));
        lines.Children.Add(_notifyDown.Build("Down"));
        lines.Children.Add(_notifyDistance.Build("Distance"));
        lines.Children.Add(_notifyWidth.Build("Width"));

        var reset = Ui.Button("Bring to me");
        // Where the panel was put is what goes back; the spot, the time and the opacity are the
        // desktop's too and stay as they are.
        reset.Click += (_, _) => _actions.SetNotifyOverlay(NotifyOverlaySettings.Default with
        {
            On = NotifySettings.On,
            Spot = NotifySettings.Spot,
            Seconds = NotifySettings.Seconds,
            Opacity = NotifySettings.Opacity,
        });
        lines.Children.Add(reset);

        lines.Children.Add(Ui.Hairline());
        lines.Children.Add(_desktopNotifyOn);

        return lines;
    }

    /// <summary>What the card says right now, put into the controls it keeps.</summary>
    private void RefreshPopUpControls()
    {
        var shared = _snapshot.SharedOverlay;

        _popUpSeconds.Follow(shared.PopUpSeconds);

        // Pop-ups that either surface has been moved off the spot are on no spot, so none is
        // lit; choosing one, the saved one included, puts both back on it.
        var movedByHand = NotifySettings.Placed is not null || _snapshot.DesktopNotifyOrDefault.Placed is not null;

        foreach (var (spot, button) in _popUpSpots)
            Ui.SetPrimary(button, spot == shared.PopUpSpot && !movedByHand);

        _notifyOnBox.IsChecked = NotifySettings.On;
        FollowNotifySliders();
        RefreshDesktopNotifyControls();
        FillNotifyStatus();
    }

    private void FollowNotifySliders()
    {
        var settings = NotifySettings;

        _notifyAcross.Follow(settings.Across);
        _notifyDown.Follow(settings.Down);
        _notifyDistance.Follow(settings.Distance);
        _notifyWidth.Follow(settings.Width);
    }

    /// <summary>
    /// The pop-ups' status, put in where it stands: the pill in the Settings card's header, and the
    /// SteamVR page's Pop-ups card.
    /// </summary>
    private void FillNotifyStatus()
    {
        var notifications = _snapshot.NotifyOverlayOrNone;
        var on = notifications.SettingsOrDefault.On;

        if (_notifyPill is not null)
            _notifyPill.Child = StatePill(on, notifications.Attached, notifications.State);

        if (_steamVrPopUpsPill is null || _steamVrPopUpsStatus is null)
            return;

        _steamVrPopUpsPill.Child = StatePill(on, notifications.Attached, notifications.State);
        _steamVrPopUpsStatus.Children.Clear();

        // What failed, as the main panel's status says it.
        if (on && notifications.State == OverlayStatus.CouldNotStartState)
            _steamVrPopUpsStatus.Children.Add(Ui.Text(notifications.Detail, Ui.T.Density.TextSmall, Ui.T.TextBrush));

        // Only while something is running is there anything to say about it.
        if (on && notifications.Attached)
        {
            _steamVrPopUpsStatus.Children.Add(ShortLines(
            [
                ("Attached since", Clock(notifications.AttachedAt)),
                ("Frames drawn", $"{notifications.FramesDrawn:N0}"),
                ("Pop-ups up", $"{notifications.PopUps:N0}"),
            ]));
        }

        // Hidden while empty, so it leaves no gap of its own.
        _steamVrPopUpsStatus.IsVisible = _steamVrPopUpsStatus.Children.Count > 0;
    }

    private void WireNotifyControls()
    {
        if (_notifyWired)
            return;

        _notifyWired = true;

        _popUpSeconds.Slider.ValueChanged += (_, e) =>
        {
            if (!Quiet)
                _actions.SetSharedOverlay(_snapshot.SharedOverlay with { PopUpSeconds = (float)e.NewValue });
        };

        foreach (var spot in Enum.GetValues<ScreenSpot>())
        {
            var button = Ui.Button(NotifyOverlaySettings.Name(spot));
            var picked = spot;
            button.Click += (_, _) => _actions.ChoosePopUpSpot(picked);
            _popUpSpots[spot] = button;
        }

        _notifyAcross = NotifySlider(-NotifyOverlaySettings.MaxFine, NotifyOverlaySettings.MaxFine, 0.02, (s, v) => s with { Across = (float)v });
        _notifyDown = NotifySlider(-NotifyOverlaySettings.MaxFine, NotifyOverlaySettings.MaxFine, 0.02, (s, v) => s with { Down = (float)v });
        _notifyDistance = NotifySlider(NotifyOverlaySettings.MinDistance, NotifyOverlaySettings.MaxDistance, 0.05, (s, v) => s with { Distance = (float)v });
        _notifyWidth = NotifySlider(NotifyOverlaySettings.MinWidth, NotifyOverlaySettings.MaxWidth, 0.05, (s, v) => s with { Width = (float)v });

        // Named for Ctrl K, where "Headset" alone would not say what it turns on.
        _notifyOnBox.Content = Ui.Text("Headset", Ui.T.Density.TextSmall, Ui.T.TextBrush);
        _notifyOnBox.Tag = new SwitchMark("Headset pop-ups");
        _notifyOnBox.IsCheckedChanged += (_, _) =>
        {
            if (!Quiet)
                _actions.SetNotifyOverlay(NotifySettings with { On = _notifyOnBox.IsChecked == true });
        };
    }

    private SliderRow NotifySlider(double minimum, double maximum, double step, Func<NotifyOverlaySettings, double, NotifyOverlaySettings> change)
    {
        var row = new SliderRow(minimum, maximum, step, v => $"{v:0.00} m", buttonStep: step);

        row.Slider.ValueChanged += (_, e) =>
        {
            if (!Quiet)
                _actions.SetNotifyOverlay(change(NotifySettings, e.NewValue));
        };

        return row;
    }
}
