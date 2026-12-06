using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Modbot.Companion.Presentation;
using Modbot.Companion.Updating;

namespace Modbot.Companion.App.Tests;

/// <summary>
/// The sidebar's foot when an update did not install, the new version did not start properly or a
/// go-back failed: the red line, Try again, and the small Go back, each asking twice.
/// </summary>
public sealed class UpdateFootTests
{
    private static readonly UpdateTrouble InstallFailed = new(UpdateTroubleKind.InstallFailed, "2026.9.3", "2026.9.2");

    private static readonly UpdateTrouble DidNotStart = new(UpdateTroubleKind.DidNotStart, "2026.9.3", "2026.9.3");

    private sealed class Foot
    {
        public MainWindow Window { get; } = new();

        public int TryAgains { get; private set; }

        public int GoBacks { get; private set; }

        public bool Works { get; set; }

        public void Show(CompanionAppSnapshot snapshot)
        {
            var actions = MainWindowActions.None with
            {
                TryUpdateAgainAsync = () =>
                {
                    TryAgains++;
                    return Task.FromResult(Works);
                },
                GoBackAsync = () =>
                {
                    GoBacks++;
                    return Task.FromResult(Works);
                },
            };

            Window.Show();
            Window.Render(snapshot, actions);
            Dispatcher.UIThread.RunJobs();
        }

        public Button? ButtonWith(string startsWith)
            => Window.GetLogicalDescendants()
                .OfType<Button>()
                .FirstOrDefault(b => b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith(startsWith, StringComparison.Ordinal) == true));

        public TextBlock? LineWith(string startsWith)
            => Window.GetLogicalDescendants()
                .OfType<TextBlock>()
                .FirstOrDefault(t => t.Text?.StartsWith(startsWith, StringComparison.Ordinal) == true && t.Parent is not Button);

        public void Press(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static CompanionAppSnapshot Snapshot() => CompanionAppSnapshot.Empty with { CanCheckForUpdates = true };

    [Fact]
    public void AnInstallThatFailedShowsTheRedLineAndTryAgainButNoGoBack()
    {
        AvaloniaTestHost.Run(() =>
        {
            var foot = new Foot();
            foot.Show(Snapshot() with { UpdateTrouble = InstallFailed });

            var line = foot.LineWith("Update 2026.9.3 failed, still on 2026.9.2");
            Assert.NotNull(line);
            Assert.True(line.IsVisible);
            Assert.Same(Ui.T.DangerBrush, line.Foreground);
            Assert.True(foot.ButtonWith("Try again")!.IsVisible);
            Assert.False(foot.ButtonWith("Go back")?.IsVisible ?? false);
            foot.Window.Close();
        });
    }

    [Fact]
    public void ANewVersionThatDidNotStartShowsTheLineAndGoBackToTheEarlierOne()
    {
        AvaloniaTestHost.Run(() =>
        {
            var foot = new Foot();
            foot.Show(Snapshot() with { UpdateTrouble = DidNotStart, GoBackTo = "2026.9.2" });

            Assert.True(foot.LineWith("2026.9.3 did not start properly")!.IsVisible);
            Assert.False(foot.ButtonWith("Try again")!.IsVisible);
            Assert.True(foot.ButtonWith("Go back to 2026.9.2")!.IsVisible);
            foot.Window.Close();
        });
    }

    [Fact]
    public void WithNothingWrongThereIsNoRedLineAndGoBackOnlyWhenOneIsKnown()
    {
        AvaloniaTestHost.Run(() =>
        {
            var foot = new Foot();
            foot.Show(Snapshot());

            Assert.False(foot.ButtonWith("Try again")!.IsVisible);
            Assert.False(foot.ButtonWith("Go back")?.IsVisible ?? false);

            foot.Show(Snapshot() with { GoBackTo = "2026.9.2" });

            Assert.True(foot.ButtonWith("Go back to 2026.9.2")!.IsVisible);
            Assert.True(foot.ButtonWith("Check for updates")!.IsVisible);
            foot.Window.Close();
        });
    }

    [Fact]
    public void ADownloadedUpdateTakesTheLineAndHidesTryAgain()
    {
        AvaloniaTestHost.Run(() =>
        {
            var foot = new Foot();
            foot.Show(Snapshot() with { UpdateTrouble = InstallFailed, UpdateReady = "2026.9.4" });

            Assert.True(foot.LineWith("Update 2026.9.4 is ready")!.IsVisible);
            Assert.False(foot.ButtonWith("Try again")!.IsVisible);
            Assert.True(foot.ButtonWith("Restart to update")!.IsVisible);
            foot.Window.Close();
        });
    }

    [Fact]
    public void TryAgainAsksTwiceAndNothingRunsOnTheFirstPress()
    {
        AvaloniaTestHost.Run(() =>
        {
            var foot = new Foot();
            foot.Show(Snapshot() with { UpdateTrouble = InstallFailed });

            foot.Press(foot.ButtonWith("Try again")!);

            Assert.Equal(0, foot.TryAgains);
            Assert.NotNull(foot.ButtonWith("Try again now"));

            foot.Press(foot.ButtonWith("Try again now")!);

            Assert.Equal(1, foot.TryAgains);
            foot.Window.Close();
        });
    }

    [Fact]
    public void ATryAgainThatCouldNotStartSaysSoInRedAndCanBePressedAgain()
    {
        AvaloniaTestHost.Run(() =>
        {
            var foot = new Foot { Works = false };
            foot.Show(Snapshot() with { UpdateTrouble = InstallFailed });

            foot.Press(foot.ButtonWith("Try again")!);
            foot.Press(foot.ButtonWith("Try again now")!);

            var line = foot.LineWith("Could not try again");
            Assert.NotNull(line);
            Assert.Same(Ui.T.DangerBrush, line.Foreground);
            var button = foot.ButtonWith("Try again")!;
            Assert.True(button.IsEnabled);
            foot.Window.Close();
        });
    }

    [Fact]
    public void GoBackAsksTwiceAndSaysWhatItIsDoing()
    {
        AvaloniaTestHost.Run(() =>
        {
            var foot = new Foot { Works = true };
            foot.Show(Snapshot() with { GoBackTo = "2026.9.2" });

            foot.Press(foot.ButtonWith("Go back to 2026.9.2")!);

            Assert.Equal(0, foot.GoBacks);

            foot.Press(foot.ButtonWith("Go back now")!);

            Assert.Equal(1, foot.GoBacks);
            Assert.NotNull(foot.LineWith("Going back to 2026.9.2…"));
            foot.Window.Close();
        });
    }

    [Fact]
    public void AGoBackThatFailedSaysSoInRedWithTheVersion()
    {
        AvaloniaTestHost.Run(() =>
        {
            var foot = new Foot { Works = false };
            foot.Show(Snapshot() with { GoBackTo = "2026.9.2" });

            foot.Press(foot.ButtonWith("Go back to 2026.9.2")!);
            foot.Press(foot.ButtonWith("Go back now")!);

            var line = foot.LineWith("Could not go back to 2026.9.2");
            Assert.NotNull(line);
            Assert.Same(Ui.T.DangerBrush, line.Foreground);
            Assert.NotNull(foot.ButtonWith("Go back to 2026.9.2"));
            foot.Window.Close();
        });
    }
}
