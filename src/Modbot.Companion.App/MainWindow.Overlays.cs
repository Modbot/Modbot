using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App;

/// <summary>
/// The Pop-ups card on the Overlay page: the headset's switch, where in the view its pop-up panel
/// sits and how big it is, and the desktop's switch. The spot, the opacity and how long a pop-up
/// stays are on the Shared card.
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

    // The places the last build of the card made for what changes.
    private Border? _notifyPill;
    private StackPanel? _notifyStatus;

    private NotifyOverlaySettings NotifySettings => _snapshot.NotifyOverlayOrNone.SettingsOrDefault;

    /// <summary>The Pop-ups card, the last one on the Overlay page.</summary>
    private void RenderPopUpsCard()
    {
        var settings = NotifySettings;

        WireNotifyControls();
        WireDesktopNotify();

        Quietly(() =>
        {
            _notifyOnBox.IsChecked = settings.On;
            FollowNotifySliders();
        });

        _notifyPill = new Border();
        _notifyStatus = new StackPanel { Spacing = 12 };

        // Both switches are kept, so each comes out of the last build's row before going into this one.
        DetachFromParent(_notifyOnBox);
        DetachFromParent(_desktopNotifyOn);

        // The headset's switch and pill, then everything that is the headset's alone under them.
        _notifyPill.VerticalAlignment = VerticalAlignment.Center;
        var lines = new StackPanel { Spacing = 12, Children = { Ui.WithStatus(_notifyOnBox, _notifyPill), _notifyStatus } };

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

        _body.Children.Add(Ui.Card(lines, PopUpsCardTitle));

        // Filled now as well as on each refresh: until it is, the pill and the status are empty.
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

    /// <summary>The card's pill and status, put in where they stand.</summary>
    private void FillNotifyStatus()
    {
        if (_notifyPill is null || _notifyStatus is null)
            return;

        var notifications = _snapshot.NotifyOverlayOrNone;
        var on = notifications.SettingsOrDefault.On;

        _notifyPill.Child = StatePill(on, notifications.Attached, notifications.State);
        _notifyStatus.Children.Clear();

        // What failed, as the main panel's status says it.
        if (on && notifications.State == OverlayStatus.CouldNotStartState)
            _notifyStatus.Children.Add(Ui.Text(notifications.Detail, Ui.T.Density.TextSmall, Ui.T.TextBrush));

        // Only while something is running is there anything to say about it.
        if (on && notifications.Attached)
        {
            _notifyStatus.Children.Add(StatTiles(
                Ui.Stat("attached since", Clock(notifications.AttachedAt)),
                Ui.Stat("frames drawn", $"{notifications.FramesDrawn:N0}"),
                Ui.Stat("pop-ups up", $"{notifications.PopUps:N0}")));
        }

        // Hidden while empty, so it leaves no gap of its own.
        _notifyStatus.IsVisible = _notifyStatus.Children.Count > 0;
    }

    private void WireNotifyControls()
    {
        if (_notifyWired)
            return;

        _notifyWired = true;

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
