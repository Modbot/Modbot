using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Modbot.Companion.Clips;
using Modbot.Companion.Ingest;
using Modbot.Companion.Listening;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;
using SelfTestOutcome = Modbot.Overlay.SelfTestOutcome;
using SelfTestProgress = Modbot.Overlay.SelfTestProgress;
using SelfTestReport = Modbot.Overlay.SelfTestReport;
using SelfTestRow = Modbot.Overlay.SelfTestRow;
using SelfTestRowOutcome = Modbot.Overlay.SelfTestRowOutcome;

namespace Modbot.Companion.App.Tests;

/// <summary>
/// Opening the Settings and Alerts pages for the first time after the companion starts: every card
/// is built, and nothing is written to the settings file that nobody changed.
/// </summary>
/// <remarks>
/// <para>Seen on 2026.9.3-preview.1 (2026-09-25 and 09-26). The first time a slider is shown,
/// Avalonia pulls its value up to its minimum. The window heard that as a person moving it, wrote
/// the minimum into the settings — the desktop overlay's opacity, how long a notification stays,
/// and the Clips card as a whole, switch off included — and each write drew the page again from
/// inside the build that was still putting the page together. The build underneath then found the
/// log folder box already in the other build's card and stopped after Listening.</para>
/// <para>Every write goes back into the window the way the client does it, drawn at once, so a
/// write made during a build meets the window in the same state it met it in the real client.</para>
/// </remarks>
public sealed class SettingsPageTests
{
    /// <summary>The Alerts page's cards, in the order they are drawn.</summary>
    private static readonly string[] AlertCardTitles = ["Tell me about", "Pop-ups", "Sound", "Buzz", "Voice"];

    private static readonly string[] SettingsCards =
    [
        "General",
        "Where you stand",
        "Clips",
        "Listening",
        "Talk in Discord or VRChat",
    ];

    /// <summary>The Overlay page's cards, in the order they are drawn.</summary>
    private static readonly string[] OverlayCardTitles = ["Shared", "Headset", "Desktop"];

    /// <summary>A window with saved settings no slider's minimum matches, and a record of every write.</summary>
    private sealed class Harness
    {
        public MainWindow Window { get; } = new();

        public List<string> Writes { get; } = [];

        /// <summary>Every log folder handed on, null for the usual one.</summary>
        public List<string?> Folders { get; } = [];

        /// <summary>Every time the application was told the Dictate shortcut started or stopped waiting.</summary>
        public List<bool> DictateRecording { get; } = [];

        public CompanionAppSnapshot Snapshot { get; private set; } = CompanionAppSnapshot.Empty with
        {
            Clips = ClipsStatus.None with { Settings = new ClipSettings(On: true, Minutes: 4) },
            DesktopOverlay = DesktopOverlayStatus.None with
            {
                Settings = DesktopOverlaySettings.Default with { On = true },
            },
            SharedOverlay = SharedOverlaySettings.Default with { PopUpSeconds = 9, Opacity = 80 },
            Listening = ListeningStatus.None with { Settings = new ListeningSettings(On: true) },
            LogFolder = "C:\\VRChat",
        };

        public MainWindowActions Actions { get; set; }

        public Harness()
        {
            Actions = MainWindowActions.None with
            {
                SetClips = s => Wrote("clips", n => n with { Clips = n.ClipsOrNone with { Settings = s } }),
                SetDesktopOverlay = s => Wrote("desktop overlay", n => n with { DesktopOverlay = n.DesktopOverlayOrNone with { Settings = s } }),
                SetDesktopNotifyOverlay = s => Wrote("notification overlay", n => n with { DesktopNotifyOverlay = s }),
                SetListening = s => Wrote("listening", n => n with { Listening = n.ListeningOrNone with { Settings = s } }),
                SetNotifications = s => Wrote("notifications", n => n with { Notifications = s }),
                SetNotificationFilters = s => Wrote("notification filters", n => n with { NotificationFilters = s }),
                SetVoice = s => Wrote("voice", n => n with { Voice = n.VoiceOrNone with { Settings = s } }),
                SetStartWithWindows = _ => Wrote("start with Windows", n => n),
                SetLogFolder = folder =>
                {
                    Folders.Add(folder);
                    Wrote("log folder", n => n with { LogFolderConfigured = folder, LogFolder = folder ?? "C:\\VRChat" });
                },
                SetOverlayOn = _ => Wrote("overlay on", n => n),
                SetNotifyOverlay = _ => Wrote("notify overlay", n => n),
                PlaceOverlay = _ => Wrote("overlay placement", n => n),
                SetSharedOverlay = s => Wrote("shared overlay", n => n with { SharedOverlay = s }),
                ChoosePopUpSpot = s => Wrote("pop-up spot", n => n with { SharedOverlay = n.SharedOverlay with { PopUpSpot = s } }),
                SetOverlayEditMode = on => Wrote("edit mode", n => n with { OverlayEditMode = on }),
                SetOverlayButtonOn = on => Wrote("Modbot button", n => n with { OverlayButtonOn = on }),
                SetVRChatColours = on => Wrote("colours", n => n with { VRChatColours = on }),
                SetDebugPage = on => Wrote("debug page", n => n with { DebugPage = on }),
                SetRejoinAutomatically = on => Wrote("rejoin", n => n with { RejoinAutomatically = on }),
                RejoinAsync = () =>
                {
                    Writes.Add("rejoin now");
                    return Task.FromResult(true);
                },
                SetDictateRecording = DictateRecording.Add,
            };
        }

        /// <summary>What the client does with a write: keep it, and draw the window again at once.</summary>
        private void Wrote(string what, Func<CompanionAppSnapshot, CompanionAppSnapshot> change)
        {
            Writes.Add(what);
            Snapshot = change(Snapshot);
            Window.Render(Snapshot, Actions);
        }

        /// <summary>Shows the window on the Servers page, as the client opens it.</summary>
        public void Open()
        {
            Window.Show();
            Window.Render(Snapshot, Actions);
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>
        /// Opens the Alerts or Overlay page on a snapshot that already has both panels'
        /// status, as the client's does, so that a later change is compared with one the page was
        /// drawn from.
        /// </summary>
        public void OpenWithPanels(string page)
        {
            Snapshot = Snapshot with
            {
                Overlay = OverlayStatus.None with { Placement = OverlayPlacement.MainPanelDefault },
                NotifyOverlay = NotifyOverlayStatus.None with { Settings = NotifyOverlaySettings.Default },
            };

            Open();
            Press(page);
        }

        /// <summary>Presses a sidebar row, the way a person gets to a page.</summary>
        public void Press(string sidebarLabel)
        {
            var row = Window.GetLogicalDescendants()
                .OfType<Button>()
                .First(button => button.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == sidebarLabel));

            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>A sidebar row, shown or not.</summary>
        public Button SidebarRow(string label)
            => Window.GetLogicalDescendants()
                .OfType<Button>()
                .First(button => button.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == label));

