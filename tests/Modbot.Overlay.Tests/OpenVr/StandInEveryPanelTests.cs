using System.Numerics;
using Modbot.Companion.Chat;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Tests.Interaction;
using Modbot.Overlay.Tests.OpenVr.StandIn;
using Modbot.Overlay.Views;

namespace Modbot.Overlay.Tests.OpenVr;

/// <summary>
/// The standing rule: every headset panel can be taken hold of and moved, locked in place and made
/// click-through. Each kind of panel is built as the real host over the real
/// <see cref="OpenVrOverlayRuntime"/> and a stand-in for SteamVR, a right controller is scripted in the
/// stand-in, and the matrix SteamVR was last given is what is compared. A new <see cref="OverlayKind"/>
/// has no rig here and fails these tests until it gets one, so it cannot join without the rule.
/// </summary>
/// <remarks>
/// There is no exception list: the pop-ups take a grip, the lock and the hand like the others. The
/// older summary on <see cref="OverlayKind"/> that said one panel takes no input was out of date.
/// </remarks>
[Collection(OpenVrCollection.Name)]
public class StandInEveryPanelTests
{
    public static IEnumerable<object[]> Kinds => Enum.GetValues<OverlayKind>().Select(kind => new object[] { kind });

    private static OverlayScreen Roster() => new(
        "Cat Lounge",
        new Cached<InstanceContext>(
            new InstanceContext("39911", [.. Enumerable.Range(0, 3).Select(i => new RosterMember($"{TestPeople.Prefix}p{i}", $"Person {i}", RosterStanding.Member, 0, []))]),
            Freshness.Fresh,
            TimeSpan.Zero),
        Freshness.Fresh);

    /// <summary>Where on a flat, unturned, head-fixed panel a fraction across and down is, with the head at the origin.</summary>
    private static Vector3 PointOn(OverlayPlacement placement, float across, float down) => new(
        placement.Offset.X + ((across - 0.5f) * placement.Side),
        placement.Offset.Y - ((down - 0.5f) * placement.Side),
        placement.Offset.Z);

