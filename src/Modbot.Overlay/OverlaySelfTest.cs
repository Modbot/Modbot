using System.Numerics;
using System.Text.Json.Nodes;
using Modbot.Companion.Overlay;
using Modbot.Core.Time;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Views;

namespace Modbot.Overlay;

/// <summary>How one line of the self-test went.</summary>
public enum SelfTestRowOutcome
{
    Passed,
    Failed,

    /// <summary>Not tried, or nothing to try it on. Never counts against the run.</summary>
    Skipped,
}

/// <summary>How the whole self-test went.</summary>
public enum SelfTestOutcome
{
    Passed,
    Failed,

    /// <summary>SteamVR was not there, or went away: nothing was learned about the panel.</summary>
    CouldNotRun,
}

/// <summary>One line of the self-test: what was tried, how it went, and why when it did not pass.</summary>
public sealed record SelfTestRow(string Name, SelfTestRowOutcome Outcome, string? Reason = null);

/// <summary>The finished self-test.</summary>
public sealed record SelfTestReport(SelfTestOutcome Outcome, IReadOnlyList<SelfTestRow> Rows);

/// <summary>Where the self-test is: the lines done so far, and what the moderator is asked to do right now, if anything.</summary>
public sealed record SelfTestProgress(IReadOnlyList<SelfTestRow> Rows, string? Asking);

/// <summary>
/// Puts up a test panel of its own in SteamVR and tries every move a moderator makes with a headset
/// panel on it, with a made-up hand: draw it, place it, pick it up, lock it, let rays through it, send it
/// home, save its spot. One line is a real grip (the moderator squeezes the controller); that line is
/// skipped when nobody squeezes in time. The real panels are never touched: the test panel has a key of
/// its own, and it is taken down at the end whatever happened.
/// </summary>
/// <remarks>
/// Runs on the UI thread, like <see cref="OverlayHost"/>. The self-test owns the runtime, the surface and
/// the renderer it is given and disposes them. Time is the made-up hand's own count and the clock it is
/// given, never the system's.
/// </remarks>
public sealed class OverlaySelfTest
{
    private const string SteamVrFound = "SteamVR found";
    private const string PanelDrawn = "Panel drawn";
    private const string PanelPlaced = "Panel placed";
    private const string ControllersRead = "Controllers read";
    private const string PickedUpAndMoved = "Picked up and moved";
    private const string LockedName = "Locked";
    private const string ClickThroughName = "Click-through";
    private const string TwoQuickGrips = "Two quick grips";
    private const string SpotRemembered = "Spot remembered";
    private const string YourGrip = "Your grip";
    private const string PutBack = "Put back";

    private const string GripAsk = "Grab the test panel";

    /// <summary>How many polls the made-up hand gets to finish what it was told, before the line fails.</summary>
    private const int MostPolls = 1000;

    private static readonly TimeSpan s_step = TimeSpan.FromMilliseconds(33);

    private static readonly Vector3 s_carriedTo = new(0.3f, 0.1f, -1.2f);

