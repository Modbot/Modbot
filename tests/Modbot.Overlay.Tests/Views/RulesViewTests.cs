using Avalonia;
using Avalonia.Controls;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Views;

namespace Modbot.Overlay.Tests.Views;

/// <summary>
/// The Rules tab drawn whole, as the headset panel and the desktop window draw it: every rule is a row
/// that can be tapped, and an open rule has its card, Back and Put in chat, and scrolls when it is long.
/// </summary>
public class RulesViewTests
{
    private const double PanelWidth = 520;
    private const double PanelHeight = 720;

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 20, 0, 0, TimeSpan.Zero);

    private static readonly RuleItem[] Rules =
    [
        new(Guid.Parse("11111111-1111-1111-1111-111111111111"), 1, "Be kind", "Treat everyone with kindness."),
        new(Guid.Parse("22222222-2222-2222-2222-222222222222"), 2, "No spam", "Do not flood the chat."),
        new(Guid.Parse("33333333-3333-3333-3333-333333333333"), 3, "Stay on topic", "Keep to the subject of the channel."),
    ];

    private static OverlayScreen Screen(OverlayPage page, RuleItem? open = null) => new(
        "Cat Lounge",
        new Cached<InstanceContext>(new InstanceContext("39911", []), Freshness.Fresh, TimeSpan.Zero),
        Freshness.Fresh,
        Page: page,
        ScrollOffset: 0,
        Rules: Rules,
        OpenRule: open,
        Now: Now);

    private static OverlayLook VRChatLook()
    {
        static PaletteColour c(byte r, byte g, byte b) => new(r, g, b);

        return OverlayLook.FromColours(new OverlayColours(
            Panel: c(0x18, 0x12, 0x24),
            Bar: c(0x10, 0x0C, 0x1A),
            Button: c(0x2A, 0x20, 0x44),
            Border: c(0x38, 0x2C, 0x5A),
            Hover: c(0x30, 0x26, 0x4E),
            Selected: c(0x50, 0x3A, 0x90),
            SelectedBorder: c(0x80, 0x60, 0xE0),
            SelectedText: c(0xF5, 0xF5, 0xF5),
            Icon: c(0xA0, 0x90, 0xD0),
            Text: c(0xF0, 0xF0, 0xF8),
            Subtext: c(0xB0, 0xA8, 0xC8)));
    }

    private static T Draw<T>(OverlayScreen screen, Func<Control, T> read) => AvaloniaTestHost.Run(() =>
    {
        var root = OverlayView.Build(screen, null, VRChatLook());
        root.Measure(new Size(PanelWidth, PanelHeight));
        root.Arrange(new Rect(0, 0, PanelWidth, PanelHeight));
        return read(root);
    });

    [Fact]
    public void EveryRuleInTheListIsARowThatCanBeTapped()
    {
        var tapped = Draw(
            Screen(OverlayPage.Rules),
            root => OverlayTargets.Find(root).Select(placed => placed.Target).OfType<OverlayTarget.Rule>().Select(rule => rule.RuleId).ToList());

        Assert.Equal(Rules.Select(r => r.Id.ToString()), tapped);
    }

    [Fact]
    public void AnOpenRuleHasItsCardBackAndPutInChat()
    {
        var targets = Draw(
            Screen(OverlayPage.Rule, Rules[0]),
            root => OverlayTargets.Find(root).Select(placed => placed.Target).ToList());

        Assert.Contains(targets, t => t is OverlayTarget.RuleCard);
        Assert.Contains(targets, t => t is OverlayTarget.BackFromRule);
        Assert.Contains(targets, t => t is OverlayTarget.PutRuleInChat);
    }

    [Fact]
    public void ALongRuleScrollsAndIsNotCut()
    {
        var longRule = new RuleItem(Guid.NewGuid(), 4, "A long one", string.Concat(Enumerable.Repeat("word ", 300)).Substring(0, 1500));

        var max = Draw(Screen(OverlayPage.Rule, longRule), OverlayView.MaxScroll);

        Assert.True(max > 0);
    }
}