        /// <summary>The section rows listed under a page's sidebar row: those before the next page's.</summary>
        public IReadOnlyList<Button> SectionRows(string page, string next)
        {
            var row = SidebarRow(page);
            var nav = Assert.IsAssignableFrom<Panel>(row.Parent);
            var from = nav.Children.IndexOf(row) + 1;
            var to = nav.Children.IndexOf(SidebarRow(next));

            return [.. nav.Children.Skip(from).Take(to - from).OfType<Button>()];
        }

        /// <summary>A timer tick: the same snapshot drawn again.</summary>
        public void Tick()
        {
            Window.Render(Snapshot, Actions);
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>A change made somewhere else: the headset's dashboard, a shortcut or the tray.</summary>
        public void ChangeElsewhere(Func<CompanionAppSnapshot, CompanionAppSnapshot> change)
        {
            Snapshot = change(Snapshot);
            Tick();
        }

        /// <summary>The card named <paramref name="title"/> on the open page, whether or not it draws the name.</summary>
        public Border Card(string title)
            => Window.GetLogicalDescendants()
                .OfType<Border>()
                .First(border => border.Tag is CardMark mark && mark.Title == title);

        /// <summary>The titles of the open page's cards, in the order they are drawn.</summary>
        public IReadOnlyList<string> CardTitles()
            => [.. Window.GetLogicalDescendants().OfType<Border>().Select(b => b.Tag).OfType<CardMark>().Select(mark => mark.Title)];

        public IReadOnlyList<string> Headings()
            => [.. Window.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "")];
    }

    [Theory]
    [InlineData("Settings")]
    [InlineData("Alerts")]
    [InlineData("Overlay")]
    public void EverySliderStandsBetweenAMinusAndAPlus(string page)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press(page);

            var sliders = Sliders(harness);

