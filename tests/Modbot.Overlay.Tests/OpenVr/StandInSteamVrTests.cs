using System.Reflection;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Tests.OpenVr.StandIn;

namespace Modbot.Overlay.Tests.OpenVr;

/// <summary>
/// The real <see cref="OpenVrSession"/> and <see cref="OpenVrOverlayRuntime"/>, through the real
/// function-table calls, against a stand-in for SteamVR: the OpenVR layer that nothing could check
/// without a headset. What passes here is that the right calls, with the right slot numbers and
/// matrices, were made; it is not proof that SteamVR draws the panel where the eyes see it.
/// </summary>
[Collection(OpenVrCollection.Name)]
public class StandInSteamVrTests
{
    private static OpenVrOverlayRuntime RuntimeOn(StandInSteamVr standIn, OverlayKind kind = OverlayKind.Main, OpenVrSession? session = null)
        => new(kind, session: session ?? new OpenVrSession(standIn));

    private static float[] MatrixFor(OverlayPose offset) => StandInSteamVr.Flat(HmdPoses.ToMatrix(Pose.From(offset)));

    [Fact]
    public void TheStandInsTableReachesPastEverySlotTheRuntimeUses()
    {
        var highest = typeof(OverlaySlot)
            .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(field => field.IsLiteral && field.FieldType == typeof(int))
            .Max(field => (int)field.GetRawConstantValue()!);

        Assert.True(StandInSteamVr.OverlaySlots > highest, $"The overlay table has {StandInSteamVr.OverlaySlots} slots; slot {highest} is used.");
    }

    [Fact]
    public void ASecondStandInIsRefusedWhileOneIsLive()
    {
        using var first = new StandInSteamVr();

        Assert.Throws<InvalidOperationException>(() => new StandInSteamVr());
    }

    [Fact]
    public void AttachingKnocksAsABackgroundAppThenAttachesAsAnOverlayAndAsksForTheOverlayInterface()
    {
        using var standIn = new StandInSteamVr();
        standIn.Attach();
        using var runtime = RuntimeOn(standIn);

        var status = runtime.Start();

        Assert.Equal(OverlayRuntimeState.Running, status.State);
        Assert.Equal(
            [
                "IsRuntimeInstalled",
                "Init 3",
                "Shutdown",
                "Init 2",
                "GetGenericInterface FnTable:IVROverlay_028",
            ],
            standIn.Calls.Take(5).ToArray());
        Assert.Empty(standIn.Problems);
        Assert.Equal(0, standIn.UnexpectedCalls);
    }

    [Fact]
    public void WhileSteamVrIsNotRunningTheAnswerIsAStateAndNothingIsMade()
    {
        using var standIn = new StandInSteamVr();
        using var runtime = RuntimeOn(standIn);

        var status = runtime.Start();

        Assert.Equal(OverlayRuntimeState.NotStarted, status.State);
        Assert.Empty(standIn.Overlays);
        Assert.False(standIn.IsInitialised);
        Assert.Empty(standIn.Problems);
    }

    [Fact]
    public void ANoSteamVrPcIsNoRuntime()
    {
        using var standIn = new StandInSteamVr { IsInstalled = false };
        standIn.Attach();
        using var runtime = RuntimeOn(standIn);

        Assert.Equal(OverlayRuntimeState.NoRuntime, runtime.Start().State);
        Assert.Empty(standIn.Overlays);
    }

    [Fact]
    public void ARuntimeThatRefusesOverlaysIsReportedAsRefusedAndHoldsNothing()
    {
        using var standIn = new StandInSteamVr { RefuseOverlayInit = VrInitError.Init_InvalidApplicationType };
        standIn.Attach();
        var session = new OpenVrSession(standIn);
        using var runtime = RuntimeOn(standIn, session: session);

        var status = runtime.Start();

        Assert.Equal(OverlayRuntimeState.Refused, status.State);
        Assert.Equal(VrInitError.Init_InvalidApplicationType, status.Error);
        Assert.Equal(0, session.Users);
    }

    [Fact]
    public void AnOverlaySteamVrWillNotCreateLeavesTheAttachmentLetGo()
    {
        using var standIn = new StandInSteamVr { RefuseToCreateOverlays = true };
        standIn.Attach();
        var session = new OpenVrSession(standIn);
        using var runtime = RuntimeOn(standIn, session: session);

        var status = runtime.Start();

        Assert.Equal(OverlayRuntimeState.Refused, status.State);
        Assert.Equal(0, session.Users);
        Assert.False(standIn.IsInitialised);
        Assert.Empty(standIn.Problems);
    }

