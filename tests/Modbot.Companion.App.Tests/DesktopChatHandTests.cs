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
/// The hand's one rule on a desktop chat window: with the plain hand the chat and its buttons take
/// clicks, with the slashed hand nothing on it does, its X and microphone included. The bar under it
/// answers either way.
/// </summary>
/// <remarks>
/// These press the window's own controls. What Windows does with a click on the real window is not
/// checked here.
/// </remarks>
public sealed class DesktopChatHandTests
{
    private static readonly ChatMicScreen Mic = new(DictateState.Idle);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheXAnswersOnlyWithThePlainHand(bool clickThrough)
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Shown(clickThrough);
            var presses = 0;
            window.CloseTapped += () => presses++;

            // The X is the one button with a drawing in it and no words.
            Press(window, Assert.Single(
                window.GetLogicalDescendants().OfType<Button>(),
                button => button.Content is Viewbox));

            Assert.Equal(clickThrough ? 0 : 1, presses);
            window.Dismiss();
            window.Close();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheTitleStripDragsTheWindowOnlyWithThePlainHand(bool clickThrough)
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Shown(clickThrough);

            // The left end of the strip, level with the X: nothing there but the handle.
            var x = Assert.Single(
                window.GetLogicalDescendants().OfType<Button>(),
                button => button.Content is Viewbox);
            var level = x.TranslatePoint(new Point(0, x.Bounds.Height / 2), window);
            Assert.NotNull(level);
            var at = new Point(20, level.Value.Y);

            // Windows' own drag cannot be made up. A window off every screen shows that one was
            // started, as every drag ends by putting the window back on a screen.
            var away = new PixelPoint(-20000, -20000);
            window.Position = away;

            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(clickThrough, window.Position == away);
            window.Dismiss();
            window.Close();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheMicrophoneAnswersOnlyWithThePlainHand(bool clickThrough)
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Shown(clickThrough);
            var presses = 0;
            window.MicTapped += () => presses++;

            Press(window, Assert.Single(
                window.GetLogicalDescendants().OfType<TextBlock>(),
                text => text.Text == Mic.Label));

            Assert.Equal(clickThrough ? 0 : 1, presses);
            window.Dismiss();
            window.Close();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SendAnswersOnlyWithThePlainHand(bool clickThrough)
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Shown(clickThrough);
            var sent = new List<string>();
            window.TextSent += sent.Add;
            Assert.Single(window.GetLogicalDescendants().OfType<TextBox>()).Text = "hello";

            Press(window, Assert.Single(
                window.GetLogicalDescendants().OfType<Button>(),
                button => button.Content is TextBlock { Text: "Send" }));

            string[] expected = clickThrough ? [] : ["hello"];
            Assert.Equal(expected, sent);
            window.Dismiss();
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
            var saved = new List<ChatSwitches>();
            window.SwitchPressed += saved.Add;

            var at = Assert.Single(
                OverlayTargets.Find(window),
                placed => placed.Target is OverlayTarget.ClickThrough).Bounds.Center;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(!clickThrough, Assert.Single(saved).ClickThrough);
            window.Dismiss();
            window.Close();
        });
    }

    private static DesktopChatWindow Shown(bool clickThrough, bool editMode = false)
    {
        var window = new DesktopChatWindow(null) { EditMode = editMode };
        window.UseSwitches(new ChatSwitches(ClickThrough: clickThrough));
        window.Show(new ChatScreen([], Mic));
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void Press(DesktopChatWindow window, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
        Assert.NotNull(at);
        window.MouseDown(at.Value, MouseButton.Left);
        window.MouseUp(at.Value, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}
