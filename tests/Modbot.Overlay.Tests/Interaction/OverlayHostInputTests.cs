using System.Numerics;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Views;

namespace Modbot.Overlay.Tests.Interaction;

/// <summary>
/// The host with controllers: the cursor lands in the frame, a tap says what it hit, a grab
/// moves the placement through the runtime and out to be saved, and scrolling over the roster
/// moves it by pixels.
/// </summary>
public class OverlayHostInputTests
{
    /// <summary>
    /// Big enough for the group line, the tabs, the list's filter row and three rows, all drawn at
    /// the headset's sizes; at 256 the filter row pushed the rows off the bottom.
    /// </summary>
    private const int Size = 512;

    private static readonly Vector3 Centre = new(0.35f, -0.28f, -1.0f);

    private sealed class FakeSurface : IOverlaySurface
    {
        public int Width => Size;

        public int Height => Size;

        public nint TextureHandle => 1;

        public ReadOnlyMemory<byte> Pixels => ReadOnlyMemory<byte>.Empty;

        public void Upload(ReadOnlySpan<byte> bgra)
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>Attached, with whatever tracking a test sets.</summary>
    private sealed class AttachedRuntime : IOverlayRuntime
    {
        public OverlayRuntimeStatus Status { get; private set; } = new(OverlayRuntimeState.NotStarted);

        public OverlayTracking Tracking { get; set; } = OverlayTracking.None;

        public List<OverlayPlacement> Placed { get; } = [];

        public OverlayRuntimeStatus Start() => Status = new(OverlayRuntimeState.Running, Detail: "Attached to a test.");

        public void Poll()
        {
        }

        public bool Submit(IOverlaySurface surface) => true;

        public void Show()
        {
        }

        public void Hide()
        {
        }

        public OverlayTracking ReadTracking() => Tracking;

        public void Place(OverlayPlacement placement) => Placed.Add(placement);

        public void Dispose()
        {
        }
    }

    private static OverlayScreen Roster(int people) => new(
        "Cat Lounge",
        new Cached<InstanceContext>(
            new InstanceContext("39911", [.. Enumerable.Range(0, people).Select(i => new RosterMember($"usr_{i}", $"Person {i}", RosterStanding.Member, 0, []))]),
            Freshness.Fresh,
            TimeSpan.Zero),
        Freshness.Fresh);

    private static (OverlayHost Host, AttachedRuntime Runtime) Build(int people = 3)
    {
        var runtime = new AttachedRuntime();
        var host = new OverlayHost(runtime, new FakeSurface(), new AvaloniaFrameRenderer(Size, Size));
        runtime.Start();
        host.Start();
        host.Update(Roster(people));
        return (host, runtime);
    }

    private static Pose Aim(Vector3 target) => Hands.AimingAt(Vector3.Zero, target);

    [Fact]
    public void PointingDrawsTheCursorAndLeavingTakesItAway()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            var frames = host.FramesDrawn;

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);

            Assert.Equal(frames + 1, host.FramesDrawn);
            Assert.NotNull(host.Showing.Cursor);
            Assert.Equal(0.5f, host.Showing.Cursor.Value.Across, 1);

            runtime.Tracking = OverlayTracking.None;
            host.PollInput(TimeSpan.FromMilliseconds(50));