    [Theory]
    [InlineData(OverlayKind.Main, 0u)]
    [InlineData(OverlayKind.Notification, 100u)]
    [InlineData(OverlayKind.Button, 50u)]
    [InlineData(OverlayKind.Chat, 75u)]
    public void EachKindIsCreatedUnderItsOwnKeyWithItsSortOrderAndShown(OverlayKind kind, uint sortOrder)
    {
        using var standIn = new StandInSteamVr();
        standIn.Attach();
        using var runtime = RuntimeOn(standIn, kind);

        runtime.Start();

        var overlay = Assert.IsType<StandInOverlay>(standIn.LiveOverlayOf(runtime.Key));
        Assert.Equal(sortOrder, overlay.SortOrder);
        Assert.True(overlay.Visible);
        Assert.Equal(runtime.StartingWidth, overlay.Width);
    }

    [Fact]
    public void ShowAndHideReachTheOverlay()
    {
        using var standIn = new StandInSteamVr();
        standIn.Attach();
        using var runtime = RuntimeOn(standIn);
        runtime.Start();
        var overlay = standIn.LiveOverlayOf(runtime.Key)!;

        runtime.Hide();
        Assert.False(overlay.Visible);

        runtime.Show();
        Assert.True(overlay.Visible);
    }

    [Fact]
    public void SteamVrClosingLetsGoAndALaterAttachMakesTheOverlayAgainWhereItWas()
    {
        using var standIn = new StandInSteamVr();
        standIn.Attach();
        var session = new OpenVrSession(standIn);
        using var runtime = RuntimeOn(standIn, session: session);
        var placement = OverlayPlacement.StraightAhead with { Width = 0.6f, Curve = 0.3f };
        runtime.Start();
        runtime.Place(placement);
        var first = standIn.LiveOverlayOf(runtime.Key)!;

        standIn.SteamVrCloses();
        runtime.Poll();

        Assert.Equal(OverlayRuntimeState.NotStarted, runtime.Status.State);
        Assert.True(first.Destroyed);
        Assert.Equal(0, session.Users);
        Assert.False(standIn.IsInitialised);
        Assert.Equal(OverlayRuntimeState.NotStarted, runtime.Start().State);
        Assert.Null(standIn.LiveOverlayOf(runtime.Key));

        standIn.Attach();
        Assert.Equal(OverlayRuntimeState.Running, runtime.Start().State);

        var second = Assert.IsType<StandInOverlay>(standIn.LiveOverlayOf(runtime.Key));
        Assert.NotEqual(first.Handle, second.Handle);
        Assert.True(second.Visible);
        Assert.Equal(0.6f, second.Width);
        Assert.Equal(0.3f, second.Curve);
        Assert.Equal(MatrixFor(placement.Offset), StandInSteamVr.Flat(second.Transform!.Matrix));
        Assert.Empty(standIn.Problems);
    }

    [Fact]
    public void WhenOneOverlayHearsSteamVrCloseTheOtherDropsItsHandleWithoutDestroyingIt()
    {
        using var standIn = new StandInSteamVr();
        standIn.Attach();
        var session = new OpenVrSession(standIn);
        using var main = RuntimeOn(standIn, OverlayKind.Main, session);
        using var button = RuntimeOn(standIn, OverlayKind.Button, session);
        main.Start();
        button.Start();
        Assert.Equal(2, session.Users);

        standIn.SteamVrCloses();
        main.Poll();
        button.Poll();

        // The button's handle belongs to an attachment that is gone: SteamVR is never asked to
        // destroy it through a table that has been shut down.
        Assert.True(standIn.OverlayOf(main.Key)!.Destroyed);
        Assert.False(standIn.OverlayOf(button.Key)!.Destroyed);
        Assert.Equal(OverlayRuntimeState.NotStarted, button.Status.State);
        Assert.Empty(standIn.Problems);
    }

    [Fact]
    public void DisposingDestroysTheOverlayAndLetsSteamVrGo()
    {
        using var standIn = new StandInSteamVr();
        standIn.Attach();
        var session = new OpenVrSession(standIn);
        var runtime = RuntimeOn(standIn, session: session);
        runtime.Start();

        runtime.Dispose();

        Assert.True(standIn.OverlayOf(runtime.Key)!.Destroyed);
        Assert.Equal(0, session.Users);
        Assert.False(standIn.IsInitialised);
        Assert.Empty(standIn.Problems);
    }

