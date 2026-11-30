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
/// The hand's one rule on the desktop pop-up window: with the plain hand the pop-up and its buttons
/// take clicks, with the slashed hand everything passes through but the edit bar.
/// </summary>
public class DesktopNotifyClicksTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WithThePlainHandACardsButtonsTakeClicks(bool editMode, bool locked)
    {
        var clicks = new DesktopNotifyClicks(ClickThrough: false, editMode, locked, AskUp: true);

        Assert.True(clicks.ButtonsAnswer);
        Assert.True(clicks.IsPart(overBar: false, overCards: true));

        // Over a card: the whole window answers, or only its parts do and the cards are one.
        Assert.True(clicks.TakesClicks(overPart: true));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WithTheSlashedHandACardsButtonsLetAClickThrough(bool editMode, bool locked)
    {
        var clicks = new DesktopNotifyClicks(ClickThrough: true, editMode, locked, AskUp: true);

        Assert.False(clicks.ButtonsAnswer);

        var overPart = clicks.IsPart(overBar: false, overCards: true);
        Assert.False(overPart);
        Assert.False(clicks.TakesClicks(overPart));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TheEditBarTakesClicksWithEitherHand(bool clickThrough, bool locked)
    {
        var clicks = new DesktopNotifyClicks(clickThrough, EditMode: true, locked, AskUp: false);

        Assert.True(clicks.TakesClicks(clicks.IsPart(overBar: true, overCards: false)));
    }

    /// <summary>
    /// The window itself asks the record: a press on its Yes button is answered with the plain hand
    /// and not with the slashed one. What Windows then does with the click is not checked here.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APressOnTheWindowsButtonIsAnsweredOnlyWithThePlainHand(bool clickThrough)
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = new DesktopNotifyWindow();
            var answers = new List<(string Id, bool Yes)>();
            window.PopUpAnswered += (id, yes) => answers.Add((id, yes));
            window.Apply(DesktopNotifySettings.Default with { ClickThrough = clickThrough });
            window.Update(new NotificationScreen(
            [
                new PopUp("ask:test", "Heading", "Body", null, PopUpTone.Problem, Ask: new PopUpAsk("Yes", "No")),
            ]));
            Dispatcher.UIThread.RunJobs();

            var button = Assert.Single(
                OverlayTargets.Find(window),
                placed => placed.Target is OverlayTarget.AnswerPopUp { Yes: true }).Bounds.Center;
            window.MouseDown(button, MouseButton.Left);
            window.MouseUp(button, MouseButton.Left);
            window.Clear();

            (string, bool)[] expected = clickThrough ? [] : [("ask:test", true)];
            Assert.Equal(expected, answers);
        });
    }

    /// <summary>A press on the middle of the bar's lock and hand, where they are drawn, presses that one, with either hand.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheBarsLockAndHandAnswerWithEitherHand(bool clickThrough)
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = new DesktopNotifyWindow { EditMode = true };
            var saved = new List<DesktopNotifySettings>();
            window.SettingsChanged += saved.Add;
            var settings = DesktopNotifySettings.Default with { ClickThrough = clickThrough };
            window.Apply(settings);
            Dispatcher.UIThread.RunJobs();

            foreach (var wanted in new OverlayTarget[] { new OverlayTarget.Lock(), new OverlayTarget.ClickThrough() })
            {
                var at = Assert.Single(OverlayTargets.Find(window), placed => placed.Target == wanted).Bounds.Center;
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }

            window.Clear();

            Assert.Equal([settings with { Locked = !settings.Locked }, settings with { ClickThrough = !clickThrough }], saved);
        });
    }

    /// <summary>
    /// The window looks for the mouse on the bar as soon as the hand changes, so the bar drawn again
    /// has to be laid out by then: a bar with no size is never under the mouse, and a quick second
    /// press would go to the game. The mouse itself is not moved or placed here.
    /// </summary>
    [Fact]
    public void TheBarDrawnAgainIsLaidOutBeforeTheMouseIsLookedFor()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The mouse is only looked for on Windows.");

        AvaloniaTestHost.Run(() =>
        {
            var window = new DesktopNotifyWindow { EditMode = true };
            window.Apply(DesktopNotifySettings.Default);
            Dispatcher.UIThread.RunJobs();

            window.Apply(DesktopNotifySettings.Default with { ClickThrough = true });

            // No jobs run in between: this is the bar as the look at the mouse inside Apply saw it.
            var hand = Assert.Single(
                OverlayTargets.Find(window),
                placed => placed.Target is OverlayTarget.ClickThrough).Bounds;
            window.Clear();

            Assert.True(hand.Width > 0 && hand.Height > 0, $"The hand was {hand}.");
        });
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, true, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, false, false, false)]
    public void TheMouseIsWatchedOnlyWhileThereIsAPartToFind(bool clickThrough, bool editMode, bool locked, bool watched)
        => Assert.Equal(watched, new DesktopNotifyClicks(clickThrough, editMode, locked, AskUp: true).NeedsWatch);

    [Fact]
    public void WithThePlainHandAndNoButtonsAClickGoesToTheGameOutsideEditMode()
        => Assert.False(new DesktopNotifyClicks(ClickThrough: false, EditMode: false, Locked: false, AskUp: false).TakesClicks(overPart: false));
}
