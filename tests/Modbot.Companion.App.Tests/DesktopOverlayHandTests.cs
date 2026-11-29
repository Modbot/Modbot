using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Views;

namespace Modbot.Companion.App.Tests;

/// <summary>
/// The hand's one rule on the desktop overlay window: with the plain hand the panel and its buttons
/// take clicks, with the slashed hand nothing on the panel does, its title strip's buttons included.
/// The bar under it answers either way.
/// </summary>
/// <remarks>
/// These press the window's own controls. What Windows does with a click on the real window is not
/// checked here.
/// </remarks>
public sealed class DesktopOverlayHandTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheStripsAiButtonAnswersOnlyWithThePlainHand(bool clickThrough)
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Shown(clickThrough);
            var presses = 0;
            window.DictatePressed += () => presses++;

            Press(window, target => target is OverlayTarget.DictateButton);

            Assert.Equal(clickThrough ? 0 : 1, presses);
            window.Close();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheStripsCloseButtonAnswersOnlyWithThePlainHand(bool clickThrough)
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Shown(clickThrough);

            Press(window, target => target is OverlayTarget.ClosePanel);

            Assert.Equal(clickThrough, window.IsVisible);
            window.Close();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheBarsHandAnswersWithEitherHand(bool clickThrough)
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Shown(clickThrough, editMode: true);
            var saved = new List<DesktopOverlaySettings>();
            window.SwitchPressed += saved.Add;

            Press(window, target => target is OverlayTarget.ClickThrough);

            Assert.Equal(!clickThrough, Assert.Single(saved).ClickThrough);
            window.Close();
        });
    }

    private static DesktopOverlayWindow Shown(bool clickThrough, bool editMode = false)
    {
        var window = new DesktopOverlayWindow { EditMode = editMode };
        window.Apply(DesktopOverlaySettings.Default with { ClickThrough = clickThrough });
        window.SetDictate(ButtonScreen.Shown with { Dictate = DictateState.Idle });
        window.Update(new OverlayScreen(
            "Cat Lounge",
            new Cached<InstanceContext>(new InstanceContext("39911", []), Freshness.Fresh, TimeSpan.Zero),
            Freshness.Fresh));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void Press(DesktopOverlayWindow window, Func<OverlayTarget, bool> wanted)
    {
        var at = Assert.Single(OverlayTargets.Find(window), placed => wanted(placed.Target)).Bounds.Center;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
