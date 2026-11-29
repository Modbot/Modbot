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
