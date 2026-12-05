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
        private readonly SliderRow _opacity = new(
            SharedOverlaySettings.MinimumOpacity, SharedOverlaySettings.MaximumOpacity, 1, v => $"{Math.Round(v):0}%", buttonStep: 5);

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

            _opacity.Slider.ValueChanged += (_, e) =>
            {
                if (!_window.Quiet)
                    _window._actions.SetSharedOverlay(_window._snapshot.SharedOverlay with { Opacity = (int)Math.Round(e.NewValue) });
            };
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

            return new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    _editMode,
                    Ui.Field("Colours", colours),
                    _showButton,
                    _opacity.Build("Opacity"),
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

            _opacity.Follow(shared.Opacity);
        });
    }
}
