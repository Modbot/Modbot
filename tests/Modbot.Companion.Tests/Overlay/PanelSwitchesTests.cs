using System.Text.Json.Nodes;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.Tests.Overlay;

/// <summary>
/// The lock and the click-through saved with each headset panel, and the notification panel's
/// place when a hand put it somewhere: written, read back, and kept across a restart.
/// </summary>
public class PanelSwitchesTests
{
    [Fact]
    public void TheMainPanelsSwitchesAreWrittenAndReadBack()
    {
        var placement = OverlayPlacement.Default with { Locked = true, ClickThrough = true };

        var read = OverlayPlacement.FromJson(JsonNode.Parse(placement.ToJson().ToJsonString()));

        Assert.True(read.Locked);
        Assert.True(read.ClickThrough);
        Assert.Equal(placement, read);
    }

    [Fact]
    public void AnOlderFileWithNoSwitchesLeavesBothOff()
    {
        var read = OverlayPlacement.FromJson(JsonNode.Parse("""{ "anchor": "head", "width": 0.5 }"""));

        Assert.False(read.Locked);
        Assert.False(read.ClickThrough);
    }

    [Fact]
    public void ANotificationPanelLetGoOnTheHeadIsKeptWhereItWasLeft()
    {
        var letGo = new OverlayPlacement(OverlayAnchor.Head, new OverlayPose(-0.3f, -0.2f, -0.9f, 0.1f, 0f, 0f, 0.995f), 0.5f, Locked: true);

        var settings = NotifyOverlaySettings.Default.WithPlacement(letGo);
        var placed = settings.ToPlacement();

        Assert.NotNull(settings.Placed);
        Assert.Equal(OverlayAnchor.Head, placed.Anchor);
        Assert.Equal(letGo.Offset.X, placed.Offset.X, 4);
        Assert.Equal(letGo.Offset.Y, placed.Offset.Y, 4);
        Assert.Equal(letGo.Offset.Z, placed.Offset.Z, 4);
        Assert.Equal(letGo.Offset.QX, placed.Offset.QX, 4);
        Assert.Equal(letGo.Width, placed.Width, 4);
        Assert.True(placed.Locked);
    }

    [Fact]
    public void WhileItIsCarriedOnlyTheSwitchesAreTaken()
    {
        var carried = new OverlayPlacement(OverlayAnchor.RightHand, new OverlayPose(0f, 0f, -0.4f), 0.5f, ClickThrough: true);

        var settings = NotifyOverlaySettings.Default.WithPlacement(carried);

        Assert.Null(settings.Placed);
        Assert.True(settings.ClickThrough);
        Assert.Equal(NotifyOverlaySettings.Default.Width, settings.Width);
    }

    [Theory]
    [InlineData(ScreenSpot.TopLeft, false)]
    [InlineData(ScreenSpot.TopMiddle, false)]
    [InlineData(ScreenSpot.TopRight, false)]
    [InlineData(ScreenSpot.BottomLeft, true)]
    [InlineData(ScreenSpot.BottomMiddle, true)]
    [InlineData(ScreenSpot.BottomRight, true)]
    public void PopUpsKeepToTheFootOfTheirBoxOnABottomSpotUnlessPlacedByHand(ScreenSpot spot, bool bottom)
    {
        var settings = NotifyOverlaySettings.Default with { Spot = spot };

        Assert.Equal(bottom, settings.KeepsToBottom);

        var letGo = new OverlayPlacement(OverlayAnchor.Head, new OverlayPose(0.3f, 0f, -0.9f), 0.5f);
        Assert.False(settings.WithPlacement(letGo).KeepsToBottom);
    }

    [Fact]
    public void ASwitchPressedOnAPanelOnItsSpotDoesNotCountAsPlacingIt()
    {
        var settings = NotifyOverlaySettings.Default with { Spot = ScreenSpot.BottomMiddle };

        var locked = settings.WithPlacement(settings.ToPlacement() with { Locked = true });

        Assert.Null(locked.Placed);
        Assert.True(locked.Locked);
        Assert.True(locked.KeepsToBottom);
    }

    [Fact]
    public void APanelSentBackToItsSpotIsOnTheSpotAgain()
    {
        var spot = NotifyOverlaySettings.Default with { Spot = ScreenSpot.BottomRight };
        var moved = spot.WithPlacement(new OverlayPlacement(OverlayAnchor.Head, new OverlayPose(0.3f, 0f, -0.9f), 0.5f));

        var home = moved.WithPlacement(moved.SpotPlacement());

        Assert.NotNull(moved.Placed);
        Assert.Null(home.Placed);
        Assert.True(home.KeepsToBottom);
    }