    private readonly IOverlayRuntime _runtime;
    private readonly IOverlaySurface _surface;
    private readonly IFrameRenderer _renderer;
    private readonly IModbotClock _clock;
    private readonly TimeSpan _squeezeWait;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <param name="runtime">The test panel's runtime; see <see cref="OpenVrOverlayRuntime.ForSelfTest"/>.</param>
    /// <param name="squeezeWait">How long to wait for a real grip. Null waits twenty seconds.</param>
    /// <param name="delay">How to wait between looks at the controllers. Null is <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    public OverlaySelfTest(
        IOverlayRuntime runtime,
        IOverlaySurface surface,
        IFrameRenderer renderer,
        IModbotClock clock,
        TimeSpan? squeezeWait = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _runtime = runtime;
        _surface = surface;
        _renderer = renderer;
        _clock = clock;
        _squeezeWait = squeezeWait ?? TimeSpan.FromSeconds(20);
        _delay = delay ?? Task.Delay;
    }

    /// <summary>
    /// The self-test as the button and the test remote run it: on the real SteamVR, drawing the way the
    /// main panel does, with a test panel of its own.
    /// </summary>
    public static OverlaySelfTest ForThisPc(IModbotClock clock, int resolution = OverlayHost.DefaultResolution)
        => new(
            OpenVrOverlayRuntime.ForSelfTest(),
            OperatingSystem.IsWindows()
                ? D3D11OverlaySurface.Create(resolution, resolution)
                : new MemoryOverlaySurface(resolution, resolution),
            new AvaloniaFrameRenderer(resolution, resolution),
            clock);

    /// <summary>The lines of a report, in the order they are done.</summary>
    public static IReadOnlyList<string> RowNames { get; } =
    [
        SteamVrFound,
        PanelDrawn,
        PanelPlaced,
        ControllersRead,
        PickedUpAndMoved,
        LockedName,
        ClickThroughName,
        TwoQuickGrips,
        SpotRemembered,
        YourGrip,
        PutBack,
    ];

    /// <summary>Raised after each line is added, and when the grip question goes up and comes down.</summary>
    public event Action<SelfTestProgress>? Progress;

    /// <summary>Runs every line once and takes the test panel down. UI thread only.</summary>
    public async Task<SelfTestReport> RunAsync(CancellationToken ct = default)
    {
        var rows = new List<SelfTestRow>();
        var saved = new List<OverlayPlacement>();
        var taps = new List<OverlayTarget?>();
        var made = new MadeUpHand();
        var now = TimeSpan.FromSeconds(10);
        string? stop = null;
        var lostSteamVr = false;
        OverlayPlacement? carried = null;
        var built = false;
        OverlayHost host = null!;

        void Add(string name, SelfTestRowOutcome outcome, string? reason = null)
        {
            rows.Add(new SelfTestRow(name, outcome, reason));
            Progress?.Invoke(new SelfTestProgress([.. rows], null));
        }

        // Looks at what SteamVR has said, and stops the run if it has gone.
        void Check()
        {
            host.Poll();
            if (host.Status.State is not OverlayRuntimeState.Running)
                throw new StopRun("SteamVR closed during the test");
        }

        void PollOnce()
        {
            Check();
            now += s_step;
            host.PollInput(now);
        }

        void Drain()
        {
            for (var i = 0; i < MostPolls && made.Pending > 0; i++)
                PollOnce();

            Expect(made.Pending == 0, "The test hand never finished");
        }

        void Carry()
        {
            made.Grab();
            Drain();
            made.Move(s_carriedTo);
            Drain();
        }

        // One line: skipped once the run has stopped, failed when its own check says so, skipped and the run
        // stopped when SteamVR goes away under it.
        void Line(string name, Func<(SelfTestRowOutcome Outcome, string? Reason)> body)
        {
            if (stop is not null)
            {
                Add(name, SelfTestRowOutcome.Skipped, stop);
                return;
            }

            try
            {
                var (outcome, reason) = body();
                Add(name, outcome, reason);
            }
            catch (StepFailed failed)
            {
                made.Forget();
                Add(name, SelfTestRowOutcome.Failed, failed.Message);
            }
            catch (StopRun lost)
            {
                stop = lost.Message;
                lostSteamVr = true;
                Add(name, SelfTestRowOutcome.Skipped, lost.Message);
            }
        }

        try
        {
            host = new OverlayHost(_runtime, _surface, _renderer, OverlayPlacement.StraightAhead);
            built = true;
            host.MadeUp = made;
            host.PlacementChanged += saved.Add;
            host.Tapped += taps.Add;

            var started = host.Start();
            if (started.State is OverlayRuntimeState.Running)
            {
                Add(SteamVrFound, SelfTestRowOutcome.Passed);
            }
            else
            {
                stop = "SteamVR was not found";
                lostSteamVr = true;
                Add(SteamVrFound, SelfTestRowOutcome.Failed, started.Detail ?? $"SteamVR said {started.State}");
            }

            Line(PanelDrawn, () =>
            {
                Check();
                host.Update(Screen());
                Expect(host.FramesDrawn > 0, "Nothing was drawn");
                Expect(_runtime.Submit(_surface), "SteamVR did not take the picture");
                return Passed();
            });

            Line(PanelPlaced, () =>
            {
                Check();
                host.Place(OverlayPlacement.StraightAhead);
                Check();
                Expect(host.Placement.Anchor == OverlayAnchor.Head, "The panel is not on the head");
                Expect(host.Placement.Offset == OverlayPlacement.StraightAhead.Offset, "The panel is not straight ahead");
                return Passed();
            });

            Line(ControllersRead, () =>
            {
                Check();
                return _runtime.ReadTracking().Head != Pose.Identity
                    ? Passed()
                    : (SelfTestRowOutcome.Skipped, "No headset is tracked");
            });

            Line(PickedUpAndMoved, () =>
            {
                var before = host.Placement;
                var savedBefore = saved.Count;

                made.Grab();
                Drain();
                Expect(host.Holding is not null, "The panel was not picked up");

                made.Move(s_carriedTo);
                Drain();
                Expect(host.Placement != before, "The panel did not move");

                made.Release();
                Drain();
                Expect(host.Holding is null, "The panel was not let go");
                Expect(saved.Count > savedBefore, "The new spot was not saved");

                carried = host.Placement;
                return Passed();
            });

            Line(LockedName, () =>
            {
                host.Place(host.Placement with { Locked = true, ClickThrough = false });
                var before = host.Placement;
                var savedBefore = saved.Count;

                Carry();
                made.Release();
                Drain();

                Expect(host.Holding is null, "A locked panel was picked up");
                Expect(host.Placement == before, "A locked panel moved");
                Expect(saved.Count == savedBefore, "A locked panel saved a new spot");

                host.Place(host.Placement with { Locked = false });
                return Passed();
            });

            Line(ClickThroughName, () =>
            {
                host.Place(host.Placement with { Locked = false, ClickThrough = false });
                if (FindPerson(host) is not { } row)
                    return (SelfTestRowOutcome.Skipped, "No row to tap");

                var tapsBefore = taps.Count;
                made.Tap(row.Across, row.Down);
                Drain();
                Expect(taps.Count > tapsBefore, "A tap on the panel was not heard");

                host.Place(host.Placement with { ClickThrough = true });
                var tapsThrough = taps.Count;
                made.Tap(row.Across, row.Down);
                Drain();
                Expect(taps.Count == tapsThrough, "A panel letting rays through still took a tap");

                host.Place(host.Placement with { ClickThrough = false });
                return Passed();
            });

            Line(TwoQuickGrips, () =>
            {
                host.Place(host.Placement with { Locked = false, ClickThrough = false });

                made.Grab();
                made.Release();
                made.Grab();
                Drain();

                Expect(host.Placement.Anchor == OverlayAnchor.Head, "The panel did not go back on the head");
                Expect(host.Placement.Offset == OverlayPlacement.Default.Offset, "The panel did not go back to its own spot");

                made.Release();
                Drain();
                made.Forget();
                return Passed();
            });

            Line(SpotRemembered, () =>
            {
                if (carried is null)
                    return (SelfTestRowOutcome.Skipped, "No spot was saved");

                var again = OverlayPlacement.FromJson(JsonNode.Parse(carried.ToJson().ToJsonString()));
                Expect(again == carried, "The saved spot does not read back the same");
                return Passed();
            });

            // The real grip waits, so it is not a plain line: the run looks at the controllers until a hand
            // squeezes or the time is up.
            if (stop is not null)
            {
                Add(YourGrip, SelfTestRowOutcome.Skipped, stop);
            }
            else
            {
                try
                {
                    made.Forget();
                    Progress?.Invoke(new SelfTestProgress([.. rows], GripAsk));
                    var deadline = _clock.UtcNow + _squeezeWait;
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        Check();

                        var tracking = _runtime.ReadTracking();
                        if (tracking.Left.Tracked && tracking.Left.Grab)
                        {
                            Add(YourGrip, SelfTestRowOutcome.Passed, "Left hand");
                            break;
                        }

                        if (tracking.Right.Tracked && tracking.Right.Grab)
                        {
                            Add(YourGrip, SelfTestRowOutcome.Passed, "Right hand");
                            break;
                        }

                        if (_clock.UtcNow >= deadline)
                        {
                            Add(YourGrip, SelfTestRowOutcome.Skipped, $"No squeeze in {(int)_squeezeWait.TotalSeconds} seconds");
                            break;
                        }

                        await _delay(s_step, ct);
                    }
                }
                catch (StopRun lost)
                {
                    stop = lost.Message;
                    lostSteamVr = true;
                    Add(YourGrip, SelfTestRowOutcome.Skipped, lost.Message);
                }
                finally
                {
                    Progress?.Invoke(new SelfTestProgress([.. rows], null));
                }
            }
        }
        finally
        {
            // The test panel comes down whatever happened, and the self-test owns what it was built on.
            if (built)
            {
                host.Dispose();
            }
            else
            {
                _runtime.Dispose();
                _surface.Dispose();
                _renderer.Dispose();
            }
        }

        Add(PutBack, SelfTestRowOutcome.Passed);

        var outcome = lostSteamVr
            ? SelfTestOutcome.CouldNotRun
            : rows.Any(row => row.Outcome is SelfTestRowOutcome.Failed) ? SelfTestOutcome.Failed : SelfTestOutcome.Passed;
        return new SelfTestReport(outcome, rows);
    }

    private static (SelfTestRowOutcome Outcome, string? Reason) Passed() => (SelfTestRowOutcome.Passed, null);

    private static void Expect(bool ok, string reason)
    {
        if (!ok)
            throw new StepFailed(reason);
    }

    /// <summary>A screen with a few people on it, so there is a row to tap.</summary>
    private static OverlayScreen Screen() => new(
        "Test panel",
        new Cached<InstanceContext>(
            new InstanceContext("0", [.. Enumerable.Range(0, 3).Select(i => new RosterMember($"{TestPeople.Prefix}self-test-{i}", $"Test person {i}", RosterStanding.Member, 0, []))]),
            Freshness.Fresh,
            TimeSpan.Zero),
        Freshness.Fresh);

    /// <summary>The first point on the panel where a person's row is drawn, or null when none is.</summary>
    private static (float Across, float Down)? FindPerson(OverlayHost host)
    {
        for (var y = 0; y < host.Height; y += 4)
        {
            for (var x = host.Width / 4; x < host.Width; x += host.Width / 4)
            {
                var across = x / (float)host.Width;
                var down = y / (float)host.Height;
                if (host.TargetAt(across, down) is OverlayTarget.Person)
                    return (across, down);
            }
        }

        return null;
    }

    /// <summary>A line's own check said no.</summary>
    private sealed class StepFailed(string reason) : Exception(reason);

    /// <summary>SteamVR went away, so no line after this one can be tried.</summary>
    private sealed class StopRun(string reason) : Exception(reason);
}
