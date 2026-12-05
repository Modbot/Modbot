using Avalonia.Controls;
using Avalonia.Layout;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App;

/// <summary>
/// The Shared card on the Overlay page: what the headset and the desktop share.
/// </summary>
/// <remarks>
/// The card is put into its kept controls by <see cref="SharedOverlayControls.Refresh"/>, on every
/// tick, and the page is not built again for these values (<see cref="Parts.Shared"/>), so a
/// slider being dragged is not cut short. None of it is ever disabled: the values are saved whether
/// or not either overlay is on.
/// </remarks>
public sealed partial class MainWindow
{
    internal const string SharedOverlayCardTitle = "Shared";

    private SharedOverlayControls? _sharedOverlay;

    /// <summary>The card, filled in.</summary>
    private Control SharedOverlayCard()
    {
        _sharedOverlay ??= new SharedOverlayControls(this);
        var content = _sharedOverlay.Build();
        _sharedOverlay.Refresh();
        return Ui.Card(content, SharedOverlayCardTitle);
    }

    /// <summary>The card's controls, built once and put back on every build.</summary>
    private sealed class SharedOverlayControls
    {
        private readonly MainWindow _window;
        private readonly CheckBox _editMode = new();
        private readonly Button _modbotColours = Ui.Button("Modbot");
        private readonly Button _vrchatColours = Ui.Button("VRChat");
        private readonly CheckBox _showButton = new();
        private readonly SliderRow _seconds = new(
            NotifyOverlaySettings.MinSeconds, NotifyOverlaySettings.MaxSeconds, 1, v => $"{v:0} s", buttonStep: 1);

        private readonly SliderRow _opacity = new(
            SharedOverlaySettings.MinimumOpacity, SharedOverlaySettings.MaximumOpacity, 1, v => $"{Math.Round(v):0}%", buttonStep: 5);

        private readonly Dictionary<ScreenSpot, Button> _spots = [];

        public SharedOverlayControls(MainWindow window)
        {
            _window = window;

            _editMode.Content = Ui.Text("Edit mode", Ui.T.Density.TextSmall, Ui.T.TextBrush);
            _editMode.VerticalAlignment = VerticalAlignment.Center;
            _editMode.IsCheckedChanged += (_, _) =>
            {
                if (!_window.Quiet)
                    _window._actions.SetOverlayEditMode(_editMode.IsChecked == true);
            };

            _modbotColours.Click += (_, _) => _window._actions.SetVRChatColours(false);
            _vrchatColours.Click += (_, _) => _window._actions.SetVRChatColours(true);

            _showButton.Content = Ui.Text("Show Modbot button", Ui.T.Density.TextSmall, Ui.T.TextBrush);
            _showButton.VerticalAlignment = VerticalAlignment.Center;
            _showButton.IsCheckedChanged += (_, _) =>
            {
                if (!_window.Quiet)
                    _window._actions.SetOverlayButtonOn(_showButton.IsChecked == true);
            };

            _seconds.Slider.ValueChanged += (_, e) =>
            {
                if (!_window.Quiet)
                    _window._actions.SetSharedOverlay(_window._snapshot.SharedOverlay with { PopUpSeconds = (float)e.NewValue });
            };

            _opacity.Slider.ValueChanged += (_, e) =>
            {
                if (!_window.Quiet)
                    _window._actions.SetSharedOverlay(_window._snapshot.SharedOverlay with { Opacity = (int)Math.Round(e.NewValue) });
            };

            foreach (var spot in Enum.GetValues<ScreenSpot>())
            {
                var button = Ui.Button(NotifyOverlaySettings.Name(spot));
                var picked = spot;
                button.Click += (_, _) => _window._actions.ChoosePopUpSpot(picked);
                _spots[spot] = button;
            }
        }

        /// <summary>The card's rows around the kept controls. <see cref="Refresh"/> fills them.</summary>
        public Control Build()
        {
            foreach (var control in new Control[]
                     { _editMode, _modbotColours, _vrchatColours, _showButton })
            {
                DetachFromParent(control);
            }

            var colours = Ui.ChoiceRow();
            colours.Children.Add(_modbotColours);
            colours.Children.Add(_vrchatColours);

            // Six spots do not fit on one line at the window's narrowest, so this row wraps.
            var spots = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
            spots.Classes.Add(Ui.ChoiceRowClass);
            foreach (var spot in Enum.GetValues<ScreenSpot>())
            {
                DetachFromParent(_spots[spot]);
                spots.Children.Add(_spots[spot]);
            }

            return new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    _editMode,
                    Ui.Field("Colours", colours),
                    _showButton,
                    _seconds.Build("Pop-up stays"),
                    _opacity.Build("Opacity"),
                    Ui.Field("Where pop-ups appear", spots),
                },
            };
        }

        /// <summary>What the card says right now, with none of its controls answering back.</summary>
        public void Refresh() => _window.Quietly(() =>
        {
            var snapshot = _window._snapshot;
            var shared = snapshot.SharedOverlay;

            _editMode.IsChecked = snapshot.OverlayEditMode;
            Ui.SetPrimary(_modbotColours, !snapshot.VRChatColours);
            Ui.SetPrimary(_vrchatColours, snapshot.VRChatColours);
            _showButton.IsChecked = snapshot.OverlayButtonOn;

            _seconds.Follow(shared.PopUpSeconds);
            _opacity.Follow(shared.Opacity);

            // Pop-ups that either surface has been moved off the spot are on no spot, so none is
            // lit; choosing one, the saved one included, puts both back on it.
            var movedByHand = snapshot.NotifyOverlayOrNone.SettingsOrDefault.Placed is not null
                || snapshot.DesktopNotifyOrDefault.Placed is not null;

            foreach (var (spot, button) in _spots)
                Ui.SetPrimary(button, spot == shared.PopUpSpot && !movedByHand);
        });
    }
}