    [Theory]
    [InlineData(1.6f, 1f)]
    [InlineData(1f, 1.6f)]
    public void AResizeOfTheLongerSideKeepsABottomSpotsCardsAtTheBottom(float wide, float tall)
    {
        var start = NotifyOverlaySettings.Default with { Spot = ScreenSpot.BottomLeft };
        var corner = Resized(start.ToPlacement(), wide, tall);

        var resized = start.WithPlacement(corner);

        Assert.Null(resized.Placed);
        Assert.True(resized.KeepsToBottom);
        AssertSamePlace(corner, resized.ToPlacement());
        Assert.Equal(start.Distance, resized.Distance);

        var read = NotifyOverlaySettings.FromJson(JsonNode.Parse(resized.ToJson().ToJsonString()));

        Assert.True(read.KeepsToBottom);
        Assert.Equal(resized.ToPlacement(), read.ToPlacement());
    }

    [Fact]
    public void AResizeOfTheShorterSideMovesNothing()
    {
        var start = NotifyOverlaySettings.Default with { Spot = ScreenSpot.BottomMiddle };
        var tall = start.WithPlacement(Resized(start.ToPlacement(), 1f, 1.8f));
        var corner = Resized(tall.ToPlacement(), 1.4f, 1.8f);

        var wider = tall.WithPlacement(corner);

        Assert.Null(wider.Placed);
        Assert.True(wider.KeepsToBottom);
        Assert.Equal(tall.ResizeAcross, wider.ResizeAcross);
        Assert.Equal(tall.ResizeDown, wider.ResizeDown);
        AssertSamePlace(tall.ToPlacement(), wider.ToPlacement());

        var read = NotifyOverlaySettings.FromJson(JsonNode.Parse(wider.ToJson().ToJsonString()));

        Assert.Equal(wider.ToPlacement(), read.ToPlacement());
    }

    [Theory]
    [InlineData(40)]
    [InlineData(5000)]
    public void ADragOfTheCornerInSmallStepsNeverCountsAsAMove(int steps)
    {
        // With 5000 steps one step moves the middle by less than can be told from not moving.
        var start = NotifyOverlaySettings.Default with { Spot = ScreenSpot.BottomRight, Across = 0.1f, Down = -0.05f };
        var settings = start;
        var held = start.ToPlacement();

        for (var step = 1; step <= steps; step++)
        {
            held = Resized(held, 1f, 1f + (step / (float)steps));
            settings = settings.WithPlacement(held);

            Assert.Null(settings.Placed);
            AssertSamePlace(held, settings.ToPlacement(), within: 0.0002f);
        }

        for (var step = steps - 1; step >= 0; step--)
        {
            held = Resized(held, 1f, 1f + (step / (float)steps));
            settings = settings.WithPlacement(held);

            Assert.Null(settings.Placed);
        }

        // Looser here: thousands of small sums on the held panel do not come back to the exact number.
        AssertSamePlace(start.ToPlacement(), settings.ToPlacement(), within: 0.0005f);
        Assert.True(settings.KeepsToBottom);
    }

    [Fact]
    public void AResizedPanelThatIsThenMovedIsMovedAndStaysMovedWhenResizedAgain()
    {
        var start = NotifyOverlaySettings.Default with { Spot = ScreenSpot.BottomRight };
        var resized = start.WithPlacement(Resized(start.ToPlacement(), 1f, 1.5f));
        var held = resized.ToPlacement();

        var moved = resized.WithPlacement(held with { Offset = held.Offset with { X = held.Offset.X - 0.2f } });
        var again = moved.WithPlacement(Resized(moved.ToPlacement(), 1f, 1.9f));

        foreach (var settings in new[] { moved, again })
        {
            Assert.NotNull(settings.Placed);
            Assert.False(settings.KeepsToBottom);
            Assert.Equal(0f, settings.ResizeAcross);
            Assert.Equal(0f, settings.ResizeDown);
        }
    }

