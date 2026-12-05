using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
            Settings = DesktopOverlaySettings.Default with { On = true },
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
            Assert.Contains(index, e => e is { Page: Page.Overlay, Card: "Headset", Label: null });

            // The real page still builds after it was drawn out of sight.
            Press(window, "Settings");
            Assert.NotNull(Card(window, "Clips"));
            Assert.NotNull(Card(window, "General"));
        });
    }

    [Fact]
    public void EveryOverlaySettingIsListedOnTheOverlayPage()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();

            var index = window.SettingsIndex();

            var cards = new Dictionary<string, string[]>
            {
                ["Shared"] =
                [
                    "Edit mode", "Colours", "Show Modbot button", "Opacity",
                ],
                ["Headset"] =
                [
                    "Headset overlay on", "Button", "Button place", "Shortcut", "Direction", "Hold time",
                    "Push speed", "Grip sensitivity", "Fixed to", "Width", "Curve",
                ],
                ["Desktop"] = ["Desktop overlay on", "Shortcut"],
            };

            foreach (var (card, labels) in cards)
            {
                Assert.Contains(new SettingEntry(Page.Overlay, card, null), index);

                foreach (var label in labels)
                    Assert.Contains(new SettingEntry(Page.Overlay, card, label), index);
            }

            // While the headset overlay is on the SteamVR page has only the two panels' status, and
            // Settings has none of the overlay.
            Assert.Contains(new SettingEntry(Page.SteamVr, "Panel", null), index);
            Assert.Contains(new SettingEntry(Page.SteamVr, "Pop-ups", null), index);
            Assert.DoesNotContain(index, e => e.Page == Page.SteamVr && e.Label is not null);
            Assert.DoesNotContain(index, e => e.Page == Page.Settings && cards.ContainsKey(e.Card));
        });
    }

    [Fact]
    public void TheSteamVrPagesSwitchIsListedWhileTheHeadsetOverlayIsOff()
    {
        AvaloniaTestHost.Run(() =>
        {
            var index = Open(Snapshot with { Overlay = OverlayStatus.Off }).SettingsIndex();

            Assert.Contains(new SettingEntry(Page.SteamVr, "Panel", "Headset overlay on"), index);
        });
    }

    [Fact]
    public void EveryPopUpSettingIsListedOnTheSettingsPage()
    {
        AvaloniaTestHost.Run(() =>
        {
            var index = Open().SettingsIndex();

            Assert.Contains(new SettingEntry(Page.Settings, "Pop-ups", null), index);

            foreach (var label in new[]
                     {
                         "Pop-up stays", "Where pop-ups appear", "Headset pop-ups on",
                         "Across", "Down", "Distance", "Width", "Desktop pop-ups on",
                     })
            {
                Assert.Contains(new SettingEntry(Page.Settings, "Pop-ups", label), index);
            }

            Assert.DoesNotContain(index, e => e.Page == Page.Overlay && e.Card == "Pop-ups");
        });
    }

    [Fact]
    public void TheClipsAndListeningSwitchesAreListedByTheirCards()
    {
        AvaloniaTestHost.Run(() =>
        {
            var index = Open().SettingsIndex();

            Assert.Contains(new SettingEntry(Page.Settings, "Clips", "Clips on"), index);
            Assert.Contains(new SettingEntry(Page.Settings, "Listening", "Listening on"), index);
        });
    }

    [Fact]
    public void TheClipsFolderIsListedOnTheClipsCard()
    {
        AvaloniaTestHost.Run(() =>
        {
            Assert.Contains(new SettingEntry(Page.Settings, "Clips", "Folder"), Open().SettingsIndex());
        });
    }

    [Fact]
    public void TheLogFolderIsListedOnTheVRChatLogPage()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();

            Assert.Contains(new SettingEntry(Page.Log, "VRChat's log", "Folder"), window.SettingsIndex());

            Pick(window, "VRChat's log");

            Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement());
            Assert.NotNull(Card(window, "VRChat's log"));
        });
    }

    [Fact]
    public void TheLogFolderIsFoundByItsPageAndItsName()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();

            // "log" is only in where the setting is, "folder" is its name.
            Pick(window, "log folder");

            Assert.IsType<TextBox>(window.FocusManager?.GetFocusedElement());
            Assert.NotNull(Card(window, "VRChat's log"));
        });
    }

    [Fact]
    public void ALabelOnTwoCardsIsListedForEach()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();

            var index = window.SettingsIndex();

            var cards = index
                .Where(e => e.Label == "Width")
                .Select(e => (e.Page, e.Card))
                .ToList();

            // Both are drawn whether or not an overlay is on or a headset is there.
            Assert.Equal(
                [
                    (Page.Settings, "Pop-ups"),
                    (Page.Overlay, "Headset"),
                ],
                cards);

            // What the headset and the desktop share is on one card, and listed once.
            Assert.Equal(
                new SettingEntry(Page.Overlay, "Shared", "Opacity"),
                Assert.Single(index, e => e.Label == "Opacity"));
        });
    }

    [Fact]
    public void ASliderIsListedByItsLabel()
    {
        AvaloniaTestHost.Run(() =>
        {
            var index = Open().SettingsIndex();

            // The number beside a slider is no part of its name.
            Assert.Contains(new SettingEntry(Page.Overlay, "Headset", "Push speed"), index);
            Assert.Contains(new SettingEntry(Page.Overlay, "Headset", "Grip sensitivity"), index);
            Assert.Contains(new SettingEntry(Page.Overlay, "Headset", "Curve"), index);
            Assert.Contains(new SettingEntry(Page.Settings, "Pop-ups", "Across"), index);
            Assert.Contains(new SettingEntry(Page.Settings, "Voice", "Volume"), index);
            Assert.Contains(new SettingEntry(Page.Settings, "Pop-ups", "Pop-up stays"), index);
        });
    }

    [Fact]
    public void RowsThatAreNotFieldsAreListed()
    {
        AvaloniaTestHost.Run(() =>
        {
            var index = Open().SettingsIndex();

            // A box of choices under its label.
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
            // Short enough that the page has to scroll to reach the Clips card.
            var window = Open(height: 700);

            Pick(window, "minutes");
            window.UpdateLayout();

            var card = Card(window, "Clips");
            Assert.Same(Ui.T.AccentBrush, card.BorderBrush);

            var field = card.GetLogicalDescendants()
                .OfType<Control>()
                .Select(c => c.Tag)
                .OfType<FieldMark>()
                .Single(f => f.Label.Text == "Minutes");
            var minutes = Assert.Single(field.Input.GetLogicalDescendants().OfType<Slider>());
            Assert.Same(minutes, window.FocusManager?.GetFocusedElement());

            var page = minutes.GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.True(page.Offset.Y > 0);

            var corner = Assert.NotNull(minutes.TranslatePoint(default, page));
            Assert.True(new Rect(page.Bounds.Size).Contains(new Rect(corner, minutes.Bounds.Size)));
        });
    }

    [Fact]
    public void ARowOfChoicesIsPickedAtTheCurrentChoice()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();

            // Five seconds unless changed, which is not the first of the choices.
            Pick(window, "hold time");

            var focused = Assert.IsType<Button>(window.FocusManager?.GetFocusedElement());
            Assert.Equal("5 s", Assert.IsType<TextBlock>(focused.Content).Text);
        });
    }

    [Fact]
    public void PlacementIsListedOnTheHeadsetCardAndPickedAtItsFirstControl()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();

            Assert.Contains(new SettingEntry(Page.Overlay, "Headset", "Placement"), window.SettingsIndex());

            Pick(window, "placement");

            var card = Card(window, "Headset");
            Assert.Same(Ui.T.AccentBrush, card.BorderBrush);

            var anchors = card.GetLogicalDescendants()
                .OfType<Control>()
                .Select(c => c.Tag)
                .OfType<FieldMark>()
                .Single(f => f.Label.Text == "Fixed to")
                .Input;

            var focused = Assert.IsType<Button>(window.FocusManager?.GetFocusedElement());
            Assert.Same(anchors, focused.Parent);
        });
    }

    [Fact]
    public void TheSharedCardIsListedOnceWhileTheOverlayPageIsOpen()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();
            Press(window, "Overlay");

            Assert.Equal(
                new SettingEntry(Page.Overlay, "Shared", "Opacity"),
                Assert.Single(window.SettingsIndex(), e => e.Label == "Opacity"));
        });
    }

    [Fact]
    public void ASettingThatIsTurnedOffLeavesFocusOnItsCard()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open(Snapshot with { DesktopOverlay = DesktopOverlayStatus.None });

            // The Dictate shortcut is off while the desktop overlay is, so focus lands on what is
            // on in its card: the switch that turns the desktop overlay on.
            Pick(window, "dictate shortcut");

            var focused = Assert.IsAssignableFrom<Control>(window.FocusManager?.GetFocusedElement());
            Assert.Equal(new SwitchMark("Desktop overlay"), Assert.IsType<CheckBox>(focused).Tag);
        });
    }

    [Fact]
    public void AJumpOutlivesThePageBeingBuiltAgain()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();

            Pick(window, "push speed");
            var before = Card(window, "Headset");

            // What taking hold of the panel in the headset does.
            window.Render(
                Snapshot with { Overlay = OverlayStatus.None with { Holding = "Left hand" } },
                MainWindowActions.None);
            Dispatcher.UIThread.RunJobs();

            var card = Card(window, "Headset");
            Assert.NotSame(before, card);
            Assert.Same(Ui.T.AccentBrush, card.BorderBrush);

            var focused = Assert.IsAssignableFrom<Control>(window.FocusManager?.GetFocusedElement());
            Assert.Contains(card, focused.GetLogicalAncestors());
        });
    }

    [Fact]
    public void PickingRestartPutsFocusOnItsButton()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = Open();
            Press(window, "VRChat log");

            Pick(window, "restart");

            // Not pressed: the button still reads what it did before.
            var focused = Assert.IsType<Button>(window.FocusManager?.GetFocusedElement());
            Assert.Equal("Restart", Assert.IsType<TextBlock>(focused.Content).Text);
        });
    }

    [Fact]
    public void LookingForSteamVrIsOnlyOfferedWhileThePanelIsNotAttached()
    {
        AvaloniaTestHost.Run(() =>
        {
            var looks = 0;
            var actions = MainWindowActions.None with { AttachSteamVr = () => looks++ };
            var window = Open();
            window.Render(Snapshot, actions);
            Press(window, "SteamVR");

            Pick(window, "Look for SteamVR now");
            Assert.Equal(1, looks);

            window.Render(
                Snapshot with { Overlay = OverlayStatus.None with { Attached = true, State = "attached" } },
                actions);
            Dispatcher.UIThread.RunJobs();

            Pick(window, "Look for SteamVR now");
            Assert.Equal(1, looks);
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

    private static MainWindow Open(CompanionAppSnapshot? snapshot = null, double? height = null)
    {
        var window = new MainWindow();
        if (height is { } tall)
        {
            window.Width = 1100;
            window.Height = tall;
        }

        window.Show();
        window.Render(snapshot ?? Snapshot, MainWindowActions.None);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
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