    [Fact]
    public void AHeadPanelIsHungOnTheHeadsetWithItsOffsetAndWidth()
    {
        using var standIn = new StandInSteamVr();
        standIn.Attach();
        using var runtime = RuntimeOn(standIn);
        runtime.Start();
        var placement = new OverlayPlacement(OverlayAnchor.Head, new OverlayPose(0.1f, 0.2f, -0.9f), 0.5f, Curve: 0.25f);

        runtime.Place(placement);

        var overlay = standIn.LiveOverlayOf(runtime.Key)!;
        var transform = Assert.IsType<StandInTransform>(overlay.Transform);
        Assert.Equal(StandInAnchor.Device, transform.Anchor);
        Assert.Equal(0u, transform.Device);
        Assert.Equal(MatrixFor(placement.Offset), StandInSteamVr.Flat(transform.Matrix));
        Assert.Equal(0.5f, overlay.Width);
        Assert.Equal(0.25f, overlay.Curve);
    }

    [Fact]
    public void AWorldPanelIsFixedInTheRoomsStandingSpace()
    {
        using var standIn = new StandInSteamVr();
        standIn.Attach();
        using var runtime = RuntimeOn(standIn);
        runtime.Start();
        var placement = new OverlayPlacement(OverlayAnchor.World, new OverlayPose(1f, 1.4f, -2f), 0.45f);

        runtime.Place(placement);

        var transform = Assert.IsType<StandInTransform>(standIn.LastTransformOf(runtime.Key));
        Assert.Equal(StandInAnchor.Room, transform.Anchor);
        Assert.Equal(1, transform.Origin);
        Assert.Equal(MatrixFor(placement.Offset), StandInSteamVr.Flat(transform.Matrix));
    }

    [Theory]
    [InlineData(OverlayAnchor.LeftHand)]
    [InlineData(OverlayAnchor.RightHand)]
    public void AHandPanelWithNoControllerWaitsOnTheHeadAtTheWaitingWidth(OverlayAnchor anchor)
    {
        using var standIn = new StandInSteamVr();
        standIn.Attach();
        using var runtime = RuntimeOn(standIn);
        runtime.Start();
        var placement = new OverlayPlacement(anchor, OverlayPlacement.WristOffset, OverlayPlacement.WristWidth);

        runtime.Place(placement);

        var overlay = standIn.LiveOverlayOf(runtime.Key)!;
        var waiting = placement.WhileTheHandIsGone();
        var transform = Assert.IsType<StandInTransform>(overlay.Transform);
        Assert.Equal(StandInAnchor.Device, transform.Anchor);
        Assert.Equal(0u, transform.Device);
        Assert.Equal(MatrixFor(waiting.Offset), StandInSteamVr.Flat(transform.Matrix));
        Assert.Equal(waiting.Side, overlay.Width);
        Assert.NotEqual(OverlayPlacement.WristWidth, overlay.Width);
    }

    [Fact]
    public void APlacementAskedForBeforeAttachingIsAppliedWhenItAttaches()
    {
        using var standIn = new StandInSteamVr();
        using var runtime = RuntimeOn(standIn);
        var placement = new OverlayPlacement(OverlayAnchor.World, new OverlayPose(0f, 1.2f, -1.5f), 0.7f);
        runtime.Place(placement);
        Assert.Empty(standIn.Overlays);

        standIn.Attach();
        runtime.Start();

        var overlay = standIn.LiveOverlayOf(runtime.Key)!;
        Assert.Equal(StandInAnchor.Room, overlay.Transform!.Anchor);
        Assert.Equal(MatrixFor(placement.Offset), StandInSteamVr.Flat(overlay.Transform.Matrix));
        Assert.Equal(0.7f, overlay.Width);
    }

    [Fact]
    public void ThePictureReachesSteamVrAsRgbaBytesWithItsSize()
    {
        using var standIn = new StandInSteamVr();
        standIn.Attach();
        using var runtime = RuntimeOn(standIn);
        using var surface = new MemoryOverlaySurface(2, 1);
        surface.Upload([10, 20, 30, 40, 50, 60, 70, 80]);

        Assert.False(runtime.Submit(surface));

        runtime.Start();
        Assert.True(runtime.Submit(surface));

        var overlay = standIn.LiveOverlayOf(runtime.Key)!;
        Assert.Equal([30, 20, 10, 40, 70, 60, 50, 80], overlay.Picture);
        Assert.Equal(2u, overlay.PictureWidth);
        Assert.Equal(1u, overlay.PictureHeight);
        Assert.Equal(1, overlay.PictureCount);
        Assert.Equal(0, standIn.UnexpectedCalls);
    }
}
