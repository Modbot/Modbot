using Avalonia.LogicalTree;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;
using Modbot.Core.Users;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Views;

namespace Modbot.Overlay.Tests.Views;

/// <summary>
/// What the notification overlay draws, and — more importantly — what it does not. It sits in the
/// corner of a moderator's eye for their whole session, so an empty stack has to come out as
/// nothing at all rather than as a faint dark square.
/// </summary>
public class NotificationViewTests
{
    private const int Size = 160;

    private static byte[] Render(NotificationScreen screen) => AvaloniaTestHost.Run(() =>
    {
        using var renderer = new AvaloniaFrameRenderer(Size, Size);
        return renderer.Render(NotificationView.Build(screen)).ToArray();
    });

    private static PopUp Flagged(string id = "a1") =>
        new(id, "Cat Lounge", "Rin", "kicked before", PopUpTone.Flagged);

    [Fact]
    public void AnEmptyStackDrawsNothingAtAll()
    {
        var pixels = Render(NotificationScreen.Empty);

        Assert.Equal(Size * Size * 4, pixels.Length);
        Assert.True(pixels.All(b => b == 0), "An empty notification overlay must be fully transparent.");
    }

    [Fact]
    public void APopUpDrawsSomething()
    {
        var pixels = Render(new NotificationScreen([Flagged()]));

        Assert.Contains(pixels, b => b != 0);
    }

    [Fact]
    public void EveryToneDrawsWithoutThrowing()
    {
        foreach (var tone in Enum.GetValues<PopUpTone>())
        {
            var pixels = Render(new NotificationScreen(
                [new PopUp("p", "Modbot", "Something happened", "and here is a little more", tone)]));

            Assert.Contains(pixels, b => b != 0);
        }
    }

    [Fact]
    public void AJoinCardWithARankAndTheMarkDrawsOnTheHeadsetAndOnAMonitor()
    {
        var joined = new PopUp("joined:usr_rin", "Joined", "Rin", null, PopUpTone.Plain, TrustRank.TrustedUser, EighteenPlus: true);
        var plain = new PopUp("joined:usr_rin", "Joined", "Rin", null, PopUpTone.Plain);

        foreach (var scale in new[] { 1, NotificationView.DesktopScale })
        {
            var (marked, bare) = AvaloniaTestHost.Run(() =>
            {
                using var renderer = new AvaloniaFrameRenderer(Size, Size);
                var one = renderer.Render(NotificationView.Build(new NotificationScreen([joined]), OverlayLook.Headset, scale)).ToArray();
                var two = renderer.Render(NotificationView.Build(new NotificationScreen([plain]), OverlayLook.Headset, scale)).ToArray();
                return (one, two);
            });

            // The rank's dot and the chip are drawn: the card is not the bare one.
            Assert.False(marked.SequenceEqual(bare));
        }
    }

    [Theory]
    [InlineData(TrustRank.KnownUser)]
    [InlineData(TrustRank.TrustedUser)]
    public void APopUpShowsARankAsOnlyItsColouredDotInBothSetsOfColours(TrustRank rank)
    {
        var screen = new NotificationScreen(
            [new PopUp("joined:usr_rin", "Joined", "Rin", null, PopUpTone.Plain, rank, SubjectId: "usr_rin")]);
        var colour = Avalonia.Media.Color.Parse(TrustRanks.Colour(rank));

        foreach (var look in new[] { OverlayLook.Headset, VRChatLook() })
        {
            var (dots, pilled, texts) = AvaloniaTestHost.Run(() =>
            {
                var root = NotificationView.Build(screen, look);
                root.Measure(new Avalonia.Size(340, double.PositiveInfinity));
                root.Arrange(new Avalonia.Rect(root.DesiredSize));

                var found = root.GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>()
                    .Where(e => e.Fill is Avalonia.Media.ISolidColorBrush brush && brush.Color == colour)
                    .ToList();

                // Spelled out in full: VRChatLook on its own is this class's helper below.
                var inPill = found.Count(e => e.Parent is Avalonia.Controls.Grid { Parent: Avalonia.Controls.Border pill }
                    && ReferenceEquals(pill.Background, Modbot.Overlay.Views.VRChatLook.PillGround));
                var words = root.GetLogicalDescendants().OfType<Avalonia.Controls.TextBlock>().Select(t => t.Text).ToList();
                return (found.Count, inPill, words);
            });

            Assert.Equal(1, dots);
            Assert.Equal(1, pilled);
            Assert.DoesNotContain(TrustRanks.Name(rank), texts);
        }
    }

