using System.Numerics;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Tests.OpenVr.StandIn;
using Modbot.Overlay.Views;

namespace Modbot.Overlay.Tests.OpenVr;

/// <summary>
/// What the moderator does with a headset panel, end to end: the real <see cref="OverlayHost"/> with a
/// made-up hand, the real <see cref="OpenVrOverlayRuntime"/> and a stand-in for SteamVR. Each test
/// ends at the matrix SteamVR was last given, so a rule that stopped reaching SteamVR fails here. The
/// pure rules have their own tests in <c>Interaction/</c>; these only add the layer under them.
/// </summary>
[Collection(OpenVrCollection.Name)]
public class StandInBehaviourTests
{
    private const int Size = 512;

    private static readonly OverlayPlacement Elsewhere = OverlayPlacement.Default with
    {
        Anchor = OverlayAnchor.World,
        Offset = new OverlayPose(0.35f, -0.28f, -1.0f),
    };

    private static OverlayScreen Roster() => new(
        "Cat Lounge",
        new Cached<InstanceContext>(
            new InstanceContext("39911", [.. Enumerable.Range(0, 3).Select(i => new RosterMember($"{TestPeople.Prefix}p{i}", $"Person {i}", RosterStanding.Member, 0, []))]),
            Freshness.Fresh,
            TimeSpan.Zero),
        Freshness.Fresh);

    /// <summary>A panel on the stand-in, with a made-up hand, polled the way the companion polls it.</summary>
    private sealed class Rig : IDisposable
    {
        private TimeSpan _now = TimeSpan.FromSeconds(10);

        public Rig(OverlayPlacement start)
        {
            StandIn.Attach();
            Runtime = new OpenVrOverlayRuntime(OverlayKind.Main, session: new OpenVrSession(StandIn));
            Host = new OverlayHost(Runtime, new MemoryOverlaySurface(Size, Size), new AvaloniaFrameRenderer(Size, Size));
            Host.Start();
            Host.Update(Roster());
            Host.Place(start);
            Host.MadeUp = Made;
            Host.PlacementChanged += Saved.Add;
        }

        public StandInSteamVr StandIn { get; } = new();

        public OpenVrOverlayRuntime Runtime { get; }

        public OverlayHost Host { get; }

        public MadeUpHand Made { get; } = new();

        /// <summary>Every placement the panel asked to have saved.</summary>
        public List<OverlayPlacement> Saved { get; } = [];

        public StandInTransform Transform => StandIn.LastTransformOf(Runtime.Key)!;

        public void PollUntilDone()
        {
            for (var i = 0; i < 1000 && Made.Pending > 0; i++)
            {
                _now += TimeSpan.FromMilliseconds(33);
                Host.PollInput(_now);
            }

            Assert.Equal(0, Made.Pending);
        }

        /// <summary>The first point on the panel where a row for this person is drawn.</summary>
        public (float Across, float Down) Row(string subject)
        {
            for (var y = 0; y < Size; y += 4)
            {
                for (var x = Size / 4; x < Size; x += Size / 4)
                {
                    if (Host.TargetAt(x / (float)Size, y / (float)Size) is OverlayTarget.Person p && p.SubjectId == subject)
                        return (x / (float)Size, y / (float)Size);
                }
            }

            throw new InvalidOperationException($"No row for {subject}");
        }

        public void Dispose()
        {
            Host.Dispose();
            StandIn.Dispose();
        }
    }

    private static float[] MatrixFor(OverlayPlacement placement)
        => StandInSteamVr.Flat(HmdPoses.ToMatrix(Pose.From(placement.Clamped().Offset)));