            Assert.Equal(frames + 2, host.FramesDrawn);
            Assert.Null(host.Showing.Cursor);
        });
    }

    [Fact]
    public void ATapSaysWhatItLandedOn()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            var taps = new List<OverlayTarget?>();
            host.Tapped += taps.Add;

            // The first row is near the top of the panel; find it from the tree and aim there.
            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);
            var row = FindRow(host, "usr_0");

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(50));

            // A row is on a list that scrolls, so the press waits to be told from a drag.
            Assert.Empty(taps);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down)));
            host.PollInput(TimeSpan.FromMilliseconds(100));

            Assert.Equal([new OverlayTarget.Person("usr_0")], taps);
        });
    }

    [Fact]
    public void GrabbingPlacesThePanelThroughTheRuntimeAndAnnouncesIt()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            var announced = new List<OverlayPlacement>();
            host.PlacementChanged += announced.Add;
            var placedBefore = runtime.Placed.Count;

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre), grab: true));
            host.PollInput(TimeSpan.Zero);

            Assert.Equal(Hand.Right, host.Holding);
            Assert.Equal(OverlayAnchor.RightHand, host.Placement.Anchor);
            Assert.Equal(placedBefore + 1, runtime.Placed.Count);
            Assert.Single(announced);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.FromMilliseconds(100));

            Assert.Null(host.Holding);
            Assert.Equal(OverlayAnchor.World, host.Placement.Anchor);
            Assert.Equal(2, announced.Count);
        });
    }

    [Fact]
    public void ScrollingOverTheRosterMovesItByPixelsAtASpeedThatFollowsTheStick()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build(30);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);
            var row = FindRow(host, "usr_1");

            for (var i = 0; i < 10; i++)
            {
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down), scroll: new Vector2(0, -1)));
                host.PollInput(TimeSpan.FromMilliseconds(10 * i));
            }

            // Nine steps of ten milliseconds at the stick's full speed; the first poll has no step before it.
            Assert.Equal(ListScroll.StickSpeed * 0.09, host.ListOffset, 1);
            Assert.True(host.Scrolling);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down)));
            host.PollInput(TimeSpan.FromMilliseconds(100));

            Assert.False(host.Scrolling);
        });
    }

    [Fact]
    public void DraggingTheRosterWithTheTriggerMovesItGoesOnAfterLetGoAndDoesNotTap()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build(30);
            var taps = new List<OverlayTarget?>();
            host.Tapped += taps.Add;

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);
            var row = FindRow(host, "usr_1");

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(10));

            // The ray goes up the panel with the trigger held: the list goes up with it, towards the
            // rows below, so the offset grows.
            for (var i = 1; i <= 5; i++)
            {
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down - (0.04f * i)), click: true));
                host.PollInput(TimeSpan.FromMilliseconds(10 + (10 * i)));
            }

            Assert.True(host.ListOffset > 0);
            Assert.True(host.Scrolling);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down - 0.2f)));
            host.PollInput(TimeSpan.FromMilliseconds(70));
            var letGo = host.ListOffset;

            // Let go at speed, it keeps going and slows to a stop.
            host.PollInput(TimeSpan.FromMilliseconds(100));
            Assert.True(host.ListOffset > letGo);
            Assert.Empty(taps);

            for (var i = 0; i < 60 && host.Scrolling; i++)
                host.PollInput(TimeSpan.FromMilliseconds(200 + (100 * i)));

            Assert.False(host.Scrolling);
        });
    }

    [Fact]
    public void AListKeepsItsPlaceWhileAPersonIsOpenAndAfterBack()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build(30);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);
            var row = FindRow(host, "usr_1");

            for (var i = 0; i < 20; i++)
            {
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down), scroll: new Vector2(0, -1)));
                host.PollInput(TimeSpan.FromMilliseconds(10 * i));
            }

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down)));
            host.PollInput(TimeSpan.FromMilliseconds(300));
            var scrolledTo = host.ListOffset;
            Assert.True(scrolledTo > 0);

            // A person's card scrolls on its own: polling there must not take the roster back to the top.
            var person = new UserSummary("usr_1", "Person 1", RosterStanding.Flagged, 2, DateTimeOffset.UnixEpoch, ["kicked before"], ["Regular"]);
            host.Update(Roster(30) with { Person = person, Page = OverlayPage.Person });

            for (var i = 0; i < 5; i++)
                host.PollInput(TimeSpan.FromMilliseconds(400 + (10 * i)));

            host.Update(Roster(30));
            host.PollInput(TimeSpan.FromMilliseconds(500));

            Assert.Equal(scrolledTo, host.ListOffset, 3);
        });
    }

    [Fact]
    public void APressThatStopsAMovingListTapsNothingWhenItIsLetGo()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build(30);
            var taps = new List<OverlayTarget?>();
            host.Tapped += taps.Add;

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);
            var row = FindRow(host, "usr_1");

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(10));

            for (var i = 1; i <= 5; i++)
            {
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down - (0.04f * i)), click: true));
                host.PollInput(TimeSpan.FromMilliseconds(10 + (10 * i)));
            }

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down - 0.2f)));
            host.PollInput(TimeSpan.FromMilliseconds(70));
            host.PollInput(TimeSpan.FromMilliseconds(100));
            Assert.True(host.Scrolling);

            // The trigger goes down on the moving list and comes up without the ray moving.
            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(110));
            Assert.False(host.Scrolling);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down)));
            host.PollInput(TimeSpan.FromMilliseconds(120));

            Assert.Empty(taps);
        });
    }

    private static (float Across, float Down) ScrollDownAndFindArrow(OverlayHost host, AttachedRuntime runtime)
    {
        runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
        host.PollInput(TimeSpan.Zero);
        var row = FindRow(host, "usr_1");

        for (var i = 0; i < 20; i++)
        {
            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down), scroll: new Vector2(0, -1)));
            host.PollInput(TimeSpan.FromMilliseconds(10 * i));
        }

        runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down)));
        host.PollInput(TimeSpan.FromMilliseconds(300));
        Assert.True(host.ListOffset > 0);

        return FindArrow(host);
    }

    private static (float Across, float Down) FindArrow(OverlayHost host)
    {
        // Sweep the panel for the arrow, using the host's own hit testing, and aim at the middle of what
        // answers. The first point that answers can lie on the arrow's edge (the panel is drawn scaled, so
        // the sweep's steps land on whole layout pixels), and the controller ray aimed there can be read as
        // just off it, on the row under the arrow.
        var found = new List<(float Across, float Down)>();

        for (var down = 0.02f; down < 1f; down += 0.01f)
        {
            for (var across = 0.1f; across < 0.9f; across += 0.02f)
            {
                if (host.TargetAt(across, down) is OverlayTarget.BackToTop)
                    found.Add((across, down));
            }
        }

        if (found.Count == 0)
            throw new InvalidOperationException("No arrow on the panel.");

        return (
            (found.Min(at => at.Across) + found.Max(at => at.Across)) / 2,
            (found.Min(at => at.Down) + found.Max(at => at.Down)) / 2);
    }

    [Fact]
    public void AScrolledListShowsTheArrowAndAListAtItsTopDoesNot()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build(30);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);
            Assert.Equal(0, host.ListOffset);

            for (var down = 0.02f; down < 1f; down += 0.01f)
            {
                for (var across = 0.1f; across < 0.9f; across += 0.02f)
                    Assert.IsNotType<OverlayTarget.BackToTop>(host.TargetAt(across, down));
            }

            Assert.NotEqual((0f, 0f), ScrollDownAndFindArrow(host, runtime));
        });
    }

    [Fact]
    public void PressingTheArrowSendsTheListBackToTheTopAndClicksNoRowUnderIt()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build(30);
            var taps = new List<OverlayTarget?>();
            host.Tapped += taps.Add;
            var arrow = ScrollDownAndFindArrow(host, runtime);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(arrow.Across, arrow.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(310));

            // The arrow glides: nothing has jumped yet, and the list counts as moving.
            var from = host.ListOffset;
            Assert.True(from > 0);
            Assert.True(host.Scrolling);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(arrow.Across, arrow.Down)));
            host.PollInput(TimeSpan.FromMilliseconds(343));

            Assert.InRange(host.ListOffset, 0.001, from - 0.001);

            for (var i = 2; i < 120 && host.Scrolling; i++)
                host.PollInput(TimeSpan.FromMilliseconds(310 + (i * 33)));

            Assert.False(host.Scrolling);
            Assert.Equal(0, host.ListOffset);
            Assert.Empty(taps);
        });
    }

    [Fact]
    public void TheRightStickStillScrollsTheListWhileTheRayRestsOnTheArrow()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build(30);
            var arrow = ScrollDownAndFindArrow(host, runtime);
            var before = host.ListOffset;

            for (var i = 0; i < 5; i++)
            {
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(arrow.Across, arrow.Down), scroll: new Vector2(0, -1)));
                host.PollInput(TimeSpan.FromMilliseconds(400 + (10 * i)));
            }

            Assert.True(host.ListOffset > before);
            Assert.True(host.Scrolling);
        });
    }

    [Fact]
    public void PressingTheArrowOnAMovingListLeavesTheNextTapOnTheListAlone()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build(30);
            var taps = new List<OverlayTarget?>();
            host.Tapped += taps.Add;

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);
            var row = FindRow(host, "usr_1");

            // Drag the list and let go at speed, so it is flinging.
            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(10));

            for (var i = 1; i <= 5; i++)
            {
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down - (0.04f * i)), click: true));
                host.PollInput(TimeSpan.FromMilliseconds(10 + (10 * i)));
            }

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(row.Across, row.Down - 0.2f)));
            host.PollInput(TimeSpan.FromMilliseconds(70));
            host.PollInput(TimeSpan.FromMilliseconds(100));
            Assert.True(host.Scrolling);

            var arrow = FindArrow(host);

            // The press stops the fling and the arrow takes the list to the top.
            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(arrow.Across, arrow.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(110));
            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(arrow.Across, arrow.Down)));
            host.PollInput(TimeSpan.FromMilliseconds(120));
            Assert.Empty(taps);

            // The arrow glides, so the list gets to its top over the polls that follow.
            Assert.True(host.Scrolling);

            for (var i = 1; i < 120 && host.Scrolling; i++)
                host.PollInput(TimeSpan.FromMilliseconds(120 + (i * 33)));

            Assert.False(host.Scrolling);
            Assert.Equal(0, host.ListOffset);

            // The next tap on a row is a tap, aimed at the middle of the row.
            var (across, down) = FindTarget(host, t => t is OverlayTarget.Person { SubjectId: "usr_1" })
                ?? throw new InvalidOperationException("No row for usr_1 on the panel.");

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(across, down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(5000));
            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(across, down)));
            host.PollInput(TimeSpan.FromMilliseconds(5050));

            Assert.Equal([new OverlayTarget.Person("usr_1")], taps);
        });
    }

    [Fact]
    public void ADragThatStartsOnTheArrowDoesNotScrollTheList()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build(30);
            var arrow = ScrollDownAndFindArrow(host, runtime);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(arrow.Across, arrow.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(310));

            var from = host.ListOffset;
            Assert.True(from > 0);

            // The ray goes up the panel with the trigger held, which would carry a list with it further from its
            // top. The list only gets nearer to it, on the arrow's glide.
            for (var i = 1; i <= 5; i++)
            {
                var before = host.ListOffset;
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(arrow.Across, arrow.Down - (0.04f * i)), click: true));
                host.PollInput(TimeSpan.FromMilliseconds(310 + (10 * i)));

                Assert.InRange(host.ListOffset, 0, before - 0.001);
            }

            // The trigger stays held and the ray still until the glide is over.
            for (var i = 1; i < 120 && host.Scrolling; i++)
                host.PollInput(TimeSpan.FromMilliseconds(360 + (i * 33)));

            Assert.False(host.Scrolling);
            Assert.Equal(0, host.ListOffset);
        });
    }

    [Fact]
    public void PlacingFromTheSettingsPageReachesTheRuntime()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            var wall = OverlayPlacement.Default with { Anchor = OverlayAnchor.World, Width = 0.8f };

            host.Place(wall);

            Assert.Equal(wall, runtime.Placed[^1]);
            Assert.Equal(wall, host.Placement);
        });
    }

    [Fact]
    public void TheDictateButtonIsOnThePanelWhileTheCardOffersItAndGoneWhileItDoesNot()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, _) = Build();
            Assert.Null(FindDictate(host));

            host.SetDictate(ButtonScreen.Shown with { Dictate = DictateState.Idle });
            Assert.NotNull(FindDictate(host));

            host.SetDictate(ButtonScreen.Shown with { Dictate = DictateState.Off });
            Assert.Null(FindDictate(host));
        });
    }

    [Fact]
    public void AClickOnTheDictateButtonIsDictateAndNotATap()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            var taps = new List<OverlayTarget?>();
            var presses = 0;
            host.Tapped += taps.Add;
            host.DictatePressed += () => presses++;
            host.SetDictate(ButtonScreen.Shown with { Dictate = DictateState.Idle });

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);
            var button = FindDictate(host) ?? throw new InvalidOperationException("No Dictate button on the panel.");

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(button.Across, button.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(50));
            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(button.Across, button.Down)));
            host.PollInput(TimeSpan.FromMilliseconds(100));

            Assert.Equal(1, presses);
            Assert.DoesNotContain(taps, t => t is OverlayTarget.DictateButton);
        });
    }

    [Fact]
    public void WithTheHandOnNothingOnTheMainPanelAnswersUntilItIsOff()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            host.SetDictate(ButtonScreen.Shown with { Dictate = DictateState.Idle });
            host.Place(host.Placement with { ClickThrough = true });
            var taps = new List<OverlayTarget?>();
            var presses = 0;
            var closes = 0;
            host.Tapped += taps.Add;
            host.DictatePressed += () => presses++;
            host.CloseRequested += () => closes++;

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);
            var dictate = FindDictate(host) ?? throw new InvalidOperationException("No Dictate button on the panel.");
            var close = FindTarget(host, t => t is OverlayTarget.ClosePanel) ?? throw new InvalidOperationException("No X on the panel.");
            var row = FindRow(host, "usr_1");

            var at = 0;
            void PressAt(float across, float down)
            {
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(across, down)));
                host.PollInput(TimeSpan.FromMilliseconds(at += 50));
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(across, down), click: true));
                host.PollInput(TimeSpan.FromMilliseconds(at += 50));
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(across, down)));
                host.PollInput(TimeSpan.FromMilliseconds(at += 50));
            }

            PressAt(dictate.Across, dictate.Down);
            PressAt(close.Across, close.Down);
            PressAt(row.Across, row.Down);

            Assert.Equal(0, presses);
            Assert.Equal(0, closes);
            Assert.Empty(taps);

            host.Place(host.Placement with { ClickThrough = false });
            PressAt(dictate.Across, dictate.Down);
            PressAt(close.Across, close.Down);

            Assert.Equal(1, presses);
            Assert.Equal(1, closes);
        });
    }

    private static (float Across, float Down)? FindDictate(OverlayHost host)
        => FindTarget(host, t => t is OverlayTarget.DictateButton);

    private static (float Across, float Down)? FindTarget(OverlayHost host, Func<OverlayTarget?, bool> wanted)
    {
        // Sweep the panel for the button, using the host's own hit testing, and aim at the middle of what
        // answers: a ray aimed at the first point can be read as just off the button's edge.
        var found = new List<(float Across, float Down)>();

        for (var down = 0.01f; down < 1f; down += 0.01f)
        {
            for (var across = 0.02f; across < 1f; across += 0.02f)
            {
                if (wanted(host.TargetAt(across, down)))
                    found.Add((across, down));
            }
        }

        if (found.Count == 0)
            return null;

        return (
            (found.Min(at => at.Across) + found.Max(at => at.Across)) / 2,
            (found.Min(at => at.Down) + found.Max(at => at.Down)) / 2);
    }

    [Fact]
    public void APictureArrivingLateDrawsThePanelAgainOnceAtTheNextPoll()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            var asked = 0;
            host.GroupIcon = _ =>
            {
                asked++;
                return null;
            };
            runtime.Tracking = OverlayTracking.None;
            host.PollInput(TimeSpan.Zero);

            // The same screen again looks the same, so it is not built again.
            host.Update(Roster(3));
            Assert.Equal(0, asked);

            host.PictureArrived();
            host.PictureArrived();
            Assert.Equal(0, asked);

            host.PollInput(TimeSpan.FromMilliseconds(50));
            host.PollInput(TimeSpan.FromMilliseconds(100));
            Assert.Equal(1, asked);
        });
    }

    [Fact]
    public void TheHeadsetKeepsYourOwnRowAtTheTop()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build(30);
            host.Update(Roster(30) with { ModeratorId = "usr_5" });

            Assert.True(host.Showing.PinOwnRow);
            Assert.NotNull(host.Showing.ScrollOffset);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);
            var mine = FindRow(host, "usr_5");
            var other = FindRow(host, "usr_1");

            for (var i = 1; i <= 10; i++)
            {
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(other.Across, other.Down), scroll: new Vector2(0, -1)));
                host.PollInput(TimeSpan.FromMilliseconds(10 * i));
            }

            Assert.True(host.ListOffset > 0);
            Assert.Equal(mine, FindRow(host, "usr_5"));
        });
    }

    [Fact]
    public void ALongPersonCardScrollsKeepsItsPlaceAndStartsAtTheTopForAnotherPerson()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            host.Update(LongCard("usr_0"));
            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);
            var card = FindCard(host);

            for (var i = 1; i <= 3; i++)
            {
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(card.Across, card.Down), scroll: new Vector2(0, -1)));
                host.PollInput(TimeSpan.FromMilliseconds(30 * i));
            }

            var scrolledTo = host.ListOffset;
            Assert.True(scrolledTo > 0);

            host.Update(LongCard("usr_0") with { AvatarProblem = "Could not mark that avatar." });
            Assert.Equal(scrolledTo, host.ListOffset, 3);

            host.Update(LongCard("usr_1"));
            Assert.Equal(0, host.ListOffset);
        });
    }

    [Fact]
    public void ATapOnAButtonOfACardThatScrollsPressesItWhenTheTriggerComesUp()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            host.Update(LongCard("usr_0"));
            var taps = new List<OverlayTarget?>();
            host.Tapped += taps.Add;
            ScrollToTheEnd(host, runtime);
            var button = FindButton(host, new OverlayTarget.CopyName());

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(button.Across, button.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(1200));

            // The card scrolls, so the press waits to be told from a drag.
            Assert.Empty(taps);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(button.Across, button.Down)));
            host.PollInput(TimeSpan.FromMilliseconds(1300));

            Assert.Equal([new OverlayTarget.CopyName()], taps);
        });
    }

    [Fact]
    public void AButtonOfAShortCardIsPressedAsTheTriggerGoesDownAndAWobbleStillTapsOnce()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            host.Update(Roster(3) with
            {
                Page = OverlayPage.Person,
                Person = new UserSummary("usr_0", "Someone", RosterStanding.Member, 0, null, [], []),
            });
            var taps = new List<OverlayTarget?>();
            host.Tapped += taps.Add;

            runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
            host.PollInput(TimeSpan.Zero);
            var button = FindButton(host, new OverlayTarget.CopyName());

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(button.Across, button.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(50));

            Assert.Equal([new OverlayTarget.CopyName()], taps);

            // Further than the drag dead zone, with the trigger still held.
            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(button.Across, button.Down + 0.02f), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(100));
            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(button.Across, button.Down + 0.02f)));
            host.PollInput(TimeSpan.FromMilliseconds(150));

            Assert.Equal([new OverlayTarget.CopyName()], taps);
        });
    }

    [Fact]
    public void ADragThatStartsOnACardButtonMovesTheCardAndPressesNothing()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            host.Update(LongCard("usr_0"));
            var taps = new List<OverlayTarget?>();
            host.Tapped += taps.Add;
            ScrollToTheEnd(host, runtime);
            var end = host.ListOffset;
            var button = FindButton(host, new OverlayTarget.CopyName());

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(button.Across, button.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(1200));

            // The ray goes down the panel with the trigger held: the card goes with it, back towards its top.
            for (var i = 1; i <= 3; i++)
            {
                runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(button.Across, button.Down + (0.04f * i)), click: true));
                host.PollInput(TimeSpan.FromMilliseconds(1200 + (10 * i)));
            }

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(button.Across, button.Down + 0.12f)));
            host.PollInput(TimeSpan.FromMilliseconds(1240));

            Assert.True(host.ListOffset < end);
            Assert.Empty(taps);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStickPushWhileTheTriggerIsHeldOnACardDropsTheClick(bool inTheReleasePoll)
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            host.Update(LongCard("usr_0"));
            var taps = new List<OverlayTarget?>();
            host.Tapped += taps.Add;
            ScrollToTheEnd(host, runtime);
            var end = host.ListOffset;
            var button = FindButton(host, new OverlayTarget.CopyName());
            var aim = AimAtPanel(button.Across, button.Down);
            var up = new Vector2(0, 1);

            runtime.Tracking = Hands.RightOnly(Hands.Hand(aim, click: true));
            host.PollInput(TimeSpan.FromMilliseconds(1200));

            if (!inTheReleasePoll)
            {
                runtime.Tracking = Hands.RightOnly(Hands.Hand(aim, click: true, scroll: up));
                host.PollInput(TimeSpan.FromMilliseconds(1300));
            }

            runtime.Tracking = Hands.RightOnly(Hands.Hand(aim, scroll: inTheReleasePoll ? up : default));
            host.PollInput(TimeSpan.FromMilliseconds(1400));

            Assert.True(host.ListOffset < end);
            Assert.Empty(taps);
        });
    }

    [Fact]
    public void ARedrawThatMovesTheCardWhileTheTriggerIsHeldDropsTheClick()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            host.Update(LongCard("usr_0") with { AvatarProblem = null });
            var taps = new List<OverlayTarget?>();
            host.Tapped += taps.Add;
            ScrollToTheEnd(host, runtime);
            var end = host.ListOffset;
            var button = FindButton(host, new OverlayTarget.CopyName());

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(button.Across, button.Down), click: true));
            host.PollInput(TimeSpan.FromMilliseconds(1200));

            // One more line on the card: at the same offset, everything under it is lower.
            host.Update(LongCard("usr_0"));
            Assert.NotEqual(button, FindButton(host, new OverlayTarget.CopyName()));

            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(button.Across, button.Down)));
            host.PollInput(TimeSpan.FromMilliseconds(1300));

            Assert.Equal(end, host.ListOffset, 3);
            Assert.Empty(taps);
        });
    }

    /// <summary>The right stick held down over the open card until it is at its end, then let go.</summary>
    private static void ScrollToTheEnd(OverlayHost host, AttachedRuntime runtime)
    {
        runtime.Tracking = Hands.RightOnly(Hands.Hand(Aim(Centre)));
        host.PollInput(TimeSpan.Zero);
        var card = FindCard(host);

        for (var i = 1; i <= 10; i++)
        {
            runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(card.Across, card.Down), scroll: new Vector2(0, -1)));
            host.PollInput(TimeSpan.FromMilliseconds(100 * i));
        }

        runtime.Tracking = Hands.RightOnly(Hands.Hand(AimAtPanel(card.Across, card.Down)));
        host.PollInput(TimeSpan.FromMilliseconds(1100));

        Assert.True(host.ListOffset > 0);
    }

    /// <summary>The middle of what can be seen of a button, so a ray there is well inside it.</summary>
    private static (float Across, float Down) FindButton(OverlayHost host, OverlayTarget wanted)
    {
        var across = new List<float>();
        var down = new List<float>();

        for (var y = 0.005f; y < 1f; y += 0.01f)
        {
            for (var x = 0.005f; x < 1f; x += 0.01f)
            {
                if (wanted.Equals(host.TargetAt(x, y)))
                {
                    across.Add(x);
                    down.Add(y);
                }
            }
        }

        if (across.Count == 0)
            throw new InvalidOperationException($"No {wanted} on the panel.");

        return ((across.Min() + across.Max()) / 2, (down.Min() + down.Max()) / 2);
    }

    /// <summary>
    /// A card with every line it can have, under the health banner and a flagged join alert: much taller than
    /// the room they leave it.
    /// </summary>
    private static OverlayScreen LongCard(string subjectId) => Roster(3) with
    {
        Health = "Modbot cannot reach the server.",
        Alert = new FlaggedJoinAlert("alert_1", "usr_9", "Another person", "39911", "Kicked before", 1, DateTimeOffset.UnixEpoch),
        Page = OverlayPage.Person,
        Person = new UserSummary(subjectId, "Someone", RosterStanding.Flagged, 0, DateTimeOffset.UnixEpoch, ["Kicked before"], ["Visitor"],
            TimesSeen: 12, FirstSeenAt: DateTimeOffset.UnixEpoch, NoteCount: 2, LastAction: "Ban", LastActionAt: DateTimeOffset.UnixEpoch,
            Watched: true, AvatarName: "An avatar", AvatarListed: true),
        AvatarProblem = "Could not mark the avatar.",
    };

    private static (float Across, float Down) FindCard(OverlayHost host)
    {
        for (var down = 0.02f; down < 1f; down += 0.01f)
        {
            if (host.TargetAt(0.3f, down) is OverlayTarget.PersonCard)
                return (0.3f, down);
        }

        throw new InvalidOperationException("No person card on the panel.");
    }

    private static (float Across, float Down) FindRow(OverlayHost host, string subjectId)
    {
        // Sweep the panel for the row, using the host's own hit testing.
        for (var down = 0.02f; down < 1f; down += 0.01f)
        {
            if (host.TargetAt(0.3f, down) is OverlayTarget.Person { SubjectId: var id } && id == subjectId)
                return (0.3f, down);
        }

        throw new InvalidOperationException($"No row for {subjectId} on the panel.");
    }

    private static Pose AimAtPanel(float across, float down)
    {
        var width = OverlayPlacement.Default.Width;
        var target = Centre + new Vector3((across - 0.5f) * width, (0.5f - down) * width, 0);
        return Aim(target);
    }
}