            Assert.NotEmpty(sliders);
            foreach (var slider in sliders)
            {
                var row = Assert.IsType<StackPanel>(slider.Parent);
                Assert.Equal(
                    ["−", "+"],
                    row.Children.OfType<Button>().Select(b => ((TextBlock)b.Content!).Text!));
                Assert.All(row.Children.OfType<Button>(), b => Assert.Equal(slider.IsEnabled, b.IsEnabled));
            }
        });
    }

    [Fact]
    public void BothPopUpSwitchesAreOnThePopUpsCard()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenWithPanels("Alerts");

            var card = harness.Card("Pop-ups");
            var headset = SwitchNamed(card, "Headset pop-ups");
            var desktop = SwitchNamed(card, "Desktop pop-ups");

            Assert.Equal("Headset", Assert.IsType<TextBlock>(headset.Content).Text);
            Assert.Equal("Desktop", Assert.IsType<TextBlock>(desktop.Content).Text);

            headset.IsChecked = headset.IsChecked != true;
            desktop.IsChecked = desktop.IsChecked != true;

            Assert.Equal(["notify overlay", "notification overlay"], harness.Writes);
        });
    }

    [Fact]
    public void EveryOverlayCardIsOnTheOverlayPageAndNowhereElse()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenWithPanels("Overlay");

            Assert.Equal(OverlayCardTitles, harness.CardTitles());

            harness.Press("Settings");
            Assert.Equal(SettingsCards, harness.CardTitles());

            harness.Press("Alerts");
            Assert.Equal(AlertCardTitles, harness.CardTitles());
        });
    }

    [Fact]
    public void OpeningSettingsTheFirstTimeWritesNothing()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();

            harness.Press("Settings");
            harness.Tick();

            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void OpeningSettingsTheFirstTimeBuildsEveryCard()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();

            harness.Press("Settings");

            Assert.Equal(SettingsCards, harness.CardTitles());
        });
    }

    [Fact]
    public void OpeningAlertsTheFirstTimeBuildsEveryCardAndShowsWhatIsSaved()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();

            harness.Press("Alerts");
            harness.Tick();

            Assert.Equal(AlertCardTitles, harness.CardTitles());
            Assert.Equal(9, PopUpStays(harness).Value);
            Assert.Empty(harness.Writes);
        });
    }

    [Theory]
    [InlineData("Alerts", "Overlay", new[] { "Tell me about", "Pop-ups", "Sound", "Buzz", "Voice" })]
    [InlineData("Overlay", "Settings", new[] { "Shared", "Headset", "Desktop" })]
    [InlineData("Settings", "Check my setup", new[] { "General", "Clips", "Microphone" })]
    public void TheOpenPagesSectionsAreListedUnderItsSidebarRow(string page, string next, string[] sections)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            Assert.Empty(harness.SectionRows(page, next));

            harness.Press(page);
            harness.Tick();
            Assert.Equal(sections, harness.SectionRows(page, next).Select(Caption));

            harness.Press("Servers");
            Assert.Empty(harness.SectionRows(page, next));
            Assert.Empty(harness.Writes);
        });
    }

    [Theory]
    [InlineData("Alerts", "Overlay", "Voice", "Voice")]
    [InlineData("Settings", "Check my setup", "Microphone", "Listening")]
    public void PressingASectionRowScrollsToItAndHighlightsItsCard(string page, string next, string section, string title)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            // Short enough that the page has to scroll to reach the section.
            harness.Window.Width = 1100;
            harness.Window.Height = 600;
            harness.Open();
            harness.Press(page);
            harness.Window.UpdateLayout();
            var scroller = harness.Card(title).GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.Equal(0, scroller.Offset.Y);

            var row = Assert.Single(harness.SectionRows(page, next), button => Caption(button) == section);
            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            harness.Window.UpdateLayout();

            Assert.True(scroller.Offset.Y > 0);
            Assert.Same(Ui.T.AccentBrush, harness.Card(title).BorderBrush);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void TheOverlayPagesPopUpsButtonOpensThePopUpsCardOnAlerts()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Overlay");

            var button = Assert.Single(
                harness.Window.GetLogicalDescendants().OfType<Button>(),
                b => (b.Content as TextBlock)?.Text == "Pop-ups");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(AlertCardTitles, harness.CardTitles());
            Assert.Same(Ui.T.AccentBrush, harness.Card("Pop-ups").BorderBrush);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void TheGeneralCardDoesNotSayItsSectionsNameAgain()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();

            harness.Press("Settings");

            Assert.DoesNotContain(
                harness.Card("General").GetLogicalDescendants().OfType<TextBlock>(),
                text => text.Text == "General");
        });
    }

    [Fact]
    public void TheClipsCardsHeaderSaysClipsOnTheLeft()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();

            harness.Press("Settings");

            var body = Assert.IsType<StackPanel>(harness.Card("Clips").Child);
            var header = Assert.IsType<DockPanel>(Assert.IsType<Border>(body.Children[0]).Child);
            var title = Assert.IsType<TextBlock>(header.Children[0]);
            Assert.Equal("Clips", title.Text);
            Assert.Equal(Dock.Left, DockPanel.GetDock(title));
            Assert.Equal(Dock.Right, DockPanel.GetDock(header.Children[1]));
        });
    }

    [Fact]
    public void TheVRChatLogPageHoldsTheFolderBoxAndKeepsItWhileTheLogIsRead()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("VRChat log");

            var box = Assert.Single(harness.Card("VRChat's log").GetLogicalDescendants().OfType<TextBox>());

            harness.ChangeElsewhere(n => n with { LinesRead = n.LinesRead + 100, LogDetail = "Reading." });

            Assert.Same(box, Assert.Single(harness.Card("VRChat's log").GetLogicalDescendants().OfType<TextBox>()));
            Assert.Contains(
                harness.Card("VRChat's log").GetLogicalDescendants().OfType<TextBlock>(),
                line => line.Text == "Reading.");
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void TheUsualFolderIsGreyTextInAnEmptyBoxWithNoSaveButtonOrWatchingLine()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("VRChat log");

            var box = FolderBox(harness);
            var card = harness.Card("VRChat's log");

            Assert.True(string.IsNullOrEmpty(box.Text));
            Assert.Equal("C:\\VRChat", box.Watermark);
            // A button's caption is a text block too, so this covers the Save button.
            Assert.DoesNotContain(
                card.GetLogicalDescendants().OfType<TextBlock>(),
                t => t.Text == "Save" || (t.Text ?? "").StartsWith("Watching ", StringComparison.Ordinal));

            harness.ChangeElsewhere(n => n with { LogFolderConfigured = "D:\\Logs", LogFolder = "D:\\Logs" });

            Assert.Equal("D:\\Logs", box.Text);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void EnterSavesTheTypedFolderOnce()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("VRChat log");

            var box = FolderBox(harness);
            box.Focus();
            box.Text = "  D:\\Logs  ";
            PressEnter(box);
            LeaveFolderBox(harness);

            Assert.Equal(["D:\\Logs"], harness.Folders);
        });
    }

    [Fact]
    public void LeavingTheFolderBoxSavesWhatWasTyped()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("VRChat log");

            var box = FolderBox(harness);
            box.Focus();
            box.Text = "D:\\Logs";
            LeaveFolderBox(harness);

            Assert.Equal(["D:\\Logs"], harness.Folders);
        });
    }

    [Fact]
    public void LeavingTheFolderBoxUnchangedSavesNothing()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("VRChat log");

            FolderBox(harness).Focus();
            LeaveFolderBox(harness);

            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void ABlankFolderBoxMeansTheUsualFolder()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("VRChat log");
            harness.ChangeElsewhere(n => n with { LogFolderConfigured = "D:\\Logs", LogFolder = "D:\\Logs" });

            var box = FolderBox(harness);
            box.Focus();
            box.Text = "   ";
            LeaveFolderBox(harness);

            Assert.Equal([null], harness.Folders);
        });
    }

    [Fact]
    public void APageRebuiltOrReadAgainWhileTypingKeepsTheTextAndSavesNothing()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("VRChat log");

            var box = FolderBox(harness);
            box.Focus();
            box.Text = "D:\\Lo";

            harness.ChangeElsewhere(n => n with { LogFolder = "E:\\Elsewhere", LinesRead = n.LinesRead + 100 });

            var card = harness.Card("VRChat's log");
            harness.ChangeElsewhere(n => n with { UpdateFound = "9999.1.0" });

            Assert.NotSame(card, harness.Card("VRChat's log"));
            Assert.Same(box, FolderBox(harness));
            Assert.Equal("D:\\Lo", box.Text);
            Assert.True(box.IsFocused);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void UseTheUsualFolderEndsOnTheUsualFolder()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("VRChat log");

            var box = FolderBox(harness);
            box.Focus();
            box.Text = "D:\\Logs";

            // A mouse press takes focus from the box before it clicks.
            UsualFolderButton(harness).Focus();
            Dispatcher.UIThread.RunJobs();
            UsualFolderButton(harness).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            LeaveFolderBox(harness);

            Assert.Equal([null], harness.Folders);
            Assert.True(string.IsNullOrEmpty(box.Text));
            Assert.Equal("C:\\VRChat", box.Watermark);
        });
    }

    [Theory]
    [InlineData("VRChat log")]
    [InlineData("Settings")]
    public void CancellingTheFolderPickerSavesNothingAndKeepsTheTypedText(string page)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press(page);
            var field = Field(harness, page);
            field.Picker = _ => Task.FromResult<string?>(null);

            field.Box.Focus();
            field.Box.Text = "D:\\Typed";
            PressFolderButton(field);

            Assert.Empty(harness.Writes);
            Assert.Equal("D:\\Typed", field.Box.Text);

            // Leaving from the button is leaving the field.
            LeaveFolderBox(harness);

            Assert.Single(harness.Writes);
            Assert.Equal("D:\\Typed", Saved(harness, page));
        });
    }

    [Theory]
    [InlineData("VRChat log")]
    [InlineData("Settings")]
    public void PickingAFolderSavesItOnce(string page)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press(page);
            var field = Field(harness, page);
            field.Picker = _ => Task.FromResult<string?>("E:\\Picked");

            field.Box.Focus();
            field.Box.Text = "D:\\Typed";
            PressFolderButton(field);
            LeaveFolderBox(harness);

            Assert.Single(harness.Writes);
            Assert.Equal("E:\\Picked", Saved(harness, page));
        });
    }

    [Theory]
    [InlineData("VRChat log")]
    [InlineData("Settings")]
    public void UsingTheUsualFolderAfterTypingSavesOnce(string page)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press(page);
            var field = Field(harness, page);

            field.Box.Focus();
            field.Box.Text = "D:\\Typed";
            field.Usual.Focus();
            Dispatcher.UIThread.RunJobs();
            field.Usual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            LeaveFolderBox(harness);

            Assert.Single(harness.Writes);
            Assert.Null(Saved(harness, page));
        });
    }

    [Theory]
    [InlineData("VRChat log")]
    [InlineData("Settings")]
    public void APageRebuiltWhileOnTheFolderButtonKeepsFocusAndTheTypedText(string page)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press(page);
            var field = Field(harness, page);

            field.Box.Focus();
            field.Box.Text = "D:\\Ty";
            field.Choose.Focus();
            harness.ChangeElsewhere(n => n with { UpdateFound = "9999.1.0" });

            Assert.True(field.Choose.IsFocused);
            Assert.Equal("D:\\Ty", field.Box.Text);
            Assert.Empty(harness.Writes);
        });
    }

    [Theory]
    [InlineData("VRChat log", "VRChat's log")]
    [InlineData("Settings", "Clips")]
    public void BothFolderFieldsHaveAFolderButtonAndNoFolderLabelOrSaveButton(string page, string title)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press(page);

            var card = harness.Card(title);

            Assert.Single(
                card.GetLogicalDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "Choose folder");
            Assert.DoesNotContain(
                card.GetLogicalDescendants().OfType<TextBlock>(),
                text => text.Text is "Folder" or "Save");
        });
    }

    [Theory]
    [InlineData("VRChat log")]
    [InlineData("Settings")]
    public void TheFolderButtonComesBeforeTheFolderBox(string page)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press(page);
            var field = Field(harness, page);

            var row = Assert.IsType<Grid>(field.Box.Parent);

            Assert.Equal(new Control[] { field.Choose, field.Box }, row.Children);
            Assert.True(Grid.GetColumn(field.Choose) < Grid.GetColumn(field.Box));
        });
    }

    [Fact]
    public void EnterThenLeavingTheClipsFolderBoxSavesTheTypedFolderOnce()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Settings");

            var box = ClipsFolderBox(harness);
            box.Focus();
            box.Text = "D:\\Clips";
            PressEnter(box);
            LeaveFolderBox(harness);

            Assert.Equal(["clips"], harness.Writes);
            Assert.Equal("D:\\Clips", harness.Snapshot.ClipsOrNone.Settings.Folder);
        });
    }

    [Fact]
    public void LeavingTheClipsFolderBoxUnchangedSavesNothing()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Settings");

            ClipsFolderBox(harness).Focus();
            LeaveFolderBox(harness);

            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void ASettingsPageRebuiltWhileTypingTheClipsFolderKeepsTheTextAndSavesNothing()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Settings");

            var box = ClipsFolderBox(harness);
            box.Focus();
            box.Text = "D:\\Cl";

            var card = harness.Card("Clips");
            harness.ChangeElsewhere(n => n with { UpdateFound = "9999.1.0" });

            Assert.NotSame(card, harness.Card("Clips"));
            Assert.Same(box, ClipsFolderBox(harness));
            Assert.Equal("D:\\Cl", box.Text);
            Assert.True(box.IsFocused);
            Assert.Empty(harness.Writes);
        });
    }

    [Theory]
    [InlineData("VRChat log", false)]
    [InlineData("VRChat log", true)]
    [InlineData("Settings", false)]
    [InlineData("Settings", true)]
    public void APageChordFromAFolderButtonSavesTheTypedFolderOnce(string page, bool usual)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press(page);
            TypeThenTabTo(harness, page, usual);

            Chord(harness, PhysicalKey.S);

            Assert.Contains("Pair with a server", harness.CardTitles());
            Assert.Single(harness.Writes);
            Assert.Equal("D:\\Typed", Saved(harness, page));
        });
    }

    [Theory]
    [InlineData("VRChat log")]
    [InlineData("Settings")]
    public void ClosingTheWindowFromAFolderButtonSavesTheTypedFolderOnce(string page)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press(page);
            TypeThenTabTo(harness, page, usual: false);

            harness.Window.Close();
            Dispatcher.UIThread.RunJobs();

            Assert.False(harness.Window.IsVisible);
            Assert.Single(harness.Writes);
            Assert.Equal("D:\\Typed", Saved(harness, page));
        });
    }

    [Theory]
    [InlineData("VRChat log", PhysicalKey.L)]
    [InlineData("Settings", PhysicalKey.T)]
    public void ARebuildOfThePageWithAFolderButtonFocusedSavesNothingAndKeepsItsRing(string page, PhysicalKey own)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press(page);
            TypeThenTabTo(harness, page, usual: false);
            var button = Field(harness, page).Choose;

            harness.ChangeElsewhere(n => n with { UpdateFound = "9999.1.0" });
            Chord(harness, own);

            Assert.True(button.IsFocused);
            Assert.Contains(":focus-visible", button.Classes);
            Assert.Equal("D:\\Typed", Field(harness, page).Box.Text);
            Assert.Empty(harness.Writes);
        });
    }

    /// <summary>Types a folder without leaving the field, then reaches one of its buttons by keyboard.</summary>
    private static void TypeThenTabTo(Harness harness, string page, bool usual)
    {
        var field = Field(harness, page);
        field.Box.Focus();
        field.Box.Text = "D:\\Typed";
        (usual ? field.Usual : field.Choose).Focus(NavigationMethod.Tab);
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(harness.Writes);
    }

    /// <summary><c>g</c> and then a page's letter.</summary>
    private static void Chord(Harness harness, PhysicalKey letter)
    {
        harness.Window.KeyPressQwerty(PhysicalKey.G, RawInputModifiers.None);
        harness.Window.KeyPressQwerty(letter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void OpeningSettingsTheFirstTimeShowsWhatIsSaved()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();

            harness.Press("Settings");

            Assert.Equal(4, Slider(harness.Card("Clips")).Value);
            Assert.True(harness.Card("Clips").GetLogicalDescendants().OfType<CheckBox>().First().IsChecked);
        });
    }

    [Theory]
    [InlineData("Clips", "Keep the last few minutes, with VRChat's sound")]
    [InlineData("Listening", "Listen for “Modbot”")]
    public void ACardWithItsSwitchInTheHeaderKeepsItsSentenceAndShowsItsState(string title, string sentence)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Settings");

            var card = harness.Card(title);
            var words = card.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

            Assert.Contains(sentence, words);
            Assert.Contains("Off", words);
            Assert.Equal("On", Assert.IsType<TextBlock>(Switch(card).Content).Text);
        });
    }

    private const string NoSoundWords = "No sound from this microphone";

    private static ListeningStatus Heard(int level, bool noSound = false, string? lastHeard = null)
        => ListeningStatus.None with
        {
            Settings = new ListeningSettings(On: true),
            State = ListeningState.Listening,
            Level = level,
            NoSound = noSound,
            LastHeard = lastHeard,
        };

    /// <summary>How many of the Listening card's level bars are lit.</summary>
    private static int LitBars(Border card)
        => card.GetLogicalDescendants()
            .OfType<Border>()
            .Count(bar => bar.Width == 6 && bar.Background is Avalonia.Media.ISolidColorBrush brush && brush.Color == Ui.T.Palette.Ok);

    private static TextBlock NoSoundLine(Border card)
        => card.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Text == NoSoundWords);

    private static Control LevelField(Border card)
        => card.GetLogicalDescendants().OfType<Control>().First(c => c.Tag is FieldMark mark && mark.Label.Text == "Level");

    [Fact]
    public void TheListeningCardShowsHowLoudTheMicrophoneIsAndWhatWasLastHeard()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Settings");

            harness.ChangeElsewhere(n => n with { Listening = Heard(level: 5) });

            var card = harness.Card("Listening");
            var words = card.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();

            Assert.True(LevelField(card).IsEffectivelyVisible);
            Assert.Equal(5, LitBars(card));
            Assert.False(NoSoundLine(card).IsVisible);

            // Nothing heard yet is said, not left out, so a phrase that did nothing can be seen to
            // have been heard as nothing.
            Assert.Contains("Last heard: nothing yet", words);

            harness.ChangeElsewhere(n => n with { Listening = Heard(level: 2, lastHeard: "Modbot, clip that") });

            Assert.Equal(2, LitBars(card));
            Assert.Contains("Last heard: Modbot, clip that", card.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));
        });
    }

    [Fact]
    public void TheListeningCardSaysWhenTheMicrophoneGivesNoSound()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Settings");

            harness.ChangeElsewhere(n => n with { Listening = Heard(level: 0, noSound: true) });

            var card = harness.Card("Listening");

            Assert.True(NoSoundLine(card).IsEffectivelyVisible);
            Assert.Equal(0, LitBars(card));

            harness.ChangeElsewhere(n => n with { Listening = Heard(level: 3) });

            Assert.False(NoSoundLine(card).IsVisible);
        });
    }

    [Fact]
    public void TheLevelFollowsTheVoiceWithoutTheCardBeingBuiltAgain()
    {
        // The host puts the level in ten times a second between snapshots; a meter that waited for
        // the once-a-second redraw would jump.
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Settings");
            harness.ChangeElsewhere(n => n with { Listening = Heard(level: 1) });

            var card = harness.Card("Listening");

            harness.Window.ShowListeningLevel(7, noSound: false);
            Assert.Equal(7, LitBars(card));

            harness.Window.ShowListeningLevel(0, noSound: true);
            Assert.Equal(0, LitBars(card));
            Assert.True(NoSoundLine(card).IsEffectivelyVisible);

            Assert.Same(card, harness.Card("Listening"));
        });
    }

    [Fact]
    public void TheListeningCardShowsNoLevelWhileTheMicrophoneIsNotOpen()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Settings");

            var card = harness.Card("Listening");

            Assert.False(LevelField(card).IsVisible);
            Assert.DoesNotContain("Last heard: nothing yet", card.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));
        });
    }

    [Fact]
    public void OpeningTheOverlayPageTheFirstTimeShowsWhatIsSaved()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();

            harness.Press("Overlay");

            Assert.Equal([80], SharedValues(harness));
            Assert.True(Switch(harness.Card("Desktop")).IsChecked);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void ASliderMovedByHandIsStillSaved()
    {
        // Quiet while the page is drawn must not mean quiet afterwards.
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Settings");

            Slider(harness.Card("Clips")).Value = 3;

            Assert.Equal(["clips"], harness.Writes);
            Assert.Equal(3, harness.Snapshot.ClipsOrNone.Settings.Minutes);
            Assert.True(harness.Snapshot.ClipsOrNone.Settings.On);
        });
    }

    [Fact]
    public void TheClipsCardHasOneVolumeSliderForEachProgramAndTurningOneDownLeavesTheOther()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Settings");

            var card = harness.Card("Clips");
            var vrchat = SliderLabelled(card, "VRChat volume");
            var discord = SliderLabelled(card, "Discord volume");

            Assert.Equal(100, vrchat.Value);
            Assert.Equal(100, discord.Value);
            Assert.Empty(harness.Writes);

            discord.Value = 30;

            Assert.Equal(["clips"], harness.Writes);
            Assert.Equal(30, harness.Snapshot.ClipsOrNone.Settings.DiscordVolume);
            Assert.Equal(100, harness.Snapshot.ClipsOrNone.Settings.VRChatVolume);
            Assert.True(harness.Snapshot.ClipsOrNone.Settings.On);
        });
    }

    [Fact]
    public void TheSharedCardAndThePopUpsCardShowAChangeMadeWhileTheyAreOpenOrNot()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Overlay");

            harness.ChangeElsewhere(n => n with { SharedOverlay = n.SharedOverlay with { PopUpSeconds = 12, Opacity = 55 } });
            Assert.Equal([55], SharedValues(harness));

            harness.Press("Alerts");
            Assert.Equal(12, PopUpStays(harness).Value);

            harness.ChangeElsewhere(n => n with { SharedOverlay = n.SharedOverlay with { PopUpSeconds = 7, Opacity = 70 } });
            Assert.Equal(7, PopUpStays(harness).Value);

            harness.Press("Overlay");
            Assert.Equal([70], SharedValues(harness));
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void AFocusedSharedSliderFollowsAChangeMadeElsewhere()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Alerts");

            var seconds = PopUpStays(harness);
            seconds.Focus();
            harness.ChangeElsewhere(n => n with { SharedOverlay = n.SharedOverlay with { PopUpSeconds = 12 } });

            Assert.Equal(12, seconds.Value);
            Assert.Empty(harness.Writes);

            // The arrow keys step from the new value, and what they do is saved.
            harness.Window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(13, seconds.Value);
            Assert.Equal(13, harness.Snapshot.SharedOverlay.PopUpSeconds);
        });
    }

    [Fact]
    public void ASharedSliderBeingDraggedIsNotPulledAway()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Alerts");

            var seconds = PopUpStays(harness);
            seconds.BringIntoView();
            harness.Window.UpdateLayout();
            var middle = Assert.NotNull(seconds.TranslatePoint(
                new Point(seconds.Bounds.Width / 2, seconds.Bounds.Height / 2), harness.Window));

            harness.Window.MouseDown(middle, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            var held = seconds.Value;
            var other = held > 5 ? held - 2 : held + 2;

            harness.ChangeElsewhere(n => n with { SharedOverlay = n.SharedOverlay with { PopUpSeconds = (float)other } });
            Assert.Equal(held, seconds.Value);

            // Let go, and the next tick puts the thumb where the value is.
            harness.Window.MouseUp(middle, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            harness.Tick();
            Assert.Equal(other, seconds.Value);
        });
    }

    [Fact]
    public void AStatsChangeOnTheOverlayPageKeepsTheSameCardsAndSliders()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenWithPanels("Overlay");

            var cards = OverlayCards(harness);
            var sliders = Sliders(harness);

            harness.ChangeElsewhere(n => n with
            {
                Overlay = n.OverlayOrNone with { Attached = true, State = "attached", FramesDrawn = 4312 },
                NotifyOverlay = n.NotifyOverlayOrNone with { Attached = true, State = "attached", FramesDrawn = 1286 },
            });

            AssertSame(cards, OverlayCards(harness));
            AssertSame(sliders, Sliders(harness));
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void AStatsChangeOnAlertsKeepsTheSamePopUpsCardAndShowsThePopUpState()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenWithPanels("Alerts");

            var card = harness.Card("Pop-ups");
            var sliders = Sliders(harness);

            harness.ChangeElsewhere(n => n with
            {
                NotifyOverlay = n.NotifyOverlayOrNone with { Attached = true, State = "attached", FramesDrawn = 1286 },
            });

            Assert.Same(card, harness.Card("Pop-ups"));
            AssertSame(sliders, Sliders(harness));

            // The card has only the pill in its header; the numbers are in the log.
            Assert.Contains("Attached", Words(card));
            Assert.DoesNotContain($"{1286:N0}", harness.Headings());
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void AStatusChangeKeepsTheHeadsetCardAndShowsInItsPill()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenWithPanels("Overlay");

            var cards = OverlayCards(harness);

            harness.ChangeElsewhere(n => n with
            {
                Overlay = n.OverlayOrNone with
                {
                    Attached = true,
                    State = "attached",
                    Detail = "The panel is up in SteamVR.",
                    FramesDrawn = 4312,
                    People = 37,
                },
            });

            AssertSame(cards, OverlayCards(harness));

            var headset = Words(harness.Card("Headset"));
            // Attached is what the pill says, so the sentence is not said again under it.
            Assert.Contains("Attached", headset);
            Assert.DoesNotContain("The panel is up in SteamVR.", headset);

            // The numbers go to the log, not the page.
            Assert.DoesNotContain($"{4312:N0}", headset);
            Assert.DoesNotContain($"{37:N0}", headset);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void PushSpeedAndWidthFollowAChangeMadeElsewhere()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenWithPanels("Overlay");

            var pushSpeed = SliderLabelled(harness.Card("Headset"), "Push speed");
            var width = SliderLabelled(harness.Card("Headset"), "Width");
            var cards = OverlayCards(harness);

            harness.ChangeElsewhere(n => n with
            {
                OverlayPushSpeed = CompanionSettings.MaxPushSpeed,
                Overlay = OverlayStatus.None with { Placement = OverlayPlacement.MainPanelDefault with { Width = 0.8f } },
            });

            AssertSame(cards, OverlayCards(harness));
            Assert.Same(pushSpeed, SliderLabelled(harness.Card("Headset"), "Push speed"));
            Assert.Same(width, SliderLabelled(harness.Card("Headset"), "Width"));
            Assert.Equal(CompanionSettings.MaxPushSpeed, pushSpeed.Value);
            Assert.Equal(0.8, width.Value, 2);
            Assert.Contains($"{0.8:0.00} m", harness.Headings());
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void AcrossFollowsAChangeMadeElsewhere()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenWithPanels("Alerts");

            var card = harness.Card("Pop-ups");
            var across = SliderLabelled(card, "Across");

            harness.ChangeElsewhere(n => n with
            {
                NotifyOverlay = NotifyOverlayStatus.None with { Settings = NotifyOverlaySettings.Default with { Across = 0.2f } },
            });

            Assert.Same(card, harness.Card("Pop-ups"));
            Assert.Same(across, SliderLabelled(card, "Across"));
            Assert.Equal(0.2, across.Value, 2);
            Assert.Contains($"{0.2:0.00} m", harness.Headings());
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void AnAnchorChangeOrAnOverlaySwitchStillUpdatesTheOverlayControls()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenWithPanels("Overlay");

            Assert.False(Chosen(harness.Card("Headset"), "Left wrist"));

            harness.ChangeElsewhere(n => n with
            {
                Overlay = OverlayStatus.None with
                {
                    Placement = OverlayPlacement.MainPanelDefault with { Anchor = OverlayAnchor.LeftHand },
                },
            });

            Assert.True(Chosen(harness.Card("Headset"), "Left wrist"));

            harness.ChangeElsewhere(n => n with { Overlay = OverlayStatus.Off });
            Assert.False(Switch(harness.Card("Headset")).IsChecked);

            harness.ChangeElsewhere(n => n with { Overlay = OverlayStatus.None });
            Assert.True(Switch(harness.Card("Headset")).IsChecked);

            harness.Press("Alerts");
            harness.ChangeElsewhere(n => n with
            {
                NotifyOverlay = NotifyOverlayStatus.None with { Settings = NotifyOverlaySettings.Default with { On = false } },
            });

            Assert.False(SwitchNamed(harness.Card("Pop-ups"), "Headset pop-ups").IsChecked);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void AnOverlaySwitchStillUpdatesTheHeadsetCardsStatus()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenWithPanels("Overlay");

            harness.ChangeElsewhere(n => n with { Overlay = OverlayStatus.Off });

            Assert.False(LookButton(harness).IsVisible);
            Assert.Contains("Off", Words(harness.Card("Headset")));

            harness.ChangeElsewhere(n => n with { Overlay = OverlayStatus.None });

            Assert.True(LookButton(harness).IsVisible);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void ProblemShowsOnTheHeadsetCardOnlyWhenThereIsOne()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenWithPanels("Overlay");

            Assert.DoesNotContain("PROBLEM", Words(harness.Card("Headset")));

            harness.ChangeElsewhere(n => n with
            {
                Overlay = n.OverlayOrNone with { Problem = "The roster could not be read" },
            });

            var shown = Words(harness.Card("Headset"));
            Assert.Contains("PROBLEM", shown);
            Assert.Contains("The roster could not be read", shown);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void LookForSteamVrIsHiddenWhileThePanelIsAttached()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenWithPanels("Overlay");

            Assert.True(LookButton(harness).IsVisible);

            harness.ChangeElsewhere(n => n with { Overlay = n.OverlayOrNone with { Attached = true, State = "attached" } });
            Assert.False(LookButton(harness).IsVisible);

            harness.ChangeElsewhere(n => n with { Overlay = n.OverlayOrNone with { Attached = false, State = "off" } });
            Assert.True(LookButton(harness).IsVisible);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void TheDebugPageHasNoPanelCard()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.ChangeElsewhere(n => n with { DebugPage = true });
            harness.Press("Debug");

            Assert.DoesNotContain("Panel", harness.CardTitles());
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void TestThePanelWaitsForSteamVrThenShowsEachLineAndTheResult()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            IReadOnlyList<string> during = [];
            harness.Actions = harness.Actions with
            {
                RunSelfTest = progress =>
                {
                    progress(new SelfTestProgress([new SelfTestRow("Panel shown", SelfTestRowOutcome.Passed)], "Squeeze a grip"));
                    during = Words(harness.Card("Headset"));

                    return Task.FromResult(new SelfTestReport(
                        SelfTestOutcome.Passed,
                        [
                            new SelfTestRow("Panel shown", SelfTestRowOutcome.Passed),
                            new SelfTestRow("Your grip", SelfTestRowOutcome.Skipped, "No squeeze in 20 seconds"),
                        ]));
                },
            };
            harness.OpenWithPanels("Overlay");

            Assert.False(SelfTestButton(harness.Card("Headset")).IsEnabled);

            harness.ChangeElsewhere(n => n with { Overlay = n.OverlayOrNone with { Attached = true, State = "attached" } });
            var button = SelfTestButton(harness.Card("Headset"));
            Assert.True(button.IsEnabled);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Contains("Panel shown", during);
            Assert.Contains("Passed", during);
            Assert.Contains("Squeeze a grip", during);
            Assert.DoesNotContain("Test result", during);

            var shown = Words(harness.Card("Headset"));
            Assert.Contains("Your grip", shown);
            Assert.Contains("Skipped", shown);
            Assert.Contains("No squeeze in 20 seconds", shown);
            Assert.Contains("Test result", shown);
            Assert.DoesNotContain("Squeeze a grip", shown);
            Assert.True(button.IsEnabled);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void TheDebugPageHasATestPanelCardThatShowsAFailure()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Actions = harness.Actions with
            {
                RunSelfTest = _ => Task.FromResult(new SelfTestReport(
                    SelfTestOutcome.Failed,
                    [new SelfTestRow("Your tap", SelfTestRowOutcome.Failed, "The row did not move")])),
            };
            harness.Open();
            harness.ChangeElsewhere(n => n with
            {
                DebugPage = true,
                Overlay = n.OverlayOrNone with { Attached = true, State = "attached" },
            });
            harness.Press("Debug");

            Assert.Contains("Test panel", harness.CardTitles());

            var card = harness.Card("Test panel");
            var button = SelfTestButton(card);
            Assert.True(button.IsEnabled);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            var shown = Words(harness.Card("Test panel"));
            Assert.Contains("Your tap", shown);
            Assert.Contains("Failed", shown);
            Assert.Contains("The row did not move", shown);
            Assert.Contains("Test result", shown);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void TheOffsetIsUnderHeadsetPlacementAndFollowsTheCarriedPanel()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenWithPanels("Overlay");

            var card = harness.Card("Headset");
            Assert.Contains("OFFSET", Words(card));

            var placement = OverlayPlacement.MainPanelDefault;
            var moved = placement with { Offset = placement.Offset with { X = 0.37f } };
            harness.ChangeElsewhere(n => n with { Overlay = n.OverlayOrNone with { Placement = moved } });

            Assert.Same(card, harness.Card("Headset"));
            Assert.Contains(Words(card), text => text.StartsWith($"{0.37:0.00} m", StringComparison.Ordinal));

            harness.Press("Settings");
            Assert.DoesNotContain("OFFSET", harness.Headings());
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void TheDebugPageSwitchShowsAndHidesThePageInTheSidebar()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Settings");

            Assert.False(harness.SidebarRow("Debug").IsVisible);

            DebugBox(harness).IsChecked = true;

            Assert.True(harness.SidebarRow("Debug").IsVisible);

            DebugBox(harness).IsChecked = false;

            Assert.False(harness.SidebarRow("Debug").IsVisible);
            Assert.Equal(["debug page", "debug page"], harness.Writes);
        });
    }

    [Fact]
    public void TheRejoinSwitchIsOffUntilItIsTurnedOnAndThenSaysSo()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Settings");

            Assert.False(RejoinBox(harness).IsChecked);
            Assert.Empty(harness.Writes);

            RejoinBox(harness).IsChecked = true;

            Assert.Equal(["rejoin"], harness.Writes);
            Assert.True(RejoinBox(harness).IsChecked);
        });
    }

    [Fact]
    public void TheRejoinButtonIsThereOnlyWhileVRChatCanBeStartedBackIntoAnInstance()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();

            Assert.False(RejoinButton(harness).IsVisible);

            harness.ChangeElsewhere(n => n with { CanRejoin = true });
            Assert.True(RejoinButton(harness).IsVisible);

            RejoinButton(harness).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(["rejoin now"], harness.Writes);

            harness.ChangeElsewhere(n => n with { CanRejoin = false });
            Assert.False(RejoinButton(harness).IsVisible);
        });
    }

    [Fact]
    public void TurningTheDebugPageOffWhileItIsOpenLeavesIt()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.ChangeElsewhere(n => n with { DebugPage = true });
            harness.Press("Debug");

            // The Debug page's own card; the sidebar row of that name is not a card.
            Assert.Contains("Overlay", harness.CardTitles());
            Assert.DoesNotContain("VRChat's log", harness.Headings());

            harness.ChangeElsewhere(n => n with { DebugPage = false });

            Assert.False(harness.SidebarRow("Debug").IsVisible);
            Assert.DoesNotContain("Show desktop button", harness.Headings());
            Assert.Empty(harness.Writes);
        });
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void TheEnvironmentVariableLeavesTheDebugPageSwitchOnAndGreyed(bool variable, bool canChange)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.ChangeElsewhere(n => n with { DebugPage = true, DebugMode = variable });
            harness.Press("Settings");

            var box = DebugBox(harness);

            Assert.True(box.IsChecked);
            Assert.Equal(canChange, box.IsEnabled);
            Assert.Empty(harness.Writes);
        });
    }

    [Fact]
    public void TheServersPageIsThePairingCardWithACardPerServerUnderIt()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();

            Assert.Equal(["Pair with a server"], harness.CardTitles());
            Assert.DoesNotContain("Not reporting anywhere", harness.Headings());

            var lounge = new ServerRow("srv_1", "modbot.example.invalid", "grp_1", "Cat Lounge", null, ConnectionState.Healthy, false, 0, 0, 0, "Reporting normally.");
            harness.ChangeElsewhere(n => n with { Servers = [lounge] });

            Assert.Equal(["Pair with a server", "Cat Lounge"], harness.CardTitles());

            harness.ChangeElsewhere(n => n with
            {
                Servers = [lounge, lounge with { ServerId = "srv_2", ManagedGroupId = "grp_2", GroupName = "Dog Park" }],
            });

            Assert.Equal(["Pair with a server", "Cat Lounge", "Dog Park"], harness.CardTitles());
            // A server's card is as wide as the page, the way the pairing card over it is.
            Assert.Equal(harness.Card("Pair with a server").Bounds.Width, harness.Card("Cat Lounge").Bounds.Width);

            // The box says what goes in it, so it has no label, and both buttons are on its row.
            var box = Assert.Single(harness.Card("Pair with a server").GetLogicalDescendants().OfType<TextBox>());
            var buttons = Assert.IsType<Grid>(box.Parent).Children.OfType<Button>();
            Assert.Equal(["Pair with a server", "Pair"], buttons.Select(b => Assert.IsType<TextBlock>(b.Content).Text));
            Assert.DoesNotContain("Pairing token", harness.Headings());
        });
    }

    [Fact]
    public void WhatAPairingSaidStaysInThePairingCardOnTheServersPage()
    {
        AvaloniaTestHost.Run(() =>
        {
            const string said = "Paired with Cat Lounge.";
            var harness = new Harness();
            harness.Open();

            harness.ChangeElsewhere(n => n with
            {
                Servers = [new ServerRow("srv_1", "modbot.example.invalid", "grp_1", "Cat Lounge", null, ConnectionState.Healthy, false, 0, 0, 0, "Reporting normally.")],
                LastPairing = new PairingNotice(PairingNoticeKind.Succeeded, said),
            });

            Assert.Single(harness.Headings(), said);

            harness.Press("Settings");
            harness.Press("Servers");

            Assert.Single(harness.Headings(), said);
        });
    }

    [Fact]
    public void TheSidebarListsThePagesInOrder()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.ChangeElsewhere(n => n with { DebugPage = true });

            var rows = new[] { "Servers", "Audit Log", "Alerts", "Overlay", "Settings", "VRChat log", "Debug" }
                .Select(harness.SidebarRow)
                .ToList();
            var nav = Assert.IsAssignableFrom<Panel>(rows[0].Parent);
            var places = rows.Select(row => nav.Children.IndexOf(row)).ToList();

            Assert.DoesNotContain(-1, places);
            Assert.Equal(places.Order(), places);
        });
    }

    [Theory]
    [InlineData("Servers")]
    [InlineData("Audit Log")]
    [InlineData("Alerts")]
    [InlineData("Overlay")]
    [InlineData("VRChat log")]
    [InlineData("Settings")]
    [InlineData("Credits")]
    [InlineData("Check my setup")]
    public void EveryPageOpensTheFirstTimeWithoutWritingAnything(string page)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();

            harness.Press(page);
            harness.Tick();

            Assert.Empty(harness.Writes);
        });
    }

    [Theory]
    [InlineData("Shortcut", "Dictate shortcut")]
    [InlineData("Dictate shortcut", "Shortcut")]
    public void StartingOneShortcutRecordingGivesUpTheOther(string first, string second)
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.Open();
            harness.Press("Overlay");
            var before = harness.Snapshot.DesktopOverlayOrNone.Settings;

            PressShortcutButton(harness, first);
            PressShortcutButton(harness, second);

            Assert.NotEqual("Press the keys", Caption(ShortcutButton(harness, first)));
            Assert.Equal("Press the keys", Caption(ShortcutButton(harness, second)));

            // The application hears of Dictate waiting, and of it being given up.
            bool[] told = second == "Dictate shortcut" ? [true] : [true, false];
            Assert.Equal(told, harness.DictateRecording);

            harness.Window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control | RawInputModifiers.Alt);
            Dispatcher.UIThread.RunJobs();

            // The press is the second one's, and nothing is left waiting.
            var after = harness.Snapshot.DesktopOverlayOrNone.Settings;
            if (second == "Shortcut")
            {
                Assert.Equal("mod+alt+k", after.Shortcut);
                Assert.Equal(before.DictateShortcut, after.DictateShortcut);
            }
            else
            {
                Assert.Equal("mod+alt+k", after.DictateShortcut);
                Assert.Equal(before.Shortcut, after.Shortcut);
            }

            Assert.NotEqual("Press the keys", Caption(ShortcutButton(harness, first)));
            Assert.NotEqual("Press the keys", Caption(ShortcutButton(harness, second)));
            Assert.Equal([true, false], harness.DictateRecording);
        });
    }

    /// <summary>The button that records the shortcut in the Desktop card's field of that name.</summary>
    private static Button ShortcutButton(Harness harness, string label)
    {
        var input = harness.Card("Desktop")
            .GetLogicalDescendants()
            .OfType<Control>()
            .Select(c => c.Tag)
            .OfType<FieldMark>()
            .Single(f => f.Label.Text == label)
            .Input;

        // Dictate's field also has a Clear button, after the one that records.
        return input as Button ?? input.GetLogicalDescendants().OfType<Button>().First();
    }

    /// <summary>
    /// Presses a shortcut button with the mouse, as a moderator does. The press is what gives the
    /// button keyboard focus, which every test window shares: without it the keys that follow go to
    /// whatever an earlier test left focused in its own window.
    /// </summary>
    private static void PressShortcutButton(Harness harness, string label)
    {
        var button = ShortcutButton(harness, label);
        button.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        harness.Window.UpdateLayout();

        var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), harness.Window);
        Assert.NotNull(at);
        harness.Window.MouseDown(at.Value, MouseButton.Left);
        harness.Window.MouseUp(at.Value, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static string? Caption(Button button) => (button.Content as TextBlock)?.Text;

    private static TextBox FolderBox(Harness harness)
        => Assert.Single(harness.Card("VRChat's log").GetLogicalDescendants().OfType<TextBox>());

    private static Button UsualFolderButton(Harness harness) => harness.Card("VRChat's log")
        .GetLogicalDescendants()
        .OfType<Button>()
        .First(b => (b.Content as TextBlock)?.Text == "Use the usual folder");

    /// <summary>Takes focus right out of a folder field, as a press on a sidebar row does.</summary>
    private static void LeaveFolderBox(Harness harness)
    {
        harness.SidebarRow("Servers").Focus();
        Dispatcher.UIThread.RunJobs();
    }

    private static FolderField Field(Harness harness, string page)
        => page == "Settings" ? harness.Window.ClipsFolderField : harness.Window.LogFolderField;

    private static string? Saved(Harness harness, string page)
        => page == "Settings" ? harness.Snapshot.ClipsOrNone.Settings.Folder : harness.Snapshot.LogFolderConfigured;

    private static void PressFolderButton(FolderField field)
    {
        field.Choose.Focus();
        Dispatcher.UIThread.RunJobs();
        field.Choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static TextBox ClipsFolderBox(Harness harness)
        => Assert.Single(harness.Card("Clips").GetLogicalDescendants().OfType<TextBox>());

    private static void PressEnter(TextBox box)
    {
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Dispatcher.UIThread.RunJobs();
    }

    private static Slider Slider(Control card) => card.GetLogicalDescendants().OfType<Slider>().First();

    private static Slider SliderLabelled(Control card, string label)
        => card.GetLogicalDescendants()
            .OfType<Slider>()
            .Single(slider => slider.Parent?.Parent is StackPanel field && field.Children[0] is TextBlock name && name.Text == label);

    private static Control[] Sliders(Harness harness) => [.. harness.Window.GetLogicalDescendants().OfType<Slider>()];

    /// <summary>Everything one card says.</summary>
    private static IReadOnlyList<string> Words(Control card)
        => [.. card.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "")];

    private static Button LookButton(Harness harness) => harness.Card("Headset")
        .GetLogicalDescendants()
        .OfType<Button>()
        .Single(b => (b.Content as TextBlock)?.Text == "Look for SteamVR now");

    private static Button SelfTestButton(Control card) => card
        .GetLogicalDescendants()
        .OfType<Button>()
        .Single(b => (b.Content as TextBlock)?.Text == MainWindow.SelfTestButtonLabel);

    private static Control[] OverlayCards(Harness harness)
        => [.. OverlayCardTitles.Select(harness.Card)];

    /// <summary>A card's switch, by what Ctrl K calls it.</summary>
    private static CheckBox SwitchNamed(Control card, string named)
        => card.GetLogicalDescendants()
            .OfType<CheckBox>()
            .Single(box => box.Tag is SwitchMark mark && mark.Named == named);

    private static void AssertSame(Control[] before, Control[] after)
    {
        Assert.Equal(before.Length, after.Length);

        for (var index = 0; index < before.Length; index++)
            Assert.Same(before[index], after[index]);
    }

    /// <summary>The card's first box: the On switch in its header, where it has one.</summary>
    private static CheckBox Switch(Control card) => card.GetLogicalDescendants().OfType<CheckBox>().First();

    /// <summary>The "Debug page" box on the General card, which has other boxes above it.</summary>
    private static CheckBox DebugBox(Harness harness) => harness.Card("General")
        .GetLogicalDescendants()
        .OfType<CheckBox>()
        .Single(box => box.Content is TextBlock { Text: "Debug page" });

    private static CheckBox RejoinBox(Harness harness) => harness.Card("General")
        .GetLogicalDescendants()
        .OfType<CheckBox>()
        .Single(box => box.Content is TextBlock { Text: "Rejoin VRChat automatically" });

    private static Button RejoinButton(Harness harness) => harness.Window
        .GetLogicalDescendants()
        .OfType<Button>()
        .Single(button => button.Content is TextBlock { Text: "Rejoin instance" });

    private static bool Chosen(Control card, string caption)
        => card.GetLogicalDescendants()
            .OfType<Button>()
            .Single(button => button.Content is TextBlock text && text.Text == caption)
            .Classes.Contains(Ui.ChosenClass);

    /// <summary>The Pop-up stays slider, on the Alerts page's Pop-ups card.</summary>
    private static Slider PopUpStays(Harness harness) => SliderLabelled(harness.Card("Pop-ups"), "Pop-up stays");

    /// <summary>The Shared card's one slider: Opacity.</summary>
    private static IEnumerable<double> SharedValues(Harness harness)
        => [.. harness.Card("Shared").GetLogicalDescendants().OfType<Slider>().Select(s => s.Value)];
}
