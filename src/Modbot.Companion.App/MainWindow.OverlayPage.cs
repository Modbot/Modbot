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

    // The places the last build of the Headset card made for the panel's status.
    private Border? _headsetPill;
    private Button? _headsetLook;
    private StackPanel? _headsetWords;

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

        _headsetPill = new Border { VerticalAlignment = VerticalAlignment.Center };
        _headsetWords = new StackPanel { Spacing = 12 };
        _headsetLook = Ui.Button("Look for SteamVR now");
        _headsetLook.HorizontalAlignment = HorizontalAlignment.Left;
        _headsetLook.Click += (_, _) => _actions.AttachSteamVr();

        var headset = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                _headsetLook,
                _headsetWords,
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

        _body.Children.Add(Ui.Card(headset, HeadsetCardTitle, PillAndSwitch(_headsetPill, _overlayOnBox)));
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

        FillHeadsetStatus();
        FillSelfTestButton();
    }

    /// <summary>The headset panel's status right now: the pill, and what is wrong while something is.</summary>
    private void FillHeadsetStatus()
    {
        if (_headsetPill is null || _headsetLook is null || _headsetWords is null)
            return;

        var overlay = _snapshot.OverlayOrNone;

        _headsetPill.Child = StatePill(overlay.On, overlay.Attached, overlay.State);

        // Looking again while the panel is attached does nothing.
        _headsetLook.IsVisible = overlay.On && !overlay.Attached;

        _headsetWords.Children.Clear();

        if (overlay.On)
        {
            // The pill already says attached. The sentence is for when it is not.
            if (!overlay.Attached && overlay.Detail.Length > 0)
                _headsetWords.Children.Add(Ui.Text(overlay.Detail, Ui.T.Density.TextSmall, Ui.T.TextBrush));

            if (overlay.Problem is { } problem)
                _headsetWords.Children.Add(SentenceLine("Problem", problem));
        }

        // Hidden while empty, so it leaves no gap of its own.
        _headsetWords.IsVisible = _headsetWords.Children.Count > 0;
    }

    /// <summary>
    /// A labelled sentence that wraps in the room beside its label. A row stacked sideways gives
    /// its words endless width, so they would run off the card instead.
    /// </summary>
    private static Control SentenceLine(string label, string sentence)
    {
        var caption = Ui.Label(label);
        caption.Width = 120;
        caption.VerticalAlignment = VerticalAlignment.Center;

        var words = Ui.Text(sentence, Ui.T.Density.TextSmall, Ui.T.TextBrush);
        Grid.SetColumn(words, 1);

        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8,
            Children = { caption, words },
        };
    }
}