    [Fact]
    public void TwoGripsHomeAndChoosingASpotUndoWhatAResizeMoved()
    {
        var chosen = CompanionSettings.Default.WithPopUpSpot(ScreenSpot.BottomMiddle);
        var resized = chosen.NotifyOverlay.WithPlacement(Resized(chosen.NotifyOverlay.ToPlacement(), 1f, 1.5f));
        Assert.NotEqual(0f, resized.ResizeAcross);
        Assert.NotEqual(0f, resized.ResizeDown);

        var home = resized.WithPlacement(resized.SpotPlacement());
        var picked = (chosen with { NotifyOverlay = resized }).WithPopUpSpot(ScreenSpot.BottomMiddle).NotifyOverlay;

        foreach (var settings in new[] { home, picked })
        {
            Assert.Null(settings.Placed);
            Assert.Equal(0f, settings.ResizeAcross);
            Assert.Equal(0f, settings.ResizeDown);
            Assert.True(settings.KeepsToBottom);
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void ASavedPlaceThatIsOnlyTheSpotCountsAsOnTheSpotOnceLoaded(float ahead)
    {
        // What an earlier build wrote when the lock or the hand was pressed.
        var spot = NotifyOverlaySettings.Default with { Spot = ScreenSpot.BottomRight, Distance = ahead };
        var old = SavedOnItsSpot(spot);
        var shared = SharedOverlaySettings.Default with { PopUpSpot = ScreenSpot.BottomRight };
        var file = NotifyOverlaySettings.FromJson(JsonNode.Parse(old.ToJson().ToJsonString()));

        var loaded = shared.Feed(file);

        Assert.Null(loaded.Placed);
        Assert.True(loaded.KeepsToBottom);
        Assert.Equal(ahead, loaded.Distance, 4);
        AssertSamePlace(old.ToPlacement(), loaded.ToPlacement());
        Assert.Null(loaded.ToJson()["placed"]);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void TwoGripsHomeClearASavedPlaceThatIsOnlyTheSpot(float ahead)
    {
        var old = SavedOnItsSpot(NotifyOverlaySettings.Default with { Spot = ScreenSpot.BottomRight, Distance = ahead });

        var home = old.WithPlacement(old.SpotPlacement());

        Assert.Null(home.Placed);
        Assert.True(home.KeepsToBottom);
        Assert.Equal(NotifyOverlaySettings.DefaultDistance, home.Distance);
    }

    /// <summary>The spot saved as a place put by hand, with the distance saved as how far away that is.</summary>
    private static NotifyOverlaySettings SavedOnItsSpot(NotifyOverlaySettings spot)
    {
        var pose = spot.ToPlacement().Offset;
        var away = MathF.Sqrt((pose.X * pose.X) + (pose.Y * pose.Y) + (pose.Z * pose.Z));

        return spot with { Placed = pose, Distance = away };
    }

    /// <summary>
    /// A placement as the resize corner leaves it: the top left stays put, so the middle of a panel
    /// facing straight ahead moves right and down by half of what its side grew.
    /// </summary>
    private static OverlayPlacement Resized(OverlayPlacement placement, float wide, float tall)
    {
        var grown = placement with { Wide = wide, Tall = tall };
        var half = (grown.Side - placement.Side) / 2f;

        return grown with { Offset = placement.Offset with { X = placement.Offset.X + half, Y = placement.Offset.Y - half } };
    }

    private static void AssertSamePlace(OverlayPlacement expected, OverlayPlacement actual, float within = 0.0001f)
    {
        Assert.InRange(actual.Offset.X - expected.Offset.X, -within, within);
        Assert.InRange(actual.Offset.Y - expected.Offset.Y, -within, within);
        Assert.InRange(actual.Offset.Z - expected.Offset.Z, -within, within);
        Assert.InRange(actual.Side - expected.Side, -within, within);
    }

    [Fact]
    public void TheDistanceSlidesAPlacedPanelAlongTheLineFromTheHead()
    {
        var letGo = new OverlayPlacement(OverlayAnchor.Head, new OverlayPose(0.3f, 0f, -0.4f), 0.4f);
        var settings = NotifyOverlaySettings.Default.WithPlacement(letGo);

        Assert.Equal(0.5f, settings.Distance, 4);

        var further = (settings with { Distance = 1f }).ToPlacement();

        Assert.Equal(0.6f, further.Offset.X, 4);
        Assert.Equal(-0.8f, further.Offset.Z, 4);
    }

    [Fact]
    public void ThePlacedPanelIsWrittenAndReadBack()
    {
        var letGo = new OverlayPlacement(OverlayAnchor.Head, new OverlayPose(-0.3f, -0.2f, -0.9f, 0.1f, 0f, 0f, 0.995f), 0.5f, Locked: true, ClickThrough: true);
        var settings = NotifyOverlaySettings.Default.WithPlacement(letGo);

        var read = NotifyOverlaySettings.FromJson(JsonNode.Parse(settings.ToJson().ToJsonString()));

        Assert.Equal(settings, read);
    }

    [Fact]
    public void ChoosingASpotAgainPutsItBackOnTheSpot()
    {
        var letGo = new OverlayPlacement(OverlayAnchor.Head, new OverlayPose(-0.3f, -0.2f, -0.9f), 0.5f);
        var placed = NotifyOverlaySettings.Default.WithPlacement(letGo);

        var onSpot = (placed with { Spot = ScreenSpot.BottomLeft, Placed = null }).ToPlacement();

        Assert.True(onSpot.Offset.X < 0f);
        Assert.True(onSpot.Offset.Y < 0f);
        Assert.Equal(0f, onSpot.Offset.QX);
    }

    [Fact]
    public void ThePopUpsKeepTheirSizeNowThatTheBarIsUnderThem()
    {
        // The width a moderator set is the pop-ups' box; the panel is a little wider for the bar,
        // so the pop-ups themselves are drawn as big as they were before there was one.
        var placement = NotifyOverlaySettings.Default.ToPlacement();

        Assert.Equal(NotifyOverlaySettings.DefaultWidth * NotifyOverlaySettings.PanelPerBox, placement.Width, 4);
        Assert.Equal(
            NotifyOverlaySettings.DefaultWidth,
            placement.Width * NotifyOverlaySettings.BoxPixels / NotifyOverlaySettings.PanelPixels,
            4);
    }

    [Fact]
    public void AnUnreadablePlacedPoseIsNoPlaceAtAll()
    {
        var read = NotifyOverlaySettings.FromJson(JsonNode.Parse("""{ "placed": { "x": "left" } }"""));

        Assert.Null(read.Placed);
        Assert.False(read.Locked);
    }
}