    /// <summary>
    /// The controller's own pose, as SteamVR reports it, for a ray that points from <paramref name="from"/> at
    /// <paramref name="target"/>: the real code tilts the controller's pose down to get the ray, so the made-up
    /// pose is tilted up by the same turn first.
    /// </summary>
    private static Pose DeviceAimingAt(Vector3 from, Vector3 target)
    {
        var aim = Hands.AimingAt(from, target);
        var tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -ControllerPointing.TiltDegrees * MathF.PI / 180f);
        var device = new Pose(aim.Position, Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(tilt), aim.Rotation)));

        var ray = ControllerPointing.Aim(device).Forward;
        Assert.True(Vector3.Dot(ray, aim.Forward) > 0.9999f, $"The made-up controller points {ray}, not {aim.Forward}.");
        return device;
    }

    /// <summary>The solid pixel nearest the middle of a drawn picture, as fractions across and down.</summary>
    private static (float Across, float Down) SolidNearTheMiddle(MemoryOverlaySurface surface)
    {
        var pixels = surface.Pixels.Span;
        var best = (X: -1, Y: -1);
        var bestDistance = double.MaxValue;

        for (var y = 0; y < surface.Height; y += 4)
        {
            for (var x = 0; x < surface.Width; x += 4)
            {
                if (pixels[(((y * surface.Width) + x) * 4) + 3] != 255)
                    continue;

                var distance = Math.Pow(x - (surface.Width / 2.0), 2) + Math.Pow(y - (surface.Height / 2.0), 2);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = (x, y);
                }
            }
        }

        if (best.X < 0)
            throw new InvalidOperationException("Nothing solid is drawn on the panel to point at.");

        return ((best.X + 0.5f) / surface.Width, (best.Y + 0.5f) / surface.Height);
    }

    /// <summary>One kind of panel on the stand-in, with a right controller scripted in it, polled as the companion polls it.</summary>
    private sealed class Rig : IDisposable
    {
        private const int MainSize = 512;

        private static readonly Vector3 Carried = new(0.15f, -0.1f, 0f);

        private readonly IDisposable _host;
        private readonly Func<Hand?> _holding;
        private readonly Action<TimeSpan> _poll;
        private readonly Pose _device;
        private readonly Pose _moved;
        private TimeSpan _now = TimeSpan.FromSeconds(10);

        /// <param name="kind">Which panel to build; a kind with no case here fails.</param>
        /// <param name="start">Turns the panel's own starting placement into the one this test starts from.</param>
        public Rig(OverlayKind kind, Func<OverlayPlacement, OverlayPlacement> start)
        {
            StandIn.Attach();
            StandIn.Head(Pose.Identity);
            Runtime = new OpenVrOverlayRuntime(kind, session: new OpenVrSession(StandIn));

            OverlayPlacement placement;
            Vector3 aimAt;

            switch (kind)
            {
                case OverlayKind.Main:
                {
                    var host = new OverlayHost(Runtime, new MemoryOverlaySurface(MainSize, MainSize), new AvaloniaFrameRenderer(MainSize, MainSize));
                    host.Start();
                    host.Update(Roster());
                    host.Place(start(OverlayPlacement.Default));
                    host.PlacementChanged += Saved.Add;
                    _host = host;
                    _holding = () => host.Holding;
                    _poll = now => host.PollInput(now);
                    placement = host.Placement;
                    aimAt = PointOn(placement, 0.5f, 0.5f);
                    break;
                }

                case OverlayKind.Notification:
                {
                    var size = NotifyOverlaySettings.PanelPixels;
                    var host = new NotificationHost(Runtime, new MemoryOverlaySurface(size, size), new AvaloniaFrameRenderer(size, size));
                    Runtime.Start();
                    host.Start();
                    host.Update(NotificationScreen.Empty);
                    host.Place(start(host.Placement));
                    host.PlacementChanged += Saved.Add;
                    _host = host;
                    _holding = () => host.Holding;
                    _poll = host.PollInput;
                    placement = host.Placement;

                    // Inside the box, where nothing is drawn: the whole box can be taken.
                    aimAt = PointOn(placement, 0.5f, 0.4f);
                    break;
                }

                case OverlayKind.Button:
                {
                    var size = OverlayButton.PanelPixels;
                    var host = new ButtonHost(Runtime, new MemoryOverlaySurface(size, size), new AvaloniaFrameRenderer(size, size));
                    Runtime.Start();
                    host.Start();
                    host.Update(ButtonScreen.Shown);
                    host.Place(ButtonPlace.Corner, start(host.Placement));
                    host.PlacementChanged += Saved.Add;
                    _host = host;
                    _holding = () => host.Holding;
                    _poll = now => host.PollInput(now);
                    placement = host.Placement;
                    aimAt = new Vector3(placement.Offset.X, placement.Offset.Y, placement.Offset.Z);
                    break;
                }

                case OverlayKind.Chat:
                {
                    var size = ChatHost.DesignPixels;
                    var surface = new MemoryOverlaySurface(size, size);
                    var host = new ChatHost(Runtime, surface, new AvaloniaFrameRenderer(size, size));
                    Runtime.Start();
                    host.Start();
                    host.Place(start(host.Placement));
                    host.Show(new ChatScreen([new ChatLine(false, "Hello", ChatLineState.Done)]));
                    host.PlacementChanged += Saved.Add;
                    _host = host;
                    _holding = () => host.Holding;
                    _poll = now => host.PollInput(now);
                    placement = host.Placement;

                    var (across, down) = SolidNearTheMiddle(surface);
                    aimAt = PointOn(placement, across, down);
                    break;
                }

                default:
                    throw new NotSupportedException($"No test rig for the {kind} panel. Build one here: every headset panel must be tested for grab, lock and click-through.");
            }

            Assert.Equal(OverlayAnchor.Head, placement.Anchor);
            _device = DeviceAimingAt(Vector3.Zero, aimAt);
            _moved = new Pose(_device.Position + Carried, _device.Rotation);
        }

        public StandInSteamVr StandIn { get; } = new();

        public OpenVrOverlayRuntime Runtime { get; }

        public Hand? Holding => _holding();

        /// <summary>Every placement the panel asked to have saved.</summary>
        public List<OverlayPlacement> Saved { get; } = [];

        /// <summary>The matrix SteamVR was last given for the panel.</summary>
        public float[] Matrix => StandInSteamVr.Flat(StandIn.LastTransformOf(Runtime.Key)!.Matrix);

        /// <summary>Squeezes the right grip with the controller on the panel.</summary>
        public void Grab() => Hold(_device, 1f);

        /// <summary>Carries the controller away, still squeezing.</summary>
        public void Carry() => Hold(_moved, 1f);

        /// <summary>Lets go where the controller is.</summary>
        public void Release() => Hold(_moved, 0f);

        private void Hold(Pose device, float squeeze)
        {
            StandIn.HandAt(Hand.Right, device, squeeze: squeeze);
            _now += TimeSpan.FromMilliseconds(33);
            _poll(_now);
        }

        public void Dispose()
        {
            _host.Dispose();
            StandIn.Dispose();
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void AnUnlockedPanelIsTakenAndCarriedAndTheNewSpotIsSaved(OverlayKind kind)
    {
        AvaloniaTestHost.Run(() =>
        {
            using var rig = new Rig(kind, placement => placement with { Locked = false, ClickThrough = false });
            var before = rig.Matrix;

            rig.Grab();
            Assert.Equal(Hand.Right, rig.Holding);

            rig.Carry();
            Assert.Equal(Hand.Right, rig.Holding);
            Assert.NotEqual(before, rig.Matrix);

            rig.Release();
            Assert.Null(rig.Holding);
            Assert.NotEmpty(rig.Saved);
            Assert.NotEqual(before, rig.Matrix);
            Assert.Empty(rig.StandIn.Problems);
        });
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void ALockedPanelStaysWhereItIsWhateverTheHandDoes(OverlayKind kind)
    {
        AvaloniaTestHost.Run(() =>
        {
            using var rig = new Rig(kind, placement => placement with { Locked = true, ClickThrough = false });
            var before = rig.Matrix;

            rig.Grab();
            Assert.Null(rig.Holding);

            rig.Carry();
            Assert.Null(rig.Holding);

            rig.Release();
            Assert.Null(rig.Holding);
            Assert.Empty(rig.Saved);
            Assert.Equal(before, rig.Matrix);
            Assert.Empty(rig.StandIn.Problems);
        });
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void APanelLettingRaysThroughIsNotTakenHold(OverlayKind kind)
    {
        AvaloniaTestHost.Run(() =>
        {
            using var rig = new Rig(kind, placement => placement with { Locked = false, ClickThrough = true });
            var before = rig.Matrix;

            rig.Grab();
            Assert.Null(rig.Holding);

            rig.Carry();
            Assert.Null(rig.Holding);

            rig.Release();
            Assert.Null(rig.Holding);
            Assert.Empty(rig.Saved);
            Assert.Equal(before, rig.Matrix);
            Assert.Empty(rig.StandIn.Problems);
        });
    }
}
