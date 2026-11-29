using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Modbot.Companion.Presentation;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Views;

namespace Modbot.Companion.App.Tests;

/// <summary>
/// The hand's one rule on the desktop bubble window: with the plain hand both bubbles take clicks,
/// with the slashed hand neither does, Dictate's included. The bar under them answers either way.
/// </summary>
/// <remarks>
/// These press the window's own controls. What Windows does with a click on the real window is not
/// checked here.
/// </remarks>
public sealed class EscapeBubbleHandTests
{
    private static readonly ButtonScreen Card = ButtonScreen.Shown with { Dictate = DictateState.Idle };

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DictatesBubbleAnswersOnlyWithThePlainHand(bool clickThrough, bool editMode)
        => PressOnABubble(Card.DictateLabel, clickThrough, editMode, eyePresses: 0, micPresses: clickThrough ? 0 : 1);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TheEyesBubbleAnswersOnlyWithThePlainHand(bool clickThrough, bool editMode)
        => PressOnABubble(ButtonScreen.Shown.Label, clickThrough, editMode, eyePresses: clickThrough ? 0 : 1, micPresses: 0);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheBarsHandAnswersWithEitherHand(bool clickThrough)
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Shown(clickThrough, editMode: true);
            var saved = new List<DesktopBubbleSettings>();
            window.SwitchesChanged += saved.Add;

            var at = Assert.Single(
                OverlayTargets.Find(window),
                placed => placed.Target is OverlayTarget.ClickThrough).Bounds.Center;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(!clickThrough, Assert.Single(saved).ClickThrough);
            window.Close();
        });
    }

    private static void PressOnABubble(string words, bool clickThrough, bool editMode, int eyePresses, int micPresses)
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Shown(clickThrough, editMode);
            var eye = 0;
            var mic = 0;
            window.Clicked += () => eye++;
            window.DictateClicked += () => mic++;

            var label = Assert.Single(window.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == words);
            var at = label.TranslatePoint(new Point(label.Bounds.Width / 2, label.Bounds.Height / 2), window);
            Assert.NotNull(at);
            window.MouseDown(at.Value, MouseButton.Left);
            window.MouseUp(at.Value, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal((eyePresses, micPresses), (eye, mic));
            window.Close();
        });
    }

    private static EscapeBubbleWindow Shown(bool clickThrough, bool editMode)
    {
        var window = new EscapeBubbleWindow();
        window.Apply(DesktopBubbleSettings.Default with { ClickThrough = clickThrough }, editMode);
        window.SetDictate(Card);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }
}
