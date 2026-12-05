using Avalonia.Controls;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App;

/// <summary>
/// The Overlay page: every setting of the two overlays. What they share, the headset overlay, the
/// desktop overlay, and the pop-ups of both.
/// </summary>
/// <remarks>
/// The settings stay on the page whichever way each switch is set: a moderator arranges where a
/// panel will sit and then turns it on, not the other way round.
/// </remarks>
public sealed partial class MainWindow
{
    internal const string HeadsetCardTitle = "Headset";

    internal const string DesktopCardTitle = "Desktop";

    private void RenderOverlayPage()
    {
        var overlay = _snapshot.OverlayOrNone;

        Quietly(() =>
        {
            _overlayOnBox.IsChecked = overlay.On;
            _pushSpeed.Follow(_snapshot.OverlayPushSpeed);
            _gripSensitivity.Follow(_snapshot.OverlayGripSensitivity);
        });

        _body.Children.Add(SharedOverlayCard());

        var placement = Ui.Label("Placement");
        placement.Tag = new SectionMark("Placement");

        var headset = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                Ui.Field("Button place", ButtonPlaceChoices(_snapshot.OverlayButtonPlace)),
                Ui.Field("Shortcut", ShortcutChoices(_snapshot.OverlayButtonShortcut)),
                Ui.Field("Direction", DirectionChoices(_snapshot.OverlayButtonShortcut)),
                Ui.Field("Hold time", HoldChoices(_snapshot.OverlayButtonShortcut)),
                _pushSpeed.Build("Push speed"),
                _gripSensitivity.Build("Grip sensitivity"),
                Ui.Hairline(),
                placement,
                PlacementControls(overlay.PlacementOrDefault, overlay.Holding),
            },
        };

        _body.Children.Add(Ui.Card(headset, HeadsetCardTitle, HeaderSwitch(_overlayOnBox)));
        _body.Children.Add(Ui.Card(DesktopOverlayCard(), DesktopCardTitle, HeaderSwitch(_desktopOverlayOn)));

        RenderPopUpsCard();
    }

    /// <summary>
    /// The Overlay page's parts that are put in where they stand: the kept switches and sliders,
    /// so that saving what one is dragged to does not build the page again under the hand, and the
    /// headset pop-ups' status.
    /// </summary>
    private void RefreshOverlayPage()
    {
        _sharedOverlay!.Refresh();

        var placement = _snapshot.OverlayOrNone.PlacementOrDefault;

        Quietly(() =>
        {
            RefreshDesktopOverlayControls();
            RefreshDesktopNotifyControls();
            _pushSpeed.Follow(_snapshot.OverlayPushSpeed);
            _gripSensitivity.Follow(_snapshot.OverlayGripSensitivity);
            _widthSlider.Follow(placement.Width);
            _curveSlider.Follow(placement.Curve);
            FollowNotifySliders();
        });

        FillNotifyStatus();
    }
}