    [Theory]
    [InlineData("left:usr_rin", "Left", null, PopUpTone.Plain)]
    [InlineData("changed avatar:usr_rin", "Changed avatar", "Tall Cat", PopUpTone.Plain)]
    [InlineData("alert:a1", "Flagged user joined", "kicked before", PopUpTone.Flagged)]
    public void EveryCardAboutAPersonDrawsItsMarks(string id, string heading, string? detail, PopUpTone tone)
    {
        var marked = new PopUp(id, heading, "Rin", detail, tone, TrustRank.KnownUser, EighteenPlus: true, SubjectId: "usr_rin");
        var bare = marked with { Rank = null, EighteenPlus = false };

        foreach (var scale in new[] { 1, NotificationView.DesktopScale })
        {
            var (withMarks, without) = AvaloniaTestHost.Run(() =>
            {
                using var renderer = new AvaloniaFrameRenderer(Size, Size);
                var one = renderer.Render(NotificationView.Build(new NotificationScreen([marked]), OverlayLook.Headset, scale)).ToArray();
                var two = renderer.Render(NotificationView.Build(new NotificationScreen([bare]), OverlayLook.Headset, scale)).ToArray();
                return (one, two);
            });

            Assert.False(withMarks.SequenceEqual(without));
        }
    }

    [Fact]
    public void TwoCardsDifferingOnlyInTheirMarksDoNotLookTheSame()
    {
        // A rank filled in while the card is up has to be drawn.
        var bare = new NotificationScreen([new PopUp("joined:usr_rin", "Joined", "Rin", null, PopUpTone.Plain)]);
        var ranked = new NotificationScreen([new PopUp("joined:usr_rin", "Joined", "Rin", null, PopUpTone.Plain, TrustRank.User)]);

        Assert.False(bare.LooksTheSameAs(ranked));
    }

    [Fact]
    public void ANameMadeOfNewlinesCannotPushTheRestOffThePanel()
    {
        // Display names are arbitrary user-controlled text. One line each, trimmed, or a name
        // built out of newlines would shove the pop-ups out of the headset's view.
        var hostile = new PopUp("p", "Cat Lounge", new string('\n', 40) + "pushed", "detail", PopUpTone.Flagged);

        var pixels = Render(new NotificationScreen([hostile, Flagged("a2")]));

        Assert.Equal(Size * Size * 4, pixels.Length);
        Assert.Contains(pixels, b => b != 0);
    }

    [Fact]
    public void TwoScreensWithTheSamePopUpsLookTheSame()
    {
        var one = new NotificationScreen([Flagged(), Flagged("a2")]);
        var two = new NotificationScreen([Flagged(), Flagged("a2")]);

        Assert.True(one.LooksTheSameAs(two));
        Assert.False(one.LooksTheSameAs(new NotificationScreen([Flagged("a2"), Flagged()])));
        Assert.False(one.LooksTheSameAs(NotificationScreen.Empty));
    }

    private static OverlayLook VRChatLook() => OverlayLook.FromColours(new OverlayColours(
        Panel: new PaletteColour(0x18, 0x12, 0x24),
        Bar: new PaletteColour(0x10, 0x0C, 0x1A),
        Button: new PaletteColour(0x2A, 0x20, 0x44),
        Border: new PaletteColour(0x38, 0x2C, 0x5A),
        Hover: new PaletteColour(0x30, 0x26, 0x4E),
        Selected: new PaletteColour(0x50, 0x3A, 0x90),
        SelectedBorder: new PaletteColour(0x80, 0x60, 0xE0),
        SelectedText: new PaletteColour(0xF5, 0xF5, 0xF5),
        Icon: new PaletteColour(0xA0, 0x90, 0xD0),
        Text: new PaletteColour(0xF0, 0xF0, 0xF8),
        Subtext: new PaletteColour(0xB0, 0xA8, 0xC8)));

