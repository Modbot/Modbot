using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Modbot.Companion.Clips;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App.Tests;

/// <summary>
/// The settings in the <c>Ctrl+K</c> palette. The list is made by drawing pages that are not open,
/// so each test also goes on to use the real window.
/// </summary>
public sealed class PaletteSettingsTests
{
    private static readonly CompanionAppSnapshot Snapshot = CompanionAppSnapshot.Empty with
    {
        Clips = ClipsStatus.None with { Settings = new ClipSettings(On: true, Minutes: 4) },
        DesktopOverlay = DesktopOverlayStatus.None with
        {
            Settings = DesktopOverlaySettings.Default with { On = true, Opacity = 80 },
        },
        LogFolder = "C:\\VRChat",
    };

    [Fact]
    public void TheListHoldsCardTitlesAndControlLabels()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();

            var index = window.SettingsIndex();

            Assert.Contains(new SettingEntry(Page.Settings, "Clips", null), index);
            Assert.Contains(new SettingEntry(Page.Settings, "Clips", "Minutes"), index);
            Assert.Contains(index, e => e is { Page: Page.SteamVr, Card: "SteamVR", Label: null });

            // The real page still builds after it was drawn out of sight.
            Press(window, "Settings");
            Assert.NotNull(Card(window, "Clips"));
            Assert.NotNull(Card(window, "Restart"));
        });
    }

    [Fact]
    public void ALabelOnTwoCardsIsListedForEach()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();

            var cards = window.SettingsIndex()
                .Where(e => e.Label == "Opacity")
                .Select(e => (e.Page, e.Card))
                .ToList();

            // All three are drawn whether or not an overlay is on or a headset is there.
            Assert.Equal(
                [
                    (Page.Settings, "Desktop overlay"),
                    (Page.SteamVr, "Placement"),
                    (Page.SteamVr, "Notification overlay"),
                ],
                cards);
        });
    }

    [Fact]
    public void ALabelIsListedWithoutItsValue()
    {
        AvaloniaTestHost.Run(() =>
        {
            var index = Open().SettingsIndex();

            // "Width 0.40 m" and the like.
            Assert.Contains(new SettingEntry(Page.SteamVr, "Placement", "Width"), index);
            Assert.Contains(new SettingEntry(Page.SteamVr, "Notification overlay", "Width"), index);

            // "Notification stays 6 s", a label only the refresh writes.
            Assert.Contains(new SettingEntry(Page.Settings, "Notification overlay", "Notification stays"), index);
        });
    }

    [Fact]
    public void RowsThatAreNotFieldsAreListed()
    {
        AvaloniaTestHost.Run(() =>
        {
            var index = Open().SettingsIndex();

            // A label beside its box, with no field around them.
            Assert.Contains(new SettingEntry(Page.Settings, "Listening", "Microphone"), index);

            // A table row: the name in the first column, tick boxes with no words beside it.
            Assert.Contains(new SettingEntry(Page.Settings, "Tell me about", "Joined"), index);
        });
    }

    [Fact]
    public void PickingASettingOpensItsPageAtItsCard()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();

            Pick(window, "minutes");

            var card = Card(window, "Clips");
            Assert.Same(Ui.T.AccentBrush, card.BorderBrush);

            var focused = Assert.IsAssignableFrom<Control>(window.FocusManager?.GetFocusedElement());
            Assert.Contains(card, focused.GetLogicalAncestors());
        });
    }

    [Fact]
    public void AJumpOutlivesThePageBeingBuiltAgain()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();

            Pick(window, "push speed");
            var before = Card(window, "SteamVR");

            // What the headset overlay does about once a second while it draws.
            window.Render(
                Snapshot with { Overlay = OverlayStatus.None with { FramesDrawn = 1 } },
                MainWindowActions.None);
            Dispatcher.UIThread.RunJobs();

            var card = Card(window, "SteamVR");
            Assert.NotSame(before, card);
            Assert.Same(Ui.T.AccentBrush, card.BorderBrush);

            var focused = Assert.IsAssignableFrom<Control>(window.FocusManager?.GetFocusedElement());
            Assert.Contains(card, focused.GetLogicalAncestors());
        });
    }

    /// <summary>Opens the palette, types, and presses Enter.</summary>
    private static void Pick(MainWindow window, string typed)
    {
        Press(window, "Search");
        var box = window.GetLogicalDescendants()
            .OfType<TextBox>()
            .First(b => b.Watermark == "Search pages, actions and settings");

        box.Text = typed;
        Dispatcher.UIThread.RunJobs();
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Dispatcher.UIThread.RunJobs();
    }

    private static MainWindow Open()
    {
        var window = new MainWindow();
        window.Show();
        window.Render(Snapshot, MainWindowActions.None);
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void Press(MainWindow window, string sidebarLabel)
    {
        var row = window.GetLogicalDescendants()
            .OfType<Button>()
            .First(button => button.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == sidebarLabel));

        row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static Border Card(MainWindow window, string title) => window.GetLogicalDescendants()
        .OfType<Border>()
        .First(b => b.Tag is CardMark mark && mark.Title == title);
}
