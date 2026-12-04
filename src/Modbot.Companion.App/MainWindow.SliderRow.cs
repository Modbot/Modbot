using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace Modbot.Companion.App;

public sealed partial class MainWindow
{
    /// <summary>
    /// The one slider of the app: a label, then the slider between a minus and a plus, and its
    /// number. Every slider has the two buttons, for a hand in a headset that cannot land a thumb.
    /// </summary>
    /// <remarks>
    /// The slider and its number are built once and kept, so a drag is not cut short by the
    /// timer; the row and the two buttons are built again around them each time.
    /// </remarks>
    private sealed class SliderRow
    {
        /// <summary>
        /// One width for every slider, and one for every number, so a slider does not move as the
        /// digits change. The row, minus and plus and all, still fits the window at its narrowest.
        /// </summary>
        private const double SliderWidth = 220;

        private const double NumberWidth = 64;

        private readonly TextBlock _number = Ui.Text("", Ui.T.Density.TextSmall, Ui.T.TextDimBrush, wrap: false, mono: true);
        private readonly Func<double, string> _text;
        private readonly double _buttonStep;

        /// <summary>The pointer that last pressed the slider, to ask whether it still holds it.</summary>
        private IPointer? _pointer;

        /// <summary>The minus and plus now around the slider. They are off whenever it is.</summary>
        private Button? _minus;

        private Button? _plus;

        /// <param name="tick">What the thumb snaps to.</param>
        /// <param name="text">The number beside the slider, unit and all.</param>
        /// <param name="buttonStep">How far minus and plus move the value.</param>
        public SliderRow(double minimum, double maximum, double tick, Func<double, string> text, double buttonStep)
        {
            _text = text;
            _buttonStep = buttonStep;

            Slider = new Slider
            {
                Minimum = minimum,
                Maximum = maximum,
                TickFrequency = tick,
                IsSnapToTickEnabled = true,
                Width = SliderWidth,
                MinHeight = 40,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
            };

            // On the way down, because the slider marks a press on its track as handled.
            Slider.AddHandler(
                InputElement.PointerPressedEvent,
                (_, e) => _pointer = e.Pointer,
                RoutingStrategies.Tunnel,
                handledEventsToo: true);

            _number.Width = NumberWidth;
            _number.VerticalAlignment = VerticalAlignment.Center;
            _number.Text = text(Slider.Value);

            // Added before anything a caller adds, so the number is right by the time it saves.
            Slider.ValueChanged += (_, e) => _number.Text = _text(e.NewValue);

            Slider.PropertyChanged += (_, e) =>
            {
                if (e.Property == InputElement.IsEnabledProperty)
                    EnableButtons();
            };
        }

        public Slider Slider { get; }

        /// <summary>The label with its row under it. The Ctrl K palette finds the slider by that label.</summary>
        public Control Build(string label)
        {
            DetachFromParent(Slider);
            DetachFromParent(_number);

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

            _minus = StepButton("−", () => Slider.Value = Math.Max(Slider.Minimum, Slider.Value - _buttonStep));
            _plus = StepButton("+", () => Slider.Value = Math.Min(Slider.Maximum, Slider.Value + _buttonStep));
            EnableButtons();

            row.Children.Add(_minus);
            row.Children.Add(Slider);
            row.Children.Add(_plus);
            row.Children.Add(_number);

            return Ui.Field(label, row);
        }

        /// <summary>
        /// Puts the thumb where the value is, unless it is being dragged right now. Called while
        /// <see cref="Quiet"/>, so that nothing is saved back. A value held back for a drag is still
        /// owed: the window draws its next tick even when that tick says nothing new.
        /// </summary>
        /// <remarks>
        /// A slider keeps focus after a click, so focus is no reason to hold the thumb: it would
        /// stay behind a change made elsewhere, with minus and plus stepping from the old value.
        /// An arrow key, minus or plus saves its value before this runs again, so there is nothing
        /// for it to pull back.
        /// </remarks>
        public void Follow(double value)
        {
            var dragged = _pointer?.Captured is Visual held
                && (ReferenceEquals(held, Slider) || Slider.IsVisualAncestorOf(held));

            if (Math.Abs(Slider.Value - value) > 0.001)
            {
                if (!dragged)
                    Slider.Value = value;
                else if (TopLevel.GetTopLevel(Slider) is MainWindow window)
                    window._thumbHeldBack = true;
            }

            _number.Text = _text(Slider.Value);
        }

        private void EnableButtons()
        {
            if (_minus is not null)
                _minus.IsEnabled = Slider.IsEnabled;

            if (_plus is not null)
                _plus.IsEnabled = Slider.IsEnabled;
        }

        /// <summary>Large enough for a hand in a headset that cannot land a thumb.</summary>
        private static Button StepButton(string caption, Action press)
        {
            var button = Ui.Button(caption);
            button.Width = 48;
            button.Height = 40;
            // The caption is a text block with its own size, so the size goes on it.
            ((TextBlock)button.Content!).FontSize = Ui.T.Density.TextBase * 1.3;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.VerticalAlignment = VerticalAlignment.Center;
            button.Click += (_, _) => press();
            return button;
        }
    }
}