    private static byte[] RenderLook(NotificationScreen screen, OverlayLook look, double scale = 1) => AvaloniaTestHost.Run(() =>
    {
        using var renderer = new AvaloniaFrameRenderer(Size, Size);
        return renderer.Render(NotificationView.Build(screen, look, scale)).ToArray();
    });

    [Fact]
    public void WithNoLookGivenThePopUpsAreInModbotColours()
    {
        var screen = new NotificationScreen([Flagged()]);

        Assert.True(Render(screen).SequenceEqual(RenderLook(screen, OverlayLook.Headset)));
    }

    [Fact]
    public void VRChatsLookDrawsTheCardsInItsOwnColours()
    {
        var screen = new NotificationScreen([Flagged()]);

        var modbot = RenderLook(screen, OverlayLook.Headset);
        var vrchat = RenderLook(screen, VRChatLook());

        Assert.Contains(vrchat, b => b != 0);
        Assert.False(modbot.SequenceEqual(vrchat));
    }

    [Fact]
    public void AnEmptyStackDrawsNothingInVRChatsLookEither()
    {
        var pixels = RenderLook(NotificationScreen.Empty, VRChatLook(), NotificationView.DesktopScale);

        Assert.True(pixels.All(b => b == 0), "An empty notification overlay must be fully transparent.");
    }

    [Fact]
    public void ADesktopPopUpInVRChatsLookIsDrawnSmallerThanItIsLaidOut()
    {
        var screen = new NotificationScreen([Flagged()]);

        var (laidOut, drawn) = AvaloniaTestHost.Run(() =>
        {
            var plain = NotificationView.Build(screen, VRChatLook());
            var smaller = NotificationView.Build(screen, VRChatLook(), NotificationView.DesktopScale);
            plain.Measure(new Avalonia.Size(340, double.PositiveInfinity));
            smaller.Measure(new Avalonia.Size(340, double.PositiveInfinity));
            return (plain.DesiredSize.Height, smaller.DesiredSize.Height);
        });

        Assert.True(drawn < laidOut);
    }

    private static PopUp Asking() => new(
        UpdatePrompt.CardId, "Modbot", "Update 2026.10.3 is ready", null, PopUpTone.Plain,
        Ask: new PopUpAsk(UpdatePrompt.UpdateWords, UpdatePrompt.LaterWords));

    [Fact]
    public void ACardsHeadingIsDrawnSmallerThanItsOtherSmallLine()
    {
        var sizes = AvaloniaTestHost.Run(() => NotificationView.Build(new NotificationScreen([Flagged()]))
            .GetLogicalDescendants()
            .OfType<Avalonia.Controls.TextBlock>()
            .ToDictionary(t => t.Text!, t => t.FontSize));

        Assert.Equal(13, sizes["Cat Lounge"]);
        Assert.Equal(15, sizes["kicked before"]);
    }

    [Fact]
    public void ACardThatOnlyTellsHasNothingToTap()
    {
        var targets = AvaloniaTestHost.Run(() =>
        {
            var root = NotificationView.Build(new NotificationScreen([Flagged()]));
            root.Measure(new Avalonia.Size(Size, double.PositiveInfinity));
            root.Arrange(new Avalonia.Rect(root.DesiredSize));
            return OverlayTargets.Find(root);
        });

        Assert.Empty(targets);
    }

    [Fact]
    public void TheUpdatePromptHasAnUpdateButtonAndALaterButtonToTap()
    {
        foreach (var look in new[] { OverlayLook.Headset, VRChatLook() })
        {
            var targets = AvaloniaTestHost.Run(() =>
            {
                var root = NotificationView.Build(new NotificationScreen([Asking()]), look);
                root.Measure(new Avalonia.Size(340, double.PositiveInfinity));
                root.Arrange(new Avalonia.Rect(root.DesiredSize));
                return OverlayTargets.Find(root).Select(t => t.Target).ToList();
            });

            Assert.Equal(
                [new OverlayTarget.AnswerPopUp(UpdatePrompt.CardId, true), new OverlayTarget.AnswerPopUp(UpdatePrompt.CardId, false)],
                targets);
        }
    }

    [Fact]
    public void TheUpdatePromptDrawsOnAMonitorToo()
    {
        var pixels = RenderLook(new NotificationScreen([Asking()]), VRChatLook(), NotificationView.DesktopScale);

        Assert.Contains(pixels, b => b != 0);
    }
}
