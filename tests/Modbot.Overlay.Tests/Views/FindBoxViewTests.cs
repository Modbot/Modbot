using Avalonia.Controls;
using Avalonia.LogicalTree;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Views;

namespace Modbot.Overlay.Tests.Views;

/// <summary>
/// The Find box under the tabs: a button when shut, and the box, the microphone, the cross and the
/// people found when open.
/// </summary>
public class FindBoxViewTests
{
    private const int Size = 512;

    private static OverlayScreen Screen(FindBox? find, OverlayPage page = OverlayPage.Instance) => new(
        "Cat Lounge",
        new Cached<InstanceContext>(
            new InstanceContext("39911", [new RosterMember("usr_rin", "Rin", RosterStanding.Ordinary, 0, [])]),
            Freshness.Fresh,
            TimeSpan.Zero),
        Freshness.Fresh,
        Page: page,
        Find: find);

    private static FoundPerson Rina => new("usr_rina", "Rina");

    private static IReadOnlyList<string?> Texts(OverlayScreen screen) => AvaloniaTestHost.Run<IReadOnlyList<string?>>(() =>
        [.. OverlayView.Build(screen).GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text)]);

    private static IReadOnlyList<OverlayTarget> Targets(OverlayScreen screen) => AvaloniaTestHost.Run(() =>
    {
        using var renderer = new AvaloniaFrameRenderer(Size, Size);
        var root = OverlayView.Build(screen);
        renderer.Render(root);
        return (IReadOnlyList<OverlayTarget>)[.. OverlayTargets.Find(root).Select(t => t.Target)];
    });

    [Fact]
    public void ShutItIsOneFindButtonAndNothingElse()
    {
        var targets = Targets(Screen(new FindBox(false, "", [], false)));

        Assert.Contains(targets, t => t is OverlayTarget.FindToggle);
        Assert.DoesNotContain(targets, t => t is OverlayTarget.TypeFind or OverlayTarget.FindClear);
    }

    [Fact]
    public void OpenAndEmptyItShowsTheBoxButNoCrossAndNoAnswer()
    {
        var screen = Screen(new FindBox(true, "", [], false));
        var targets = Targets(screen);
        var texts = Texts(screen);

        Assert.Contains(targets, t => t is OverlayTarget.TypeFind { Text: "" });
        Assert.DoesNotContain(targets, t => t is OverlayTarget.FindClear);
        Assert.DoesNotContain("No matches", texts);
        Assert.DoesNotContain("Searching", texts);
    }

    [Fact]
    public void TypedItShowsTheCrossAndEachMatchAsARowThatOpensTheCard()
    {
        var screen = Screen(new FindBox(true, "ri", [Rina], true));
        var targets = Targets(screen);

        Assert.Contains(targets, t => t is OverlayTarget.TypeFind { Text: "ri" });
        Assert.Contains(targets, t => t is OverlayTarget.FindClear);
        Assert.Contains(targets, t => t is OverlayTarget.Person { SubjectId: "usr_rina" });
        Assert.Contains("Rina", Texts(screen));
    }

    [Fact]
    public void WithNoMatchesItSaysSearchingUntilTheServerHasAnswered()
    {
        Assert.Contains("Searching", Texts(Screen(new FindBox(true, "zz", [], false))));
        Assert.DoesNotContain("No matches", Texts(Screen(new FindBox(true, "zz", [], false))));

        Assert.Contains("No matches", Texts(Screen(new FindBox(true, "zz", [], true))));
        Assert.DoesNotContain("Searching", Texts(Screen(new FindBox(true, "zz", [], true))));
    }

    [Fact]
    public void TheMicrophoneIsThereOnlyWhenTheScreenCarriesOne()
    {
        var without = Targets(Screen(new FindBox(true, "", [], false)));
        var with = Targets(Screen(new FindBox(true, "", [], false, new ChatMicScreen(DictateState.Idle))));

        Assert.DoesNotContain(without, t => t is OverlayTarget.FindSpeak);
        Assert.Contains(with, t => t is OverlayTarget.FindSpeak);
    }

    [Fact]
    public void TheBoxIsOnTheScreensThatShowPeopleAndNotOnTheWrist()
    {
        foreach (var page in new[] { OverlayPage.Instance, OverlayPage.Events, OverlayPage.Person })
            Assert.Contains(Targets(Screen(new FindBox(false, "", [], false), page)), t => t is OverlayTarget.FindToggle);

        Assert.DoesNotContain(Targets(Screen(new FindBox(false, "", [], false), OverlayPage.Wrist)), t => t is OverlayTarget.FindToggle);
    }

    [Fact]
    public void AbsentOrShutTheBoxLooksTheSameButOpenItDoesNot()
    {
        Assert.False(Screen(null).LooksTheSameAs(Screen(new FindBox(true, "", [], false))));
        Assert.True(Screen(null).LooksTheSameAs(Screen(new FindBox(false, "", [], false))));
    }

    [Fact]
    public void ScreensLookTheSameUntilWhatTheBoxShowsChanges()
    {
        var typed = Screen(new FindBox(true, "ri", [Rina], false));

        Assert.True(typed.LooksTheSameAs(Screen(new FindBox(true, "ri", [Rina], false))));
        Assert.False(typed.LooksTheSameAs(Screen(new FindBox(true, "rin", [Rina], false))));
        Assert.False(typed.LooksTheSameAs(Screen(new FindBox(true, "ri", [], false))));
        Assert.False(typed.LooksTheSameAs(Screen(new FindBox(true, "ri", [Rina], true))));
        Assert.False(typed.LooksTheSameAs(Screen(new FindBox(false, "ri", [Rina], false))));
    }

    [Fact]
    public void TheMeterLevelAloneDoesNotRedrawThePanel()
    {
        var quiet = Screen(new FindBox(true, "", [], false, new ChatMicScreen(DictateState.Listening, Level: 10)));
        var loud = Screen(new FindBox(true, "", [], false, new ChatMicScreen(DictateState.Listening, Level: 90)));
        var finished = Screen(new FindBox(true, "", [], false, new ChatMicScreen(DictateState.Idle)));

        Assert.True(quiet.LooksTheSameAs(loud));
        Assert.False(quiet.LooksTheSameAs(finished));
    }
}
