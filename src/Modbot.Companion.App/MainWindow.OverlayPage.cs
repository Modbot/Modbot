using Avalonia.Controls;
using Avalonia.Layout;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App;

/// <summary>
/// The Overlay page: every setting of the two overlays. What they share, the headset overlay and
/// the desktop overlay. Their pop-ups are on the Alerts page.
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

        // The two overlays' pop-ups are set on the Alerts page.
        var popUps = Ui.Button(PopUpsCardTitle);
        popUps.HorizontalAlignment = HorizontalAlignment.Left;
        popUps.Click += (_, _) => JumpTo(new SettingEntry(Page.Alerts, PopUpsCardTitle, null));
        _body.Children.Add(popUps);

        _body.Children.Add(SharedOverlayCard());

        var button = Ui.Label("Button");
        button.Tag = new SectionMark("Button");

        var placement = Ui.Label("Placement");
        placement.Tag = new SectionMark("Placement");

        var headset = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                button,
                Ui.Field("Button place", ButtonPlaceChoices(_snapshot.OverlayButtonPlace)),
                Ui.Field("Shortcut", ShortcutChoices(_snapshot.OverlayButtonShortcut)),
                Ui.Field("Direction", DirectionChoices(_snapshot.OverlayButtonShortcut)),
                Ui.Field("Hold time", HoldChoices(_snapshot.OverlayButtonShortcut)),
                Ui.Hairline(),
                placement,
                PlacementControls(overlay.PlacementOrDefault, overlay.Holding),
                // These two are for moving any headset panel by hand, not for the button alone.
                _pushSpeed.Build("Push speed"),
                _gripSensitivity.Build("Grip sensitivity"),
            },
        };

        _body.Children.Add(Ui.Card(headset, HeadsetCardTitle, HeaderSwitch(_overlayOnBox)));
        _body.Children.Add(Ui.Card(DesktopOverlayCard(), DesktopCardTitle, HeaderSwitch(_desktopOverlayOn)));
    }

    /// <summary>
    /// The Overlay page's parts that are put in where they stand: the kept switches and sliders,
    /// so that saving what one is dragged to does not build the page again under the hand.
    /// </summary>
    private void RefreshOverlayPage()
    {
        _sharedOverlay!.Refresh();

        var placement = _snapshot.OverlayOrNone.PlacementOrDefault;

        Quietly(() =>
        {
            RefreshDesktopOverlayControls();
            _pushSpeed.Follow(_snapshot.OverlayPushSpeed);
            _gripSensitivity.Follow(_snapshot.OverlayGripSensitivity);
            _widthSlider.Follow(placement.Width);
            _curveSlider.Follow(placement.Curve);
        });

        if (_offsetText is not null)
            _offsetText.Text = OffsetText(placement);
    }
}
