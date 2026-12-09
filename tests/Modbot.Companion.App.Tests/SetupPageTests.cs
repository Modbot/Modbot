using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Modbot.Companion.Ingest;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App.Tests;

/// <summary>
/// The Check my setup page: one button, nothing under it until it is pressed, then one card for
/// each part with Passed, Failed, Off or Not tested and how to fix a failure.
/// </summary>
public sealed class SetupPageTests
{
    private static readonly string[] PartNames =
        ["Log reading", "Microphone", "Clips", "Overlay", "Link to the site"];

    private sealed class Harness
    {
        public MainWindow Window { get; } = new();

        public int Checks { get; private set; }

        public List<string> Writes { get; } = [];

        public CompanionAppSnapshot Snapshot { get; private set; } = CompanionAppSnapshot.Empty;

        public MainWindowActions Actions { get; }

        public Harness()
        {
            Actions = MainWindowActions.None with
            {
                CheckSetup = () => Checks++,
                SetClips = _ => Writes.Add("clips"),
                SetListening = _ => Writes.Add("listening"),
                SetOverlayOn = _ => Writes.Add("overlay on"),
                SetLogFolder = _ => Writes.Add("log folder"),
            };
        }

        public void Open()
        {
            Window.Show();
            Window.Render(Snapshot, Actions);
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>Opens the page from the sidebar, the way a person gets to it.</summary>
        public void OpenPage()
        {
            Open();

            var row = Window.GetLogicalDescendants()
                .OfType<Button>()
                .First(button => button.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == SetupCheck.Title));

            row.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>The client's answer to a press: the result goes into the snapshot and the window is drawn again.</summary>
        public void Answer(SetupResult result) => Draw(Snapshot with { Setup = result });

        public void Draw(CompanionAppSnapshot snapshot)
        {
            Snapshot = snapshot;
            Window.Render(Snapshot, Actions);
            Dispatcher.UIThread.RunJobs();
        }

        public Button CheckButton()
            => Card(SetupCheck.Title).GetLogicalDescendants().OfType<Button>().Single();

        public Border Card(string title)
            => Window.GetLogicalDescendants()
                .OfType<Border>()
                .First(border => border.Tag is CardMark mark && mark.Title == title);

        public IReadOnlyList<string> CardTitles()
            => [.. Window.GetLogicalDescendants().OfType<Border>().Select(b => b.Tag).OfType<CardMark>().Select(m => m.Title)];

        public IReadOnlyList<string> TextIn(Control control)
            => [.. control.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "")];
    }

    private static SetupResult Result(params SetupOutcome[] outcomes)
    {
        var rows = SetupCheck.Parts
            .Select((part, i) => outcomes[i] is SetupOutcome.Failed
                ? new SetupRow(part, outcomes[i], "Not working.", "Do this.")
                : new SetupRow(part, outcomes[i], "As it should be.", null))
            .ToList();

        return new SetupResult(rows);
    }

    [Fact]
    public void TheButtonIsThereAndNoResultIsShownBeforeItIsPressed()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenPage();

            Assert.Equal(SetupCheck.Title, Assert.Single(harness.TextIn(harness.CheckButton())));
            Assert.Equal([SetupCheck.Title], harness.CardTitles());
        });
    }

    [Fact]
    public void PressingTheButtonAsksTheApplicationToCheck()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenPage();

            harness.CheckButton().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, harness.Checks);
        });
    }

    [Fact]
    public void WhileTheChecksRunTheButtonSaysSoAndCannotBePressed()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenPage();

            harness.Draw(harness.Snapshot with { SetupRunning = true });

            var button = harness.CheckButton();
            Assert.Equal(SetupCheck.Checking, Assert.Single(harness.TextIn(button)));
            Assert.False(button.IsEnabled);

            harness.Draw(harness.Snapshot with { SetupRunning = false });

            button = harness.CheckButton();
            Assert.Equal(SetupCheck.Title, Assert.Single(harness.TextIn(button)));
            Assert.True(button.IsEnabled);
        });
    }

    [Fact]
    public void AResultShowsOneCardForEachPartWithItsOutcomeAndHowToFixAFailure()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenPage();

            SetupOutcome[] outcomes =
            [
                SetupOutcome.Passed, SetupOutcome.Failed, SetupOutcome.Off, SetupOutcome.Failed, SetupOutcome.NotTested,
            ];

            harness.Answer(Result(outcomes));

            Assert.Equal([SetupCheck.Title, .. PartNames], harness.CardTitles());

            for (var i = 0; i < PartNames.Length; i++)
            {
                var text = harness.TextIn(harness.Card(PartNames[i]));
                Assert.Contains(outcomes[i] is SetupOutcome.NotTested ? "Not tested" : outcomes[i].ToString(), text);
                Assert.Equal(
                    outcomes[i] is SetupOutcome.Failed,
                    text.Any(t => t.StartsWith("How to fix:", StringComparison.Ordinal)));
            }
        });
    }

    [Fact]
    public void OpeningThePageForTheFirstTimeWritesNothing()
    {
        AvaloniaTestHost.Run(() =>
        {
            var harness = new Harness();
            harness.OpenPage();
            harness.Answer(Result([.. Enumerable.Repeat(SetupOutcome.Passed, PartNames.Length)]));

            Assert.Empty(harness.Writes);
        });
    }
}