    private static void AssertMatrix(float[] expected, float[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], actual[i], 4);
    }

    private static void GrabAndCarry(Rig rig)
    {
        rig.Made.Grab();
        rig.PollUntilDone();
        rig.Made.Move(new Vector3(0.3f, 0.1f, -1.2f));
        rig.PollUntilDone();
    }

    [Fact]
    public void AGrabbedAndCarriedPanelFollowsTheHandInSteamVrAndStaysWhereItIsLetGo()
    {
        AvaloniaTestHost.Run(() =>
        {
            using var rig = new Rig(OverlayPlacement.Default);
            Assert.Equal(StandInAnchor.Device, rig.Transform.Anchor);

            GrabAndCarry(rig);

            // Carried: the panel is held, and SteamVR has it fixed in the room where the hand took it.
            Assert.Equal(Hand.Right, rig.Host.Holding);
            Assert.Equal(StandInAnchor.Room, rig.Transform.Anchor);
            AssertMatrix(MatrixFor(rig.Host.Placement), StandInSteamVr.Flat(rig.Transform.Matrix));

            rig.Made.Release();
            rig.PollUntilDone();

            Assert.Null(rig.Host.Holding);
            Assert.Equal(OverlayAnchor.World, rig.Host.Placement.Anchor);
            Assert.Equal(0.3f, rig.Host.Placement.Offset.X, 2);
            Assert.Equal(0.1f, rig.Host.Placement.Offset.Y, 2);
            Assert.Equal(-1.2f, rig.Host.Placement.Offset.Z, 2);
            AssertMatrix(MatrixFor(rig.Host.Placement), StandInSteamVr.Flat(rig.Transform.Matrix));

            // The saved spot is what SteamVR has.
            Assert.NotEmpty(rig.Saved);
            Assert.Equal(rig.Host.Placement, rig.Saved[^1]);
            Assert.Empty(rig.StandIn.Problems);
        });
    }

    [Fact]
    public void ALockedPanelStaysWhereItIsWhateverTheHandDoes()
    {
        AvaloniaTestHost.Run(() =>
        {
            var locked = Elsewhere with { Locked = true };
            using var rig = new Rig(locked);
            var before = StandInSteamVr.Flat(rig.Transform.Matrix);

            GrabAndCarry(rig);
            rig.Made.Release();
            rig.PollUntilDone();

            Assert.Null(rig.Host.Holding);
            Assert.Equal(locked, rig.Host.Placement);
            Assert.Empty(rig.Saved);
            AssertMatrix(before, StandInSteamVr.Flat(rig.Transform.Matrix));
        });
    }

    [Fact]
    public void ALockedPanelStillTakesATap()
    {
        AvaloniaTestHost.Run(() =>
        {
            using var rig = new Rig(Elsewhere with { Locked = true });
            var taps = new List<OverlayTarget?>();
            rig.Host.Tapped += taps.Add;
            var subject = $"{TestPeople.Prefix}p1";

            var (across, down) = rig.Row(subject);
            rig.Made.Tap(across, down);
            rig.PollUntilDone();

            Assert.Equal([new OverlayTarget.Person(subject)], taps);
        });
    }

    [Fact]
    public void APanelLettingRaysThroughTakesNeitherATapNorAGrab()
    {
        AvaloniaTestHost.Run(() =>
        {
            using var rig = new Rig(Elsewhere with { ClickThrough = true });
            var before = StandInSteamVr.Flat(rig.Transform.Matrix);
            var taps = new List<OverlayTarget?>();
            rig.Host.Tapped += taps.Add;

            var (across, down) = rig.Row($"{TestPeople.Prefix}p1");
            rig.Made.Tap(across, down);
            rig.PollUntilDone();
            GrabAndCarry(rig);
            rig.Made.Release();
            rig.PollUntilDone();

            Assert.Empty(taps);
            Assert.Null(rig.Host.Holding);
            Assert.Empty(rig.Saved);
            AssertMatrix(before, StandInSteamVr.Flat(rig.Transform.Matrix));
        });
    }

    [Fact]
    public void TwoQuickGripsSendAnUnlockedPanelHomeInFrontOfTheHeadInSteamVr()
    {
        AvaloniaTestHost.Run(() =>
        {
            using var rig = new Rig(Elsewhere);
            Assert.Equal(StandInAnchor.Room, rig.Transform.Anchor);

            rig.Made.Grab();
            rig.Made.Release();
            rig.Made.Grab();
            rig.PollUntilDone();

            Assert.Equal(OverlayAnchor.Head, rig.Host.Placement.Anchor);
            Assert.Equal(OverlayPlacement.Default.Offset, rig.Host.Placement.Offset);
            Assert.Equal(StandInAnchor.Device, rig.Transform.Anchor);
            Assert.Equal(0u, rig.Transform.Device);
            AssertMatrix(MatrixFor(OverlayPlacement.Default), StandInSteamVr.Flat(rig.Transform.Matrix));
            Assert.Equal(rig.Host.Placement, rig.Saved[^1]);
        });
    }

    [Fact]
    public void TwoQuickGripsDoNotSendALockedPanelAnywhere()
    {
        AvaloniaTestHost.Run(() =>
        {
            var locked = Elsewhere with { Locked = true };
            using var rig = new Rig(locked);
            var before = StandInSteamVr.Flat(rig.Transform.Matrix);

            rig.Made.Grab();
            rig.Made.Release();
            rig.Made.Grab();
            rig.PollUntilDone();

            Assert.Equal(locked, rig.Host.Placement);
            Assert.Empty(rig.Saved);
            AssertMatrix(before, StandInSteamVr.Flat(rig.Transform.Matrix));
        });
    }

    [Fact]
    public void ASavedSpotComesBackAsTheSameMatrixInANewAttachment()
    {
        AvaloniaTestHost.Run(() =>
        {
            string saved;
            float[] matrix;

            using (var first = new Rig(OverlayPlacement.Default))
            {
                GrabAndCarry(first);
                first.Made.Release();
                first.PollUntilDone();

                saved = first.Host.Placement.ToJson().ToJsonString();
                matrix = StandInSteamVr.Flat(first.Transform.Matrix);
            }

            var back = OverlayPlacement.FromJson(System.Text.Json.Nodes.JsonNode.Parse(saved));
            using var second = new Rig(back);

            Assert.Equal(StandInAnchor.Room, second.Transform.Anchor);
            AssertMatrix(matrix, StandInSteamVr.Flat(second.Transform.Matrix));
        });
    }
}
