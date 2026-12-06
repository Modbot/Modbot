using Avalonia.Controls;
using Avalonia.LogicalTree;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Views;
using Modbot.Shared.Standing;
using StandingReport = Modbot.Shared.Standing.Standing;

namespace Modbot.Overlay.Tests.Views;

/// <summary>
/// The Standing tab on the main panel: one card per rule with a tick or a cross for each condition,
/// the words of the fix beside a cross, and the roles that were taken.
/// </summary>
public class StandingTabTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 18, 30, 0, TimeSpan.Zero);

    private static OverlayScreen Screen(OverlayPage page, StandingReport? standing) => new(
        "Cat Lounge",
        new Cached<InstanceContext>(new InstanceContext("39911", []), Freshness.Fresh, TimeSpan.Zero),
        Freshness.Fresh,
        Page: page,
        Now: Now,
        Standing: standing);

    private static IReadOnlyList<string?> Texts(OverlayScreen screen) => AvaloniaTestHost.Run<IReadOnlyList<string?>>(
        () => [.. OverlayView.Build(screen, null, AuditLogRowsTests.VRChatLook()).GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text)]);

    private static StandingReport Report() => new(
        [
            new StandingRule(
                "Clipper",
                false,
                [
                    new StandingCondition("Clips on", true, null, null, null, null, null, null),
                    new StandingCondition("Test clip saved", false, "No test clip", "Save a test clip", FixKeys.TestClip, null, null, null),
                ]),
        ],
        [new StandingTaken("g1", "Clipper", "No test clip", Now)]);

    [Fact]
    public void TheStandingTabIsOneOfTheTabs()
    {
        Assert.Contains("Standing", Texts(Screen(OverlayPage.Instance, null)));
    }

    [Fact]
    public void TheStandingTabShowsEachConditionTheFixWordsAndWhatWasTaken()
    {
        var texts = Texts(Screen(OverlayPage.Standing, Report()));

        Assert.Contains("Clipper", texts);
        Assert.Contains("Clips on", texts);
        Assert.Contains("Test clip saved", texts);
        Assert.Contains("Save a test clip", texts);
        Assert.Contains("Taken", texts);
    }

    [Fact]
    public void AMetConditionHasNoFixWords()
    {
        var met = new StandingReport(
            [new StandingRule("Clipper", true, [new StandingCondition("Clips on", true, null, "Turn clips on", null, null, null, null)])],
            []);

        var texts = Texts(Screen(OverlayPage.Standing, met));

        Assert.Contains("Clips on", texts);
        Assert.DoesNotContain("Turn clips on", texts);
    }

    [Fact]
    public void ANewReportMakesTheScreenDifferent()
    {
        Assert.NotEqual(Screen(OverlayPage.Standing, Report()), Screen(OverlayPage.Standing, StandingReport.None));
        Assert.Equal(Screen(OverlayPage.Standing, Report()), Screen(OverlayPage.Standing, Report()));
    }
}
