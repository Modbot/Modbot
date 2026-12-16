using System.Numerics;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Tests.OpenVr.StandIn;

namespace Modbot.Overlay.Tests.OpenVr;

/// <summary>
/// The tracking side of the real <see cref="OpenVrSession"/> and <see cref="OpenVrOverlayRuntime"/>
/// against the stand-in for SteamVR: poses, controller roles and the controller state go through the
/// real function-table calls and byte layouts. SteamVR Input is not answered, so this is the legacy
/// controller read; SteamVR Input stays a check on a headset PC.
/// </summary>
[Collection(OpenVrCollection.Name)]
public class StandInTrackingTests
{
    private static readonly Pose HeadAt = new(new Vector3(0.1f, 1.6f, 0.2f), Quaternion.Identity);
    private static readonly Pose LeftAt = new(new Vector3(-0.3f, 1.1f, -0.4f), Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.3f, 0f, 0f)));
    private static readonly Pose RightAt = new(new Vector3(0.35f, 1.2f, -0.45f), Quaternion.Identity);

    private static OpenVrOverlayRuntime Started(StandInSteamVr standIn, OpenVrSession? session = null)
    {
        standIn.Attach();
        var runtime = new OpenVrOverlayRuntime(OverlayKind.Main, session: session ?? new OpenVrSession(standIn));
        runtime.Start();
        return runtime;
    }

    private static void SamePlace(Pose expected, Pose actual)
    {
        Assert.True(Vector3.Distance(expected.Position, actual.Position) < 1e-4f, $"Position {actual.Position} is not {expected.Position}.");
        Assert.True(MathF.Abs(Quaternion.Dot(expected.Rotation, actual.Rotation)) > 0.9999f, $"Rotation {actual.Rotation} is not {expected.Rotation}.");
    }

    private static float[] MatrixFor(OverlayPose offset) => StandInSteamVr.Flat(HmdPoses.ToMatrix(Pose.From(offset)));

    [Fact]
    public void NothingIsReadBeforeTheRuntimeHasAttached()
    {
        using var standIn = new StandInSteamVr();
        using var runtime = new OpenVrOverlayRuntime(OverlayKind.Main, session: new OpenVrSession(standIn));
        standIn.Head(HeadAt);
        standIn.HandAt(Hand.Left, LeftAt);

        Assert.Equal(OverlayTracking.None, runtime.ReadTracking());
    }

    [Fact]
    public void TheHeadAndBothHandsComeBackWhereTheyWereScripted()
    {
        using var standIn = new StandInSteamVr();
        standIn.Head(HeadAt);
        standIn.HandAt(Hand.Left, LeftAt);
        standIn.HandAt(Hand.Right, RightAt);
        using var runtime = Started(standIn);

        var tracking = runtime.ReadTracking();

        SamePlace(HeadAt, tracking.Head);
        Assert.True(tracking.Left.Tracked);
        Assert.True(tracking.Right.Tracked);
        SamePlace(LeftAt, tracking.Left.Device);
        SamePlace(RightAt, tracking.Right.Device);
        SamePlace(ControllerPointing.Aim(LeftAt), tracking.Left.Aim);
        Assert.Empty(standIn.Problems);
        Assert.Equal(0, standIn.UnexpectedCalls);
    }

    [Fact]
    public void AHandWithARoleAndNoPositionIsMissing()
    {
        using var standIn = new StandInSteamVr();
        standIn.Head(HeadAt);
        standIn.HandUntracked(Hand.Left);
        standIn.HandAt(Hand.Right, RightAt);
        using var runtime = Started(standIn);

        var tracking = runtime.ReadTracking();

        Assert.Equal(HandState.Missing, tracking.Left);
        Assert.True(tracking.Right.Tracked);
    }

    [Fact]
    public void AHandWithNoRoleIsMissing()
    {
        using var standIn = new StandInSteamVr();
        standIn.Head(HeadAt);
        standIn.HandGone(Hand.Right);
        standIn.HandAt(Hand.Left, LeftAt);
        using var runtime = Started(standIn);

        var tracking = runtime.ReadTracking();

        Assert.Equal(HandState.Missing, tracking.Right);
        Assert.True(tracking.Left.Tracked);
    }

    [Fact]
    public void AHeadSteamVrCannotSeeReadsAsTheOrigin()
    {
        using var standIn = new StandInSteamVr();
        standIn.Head(null);
        using var runtime = Started(standIn);

        Assert.Equal(Pose.Identity, runtime.ReadTracking().Head);
    }

    /// <summary>The numbers of <c>GripHoldTests</c>, read through <c>GetControllerState</c>.</summary>
    [Fact]
    public void ASqueezeAtTheDefaultTakesHoldAndALighterOneDoesNot()
    {
        using var standIn = new StandInSteamVr();
        standIn.Head(HeadAt);
        using var runtime = Started(standIn);

        standIn.HandAt(Hand.Right, RightAt, squeeze: GripHold.DefaultTake - 0.01f);
        Assert.False(runtime.ReadTracking().Right.Grab);

        standIn.HandAt(Hand.Right, RightAt, squeeze: GripHold.DefaultTake);
        Assert.True(runtime.ReadTracking().Right.Grab);
    }

    [Fact]
    public void AHeldPanelStaysHeldBetweenTheTwoNumbersAndLetsGoBelowTheLower()
    {
        using var standIn = new StandInSteamVr();
        standIn.Head(HeadAt);
        using var runtime = Started(standIn);
        var grip = new GripHold();
        var between = (grip.Take + grip.LetGo) / 2f;

        // From a standing start the middle is not enough.
        standIn.HandAt(Hand.Left, LeftAt, squeeze: between);
        Assert.False(runtime.ReadTracking().Left.Grab);

        standIn.HandAt(Hand.Left, LeftAt, squeeze: grip.Take);
        Assert.True(runtime.ReadTracking().Left.Grab);

        standIn.HandAt(Hand.Left, LeftAt, squeeze: between);
        Assert.True(runtime.ReadTracking().Left.Grab);

        standIn.HandAt(Hand.Left, LeftAt, squeeze: grip.LetGo);
        Assert.False(runtime.ReadTracking().Left.Grab);
    }

    [Fact]
    public void AViveWandsGripButtonHoldsWithNoSqueezeNumber()
    {
        using var standIn = new StandInSteamVr();
        standIn.Head(HeadAt);
        using var runtime = Started(standIn);

        standIn.HandAt(Hand.Right, RightAt, squeeze: 0f, gripButton: true);
        Assert.True(runtime.ReadTracking().Right.Grab);

        standIn.HandAt(Hand.Right, RightAt, squeeze: 0f, gripButton: false);
        Assert.False(runtime.ReadTracking().Right.Grab);
    }

    [Fact]
    public void TheGripSettingMovesTheSqueezeThatTakesHold()
    {
        using var standIn = new StandInSteamVr();
        standIn.Head(HeadAt);
        using var runtime = Started(standIn, new OpenVrSession(standIn) { GripTake = 0.75f });

        standIn.HandAt(Hand.Right, RightAt, squeeze: 0.5f);
        Assert.False(runtime.ReadTracking().Right.Grab);

        standIn.HandAt(Hand.Right, RightAt, squeeze: 0.75f);
        Assert.True(runtime.ReadTracking().Right.Grab);
    }

    [Fact]
    public void ThePulledTriggerIsAClickAndTheThumbstickIsTheScroll()
    {
        using var standIn = new StandInSteamVr();
        standIn.Head(HeadAt);
        using var runtime = Started(standIn);

        standIn.HandAt(Hand.Right, RightAt, trigger: 0.2f, stick: new Vector2(0.25f, -0.5f));
        var light = runtime.ReadTracking().Right;
        Assert.False(light.Click);
        Assert.Equal(new Vector2(0.25f, -0.5f), light.Scroll);

        standIn.HandAt(Hand.Right, RightAt, trigger: 1f);
        var pulled = runtime.ReadTracking().Right;
        Assert.True(pulled.Click);
        Assert.Equal(Vector2.Zero, pulled.Scroll);
    }

    [Fact]
    public void AControllerWhoseStateCannotBeReadIsTrackedButPressesNothing()
    {
        using var standIn = new StandInSteamVr();
        standIn.Head(HeadAt);
        standIn.HandAt(Hand.Right, RightAt, squeeze: 1f, trigger: 1f);
        using var runtime = Started(standIn);
        Assert.True(runtime.ReadTracking().Right.Grab);

        standIn.ControllerStateUnreadable = true;
        var right = runtime.ReadTracking().Right;

        Assert.True(right.Tracked);
        Assert.False(right.Grab);
        Assert.False(right.Click);
        Assert.Equal(Vector2.Zero, right.Scroll);
    }

    [Theory]
    [InlineData(OverlayAnchor.LeftHand, Hand.Left)]
    [InlineData(OverlayAnchor.RightHand, Hand.Right)]
    public void AHandPanelIsHungOnTheTrackedControllerWithTheWristOffset(OverlayAnchor anchor, Hand side)
    {
        using var standIn = new StandInSteamVr();
        standIn.Head(HeadAt);
        standIn.HandAt(side, LeftAt);
        using var runtime = Started(standIn);
        var placement = new OverlayPlacement(anchor, OverlayPlacement.WristOffset, OverlayPlacement.WristWidth);

        runtime.Place(placement);

        var overlay = standIn.LiveOverlayOf(runtime.Key)!;
        var transform = Assert.IsType<StandInTransform>(overlay.Transform);
        Assert.Equal(StandInAnchor.Device, transform.Anchor);
        Assert.Equal(StandInSteamVr.DeviceOf(side), transform.Device);
        Assert.Equal(MatrixFor(OverlayPlacement.WristOffset), StandInSteamVr.Flat(transform.Matrix));
        Assert.Equal(OverlayPlacement.WristWidth, overlay.Width);
    }

    [Theory]
    [InlineData(OverlayAnchor.LeftHand, Hand.Left)]
    [InlineData(OverlayAnchor.RightHand, Hand.Right)]
    public void APanelWaitingOnTheHeadHangsOnTheHandOnceItIsTracked(OverlayAnchor anchor, Hand side)
    {
        using var standIn = new StandInSteamVr();
        standIn.Head(HeadAt);
        using var runtime = Started(standIn);
        var placement = new OverlayPlacement(anchor, OverlayPlacement.WristOffset, OverlayPlacement.WristWidth);
        runtime.Place(placement);
        var overlay = standIn.LiveOverlayOf(runtime.Key)!;
        Assert.Equal(0u, overlay.Transform!.Device);
        Assert.Equal(placement.WhileTheHandIsGone().Side, overlay.Width);

        // A role with no position yet is still waiting.
        standIn.HandUntracked(side);
        runtime.Poll();
        Assert.Equal(0u, overlay.Transform!.Device);

        standIn.HandAt(side, LeftAt);
        runtime.Poll();

        Assert.Equal(StandInSteamVr.DeviceOf(side), overlay.Transform!.Device);
        Assert.Equal(MatrixFor(OverlayPlacement.WristOffset), StandInSteamVr.Flat(overlay.Transform.Matrix));
        Assert.Equal(OverlayPlacement.WristWidth, overlay.Width);

        // And back on the head when the controller goes.
        standIn.HandGone(side);
        runtime.Poll();
        Assert.Equal(0u, overlay.Transform!.Device);
        Assert.Equal(placement.WhileTheHandIsGone().Side, overlay.Width);
    }
}
