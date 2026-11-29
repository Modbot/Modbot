using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Views;

namespace Modbot.Overlay.Tests.Views;

/// <summary>
/// The tabs for choosing which running VRChat client's instance the main panel shows: there with
/// something to choose between, not there without, and on an otherwise idle panel.
/// </summary>
public class InstanceTabsViewTests
{
    private const int Size = 1024;

    private static OverlayScreen Roster(IReadOnlyList<InstanceChoice>? instances) => new(
        "Cat Lounge",
        new Cached<InstanceContext>(
            new InstanceContext("39911", [new RosterMember("usr_jo", "Jo", RosterStanding.Member, 0, [])]),
            Freshness.Fresh,
            TimeSpan.Zero),
        Freshness.Fresh,
        Instances: instances);

    private static IReadOnlyList<InstanceChoice> Choices(int count)
        => [.. Enumerable.Range(0, count).Select(i => new InstanceChoice(
            $"output_log_{i}.txt", $"A world with a name far too long for one tab {i}", i == 0))];

    private static IReadOnlyList<PlacedTarget> Targets(OverlayScreen screen) => AvaloniaTestHost.Run(() =>
    {
        using var renderer = new AvaloniaFrameRenderer(Size, Size);
        var root = OverlayView.BuildForHeadset(screen, null, OverlayLook.Headset, Size);
        renderer.Render(root);
        return OverlayTargets.Find(root);
    });

    private static List<PlacedTarget> Tabs(IReadOnlyList<PlacedTarget> targets)
        => [.. targets.Where(t => t.Target is OverlayTarget.ShowInstance)];

    [Fact]
    public void TwoInstancesGetATabEach()
    {
        var tabs = Tabs(Targets(Roster(Choices(2))));

        Assert.Equal(
            [new OverlayTarget.ShowInstance("output_log_0.txt"), new OverlayTarget.ShowInstance("output_log_1.txt")],
            tabs.Select(t => t.Target));
    }

    [Fact]
    public void WithNothingToChooseBetweenThereAreNoTabs()
        => Assert.Empty(Tabs(Targets(Roster(null))));

    [Fact]
    public void FourTabsWithLongNamesStayInsideThePictureAndOffOneAnother()
    {
        var targets = Targets(Roster(Choices(4)));
        var tabs = Tabs(targets);

        Assert.Equal(4, tabs.Count);
        Assert.All(tabs, tab => Assert.True(tab.Bounds.Left >= 0 && tab.Bounds.Right <= Size));

        var pressed = targets.Where(t => t.Target is OverlayTarget.ShowInstance or OverlayTarget.GoTo).ToList();

        for (var i = 0; i < pressed.Count; i++)
        {
            foreach (var other in pressed.Skip(i + 1))
            {
                var shared = pressed[i].Bounds.Intersect(other.Bounds);
                Assert.True(shared.Width < 1 || shared.Height < 1, $"{pressed[i].Target} is over {other.Target}.");
            }
        }
    }

    [Fact]
    public void AnIdlePanelWithAnotherClientsInstanceDrawsItsTab()
    {
        var idle = OverlayScreen.Idle with { Instances = [new InstanceChoice("output_log_1.txt", "The Park", false)] };

        Assert.True(idle.IsIdle);
        Assert.True(OverlayView.IsFramed(idle));
        Assert.Single(Tabs(Targets(idle)));
    }

    [Fact]
    public void AnIdlePanelWithNothingToChooseBetweenAndTheWristStayAsTheyWere()
    {
        Assert.False(OverlayView.IsFramed(OverlayScreen.Idle));
        Assert.Empty(Tabs(Targets(OverlayScreen.Idle)));

        var wrist = OverlayScreen.Idle with { Page = OverlayPage.Wrist, Instances = Choices(2) };

        Assert.False(wrist.OffersInstancesWhileIdle);
        Assert.Empty(Tabs(Targets(wrist)));
    }
}
