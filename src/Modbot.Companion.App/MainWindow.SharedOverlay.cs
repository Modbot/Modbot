using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App;

/// <summary>
/// The Overlay card, on the Settings page and on the SteamVR page: what the headset and the desktop
/// share.
/// </summary>
/// <remarks>
/// <para>One class, kept once for each page. One set of controls for both would not do: the
/// <c>Ctrl+K</c> palette draws the page that is not open into a spare panel, which would take the
/// controls out of the open card.</para>
/// <para>The card is put into its kept controls by <see cref="SharedOverlayCopy.Refresh"/>, on
/// every tick, and neither page is built again for these values
/// (<see cref="Parts.Shared"/>), so a slider being dragged is not cut short. None of it is ever
/// disabled: the values are saved whether or not either overlay is on.</para>
/// </remarks>
public sealed partial class MainWindow
{
    internal const string SharedOverlayCardTitle = "Overlay";

    private SharedOverlayCopy? _settingsSharedOverlay;
    private SharedOverlayCopy? _steamVrSharedOverlay;

    private SharedOverlayCopy SharedOverlayOn(Page page) => page is Page.SteamVr
        ? _steamVrSharedOverlay ??= new SharedOverlayCopy(this)
        : _settingsSharedOverlay ??= new SharedOverlayCopy(this);

    /// <summary>A page's copy of the card, filled in.</summary>
    private Control SharedOverlayCard(Page page)
    {
        var copy = SharedOverlayOn(page);
        var content = copy.Build();
        copy.Refresh();
        return Ui.Card(content, SharedOverlayCardTitle);
    }

    /// <summary>One page's controls for the card, built once and put back on every build.</summary>
    private sealed class SharedOverlayCopy
    {
        private readonly MainWindow _window;
        private readonly CheckBox _editMode = new();
        private readonly Button _modbotColours = Ui.Button("Modbot");
        private readonly Button _vrchatColours = Ui.Button("VRChat");
        private readonly CheckBox _showButton = new();
        private readonly TextBlock _secondsLabel = Ui.Dim("");
        private readonly Slider _seconds = SharedSlider(NotifyOverlaySettings.MinSeconds, NotifyOverlaySettings.MaxSeconds);
        private readonly TextBlock _opacityLabel = Ui.Dim("");
        private readonly Slider _opacity = SharedSlider(SharedOverlaySettings.MinimumOpacity, SharedOverlaySettings.MaximumOpacity);
        private readonly Dictionary<ScreenSpot, Button> _spots = [];

        /// <summary>The pointer that last pressed one of the sliders, to ask whether it still holds it.</summary>
        private IPointer? _pointer;

        public SharedOverlayCopy(MainWindow window)
        {
            _window = window;

            // On the way down, because the slider marks a press on its track as handled.
            foreach (var slider in new[] { _seconds, _opacity })
            {
                slider.AddHandler(
                    InputElement.PointerPressedEvent,
                    (_, e) => _pointer = e.Pointer,
                    RoutingStrategies.Tunnel,
                    handledEventsToo: true);
            }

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

            _seconds.ValueChanged += (_, e) =>
            {
                _secondsLabel.Text = SecondsText((float)e.NewValue);
                if (!_window.Quiet)
                    _window._actions.SetSharedOverlay(_window._snapshot.SharedOverlay with { PopUpSeconds = (float)e.NewValue });
            };

            _opacity.ValueChanged += (_, e) =>
            {
                var percent = (int)Math.Round(e.NewValue);
                _opacityLabel.Text = OpacityText(percent);
                if (!_window.Quiet)
                    _window._actions.SetSharedOverlay(_window._snapshot.SharedOverlay with { Opacity = percent });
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
                     { _editMode, _modbotColours, _vrchatColours, _showButton, _secondsLabel, _seconds, _opacityLabel, _opacity })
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
                    Ui.Field(_secondsLabel, Stepper(_seconds, 1)),
                    Ui.Field(_opacityLabel, Stepper(_opacity, 5)),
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

            Follow(_seconds, shared.PopUpSeconds);
            _secondsLabel.Text = SecondsText(shared.PopUpSeconds);
            Follow(_opacity, shared.Opacity);
            _opacityLabel.Text = OpacityText(shared.Opacity);

            // Pop-ups that either surface has been moved off the spot are on no spot, so none is
            // lit; choosing one, the saved one included, puts both back on it.
            var movedByHand = snapshot.NotifyOverlayOrNone.SettingsOrDefault.Placed is not null
                || snapshot.DesktopNotifyOrDefault.Placed is not null;

            foreach (var (spot, button) in _spots)
                Ui.SetPrimary(button, spot == shared.PopUpSpot && !movedByHand);
        });

        /// <summary>
        /// Puts a slider's thumb where the value is, unless it is being dragged right now.
        /// </summary>
        /// <remarks>
        /// Not <see cref="Refill"/>: a slider keeps focus after a click, and its thumb would then
        /// stay behind a change made elsewhere, with minus and plus stepping from the old value.
        /// An arrow key, minus or plus saves its value before this runs again, so there is nothing
        /// for it to pull back.
        /// </remarks>
        private void Follow(Slider slider, double value)
        {
            var dragged = _pointer?.Captured is Visual held
                && (ReferenceEquals(held, slider) || slider.IsVisualAncestorOf(held));

            if (!dragged && Math.Abs(slider.Value - value) > 0.001)
                slider.Value = value;
        }

        private static string SecondsText(float seconds) => $"Pop-up stays {seconds:0} s";

        private static string OpacityText(int percent) => $"Opacity {percent}%";

        private static Slider SharedSlider(double minimum, double maximum) => new()
        {
            Minimum = minimum,
            Maximum = maximum,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            Width = 300,
            MinHeight = 40,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
    }
}
