using Avalonia.Controls;
using Avalonia.LogicalTree;
using Modbot.Companion.Presentation;
using Modbot.Overlay.Interaction;

namespace Modbot.Companion.App.Tests;

/// <summary>
/// A pop-up chat's window on a monitor: headed "Chat", with its lock and hand on a bar in edit mode.
/// </summary>
public sealed class DesktopChatWindowTests
{
    [Fact]
    public void TheChatWindowIsHeadedChat()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = new DesktopChatWindow(null);

            Assert.Single(window.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "Chat");
        });
    }

    [Fact]
    public void EditModeShowsTheChatWindowsLock() => ShownOnlyInEditMode(new OverlayTarget.Lock());

    [Fact]
    public void EditModeShowsTheChatWindowsHand() => ShownOnlyInEditMode(new OverlayTarget.ClickThrough());

    private static void ShownOnlyInEditMode(OverlayTarget target)
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = new DesktopChatWindow(null);
            window.UseSwitches(new ChatSwitches());

            window.EditMode = true;
            Assert.True(Showing(window, target));

            window.EditMode = false;
            Assert.False(Showing(window, target));
        });
    }

    // Whether the control for this target is in the window with nothing above it put away.
    private static bool Showing(Window window, OverlayTarget target)
        => window.GetLogicalDescendants()
            .OfType<Control>()
            .Where(control => control.Tag is OverlayTarget tagged && tagged == target)
            .Any(control => control.GetSelfAndLogicalAncestors()
                .OfType<Control>()
                .TakeWhile(above => above != window)
                .All(above => above.IsVisible));
}
