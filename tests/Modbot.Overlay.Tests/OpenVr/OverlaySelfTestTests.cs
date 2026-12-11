using System.Numerics;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Tests.OpenVr.StandIn;
using Modbot.TestSupport;

namespace Modbot.Overlay.Tests.OpenVr;

/// <summary>
/// The self-test against the stand-in for SteamVR: every line passes when everything is there, and each
/// way a headset goes missing is told apart from a panel that does not work. The real panels sit beside
/// it untouched.
/// </summary>
[Collection(OpenVrCollection.Name)]
public class OverlaySelfTestTests
{
    private const int Size = 512;

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(1);

    private static OverlaySelfTest Build(OpenVrSession session, FakeClock clock)
        => new(
            OpenVrOverlayRuntime.ForSelfTest(session),
            new MemoryOverlaySurface(Size, Size),
            new AvaloniaFrameRenderer(Size, Size),
            clock,
            Wait,
            (span, _) =>
            {
                clock.Advance(span);
                return Task.CompletedTask;
            });

    private static StandInSteamVr Headset(bool tracked = true)
    {
        var standIn = new StandInSteamVr();
        standIn.Attach();
        standIn.Head(tracked ? new Pose(new Vector3(0, 1.6f, 0), Quaternion.Identity) : null);
        return standIn;
    }

    private static SelfTestRowOutcome Outcome(SelfTestReport report, string name)
        => Assert.Single(report.Rows, row => row.Name == name).Outcome;

    [Fact]
    public void EveryLineOfTheReportIsThereInOrder()
    {
        AvaloniaTestHost.Run(() =>
        {
            using var standIn = Headset();
            var clock = new FakeClock();
            var test = Build(new OpenVrSession(standIn), clock);
            test.Progress += progress =>
            {
                if (progress.Asking is not null)
                    standIn.HandAt(Hand.Right, new Pose(new Vector3(0.2f, 1.2f, -0.3f), Quaternion.Identity), squeeze: 1f);
            };

            var report = test.RunAsync().GetAwaiter().GetResult();

            Assert.Equal(OverlaySelfTest.RowNames, report.Rows.Select(row => row.Name));
        });
    }

    [Fact]
    public void WithSteamVrAndAHeadsetAndASqueezeEveryLinePassesAndTheTestPanelIsTakenDown()
    {
        AvaloniaTestHost.Run(() =>
        {
            using var standIn = Headset();
            var clock = new FakeClock();
            var test = Build(new OpenVrSession(standIn), clock);
            var asked = new List<string?>();
            test.Progress += progress =>
            {
                asked.Add(progress.Asking);
                if (progress.Asking is not null)
                    standIn.HandAt(Hand.Right, new Pose(new Vector3(0.2f, 1.2f, -0.3f), Quaternion.Identity), squeeze: 1f);
            };

            var report = test.RunAsync().GetAwaiter().GetResult();

            Assert.Equal(SelfTestOutcome.Passed, report.Outcome);
            Assert.All(report.Rows, row => Assert.True(row.Outcome is SelfTestRowOutcome.Passed, $"{row.Name}: {row.Reason}"));
            Assert.Equal("Right hand", Assert.Single(report.Rows, row => row.Name == "Your grip").Reason);
            Assert.Contains("Grab the test panel", asked);
            Assert.Null(asked[^1]);

            var overlay = standIn.OverlayOf(OpenVrOverlayRuntime.SelfTestOverlayKey);
            Assert.NotNull(overlay);
            Assert.True(overlay.Destroyed);
            Assert.Contains($"DestroyOverlay {OpenVrOverlayRuntime.SelfTestOverlayKey}", standIn.Calls);
            Assert.Empty(standIn.Problems);
        });
    }

    [Fact]
    public void TheRealMainPanelIsNeitherMovedNorHiddenNorDestroyed()
    {
        AvaloniaTestHost.Run(() =>
        {
            using var standIn = Headset();
            var clock = new FakeClock();
            var session = new OpenVrSession(standIn);
            using var real = new OpenVrOverlayRuntime(OverlayKind.Main, session: session);
            real.Start();
            var panel = standIn.OverlayOf(OpenVrOverlayRuntime.OverlayKey);
            Assert.NotNull(panel);
            var transforms = panel.TransformCount;
            var pictures = panel.PictureCount;
            var visible = panel.Visible;
            var callsBefore = standIn.Calls.Count;

            Build(session, clock).RunAsync().GetAwaiter().GetResult();

            Assert.False(panel.Destroyed);
            Assert.Equal(transforms, panel.TransformCount);
            Assert.Equal(pictures, panel.PictureCount);
            Assert.Equal(visible, panel.Visible);
            Assert.DoesNotContain(
                standIn.Calls.Skip(callsBefore),
                call => call.EndsWith(OpenVrOverlayRuntime.OverlayKey, StringComparison.Ordinal));
        });
    }

    [Fact]
    public void WithNoHeadsetTrackedTheControllerLineIsSkippedAndTheRestPass()
    {
        AvaloniaTestHost.Run(() =>
        {
            using var standIn = Headset(tracked: false);
            var clock = new FakeClock();
            var test = Build(new OpenVrSession(standIn), clock);
            test.Progress += progress =>
            {
                if (progress.Asking is not null)
                    standIn.HandAt(Hand.Left, new Pose(new Vector3(-0.2f, 1.2f, -0.3f), Quaternion.Identity), squeeze: 1f);
            };

            var report = test.RunAsync().GetAwaiter().GetResult();

            Assert.Equal(SelfTestRowOutcome.Skipped, Outcome(report, "Controllers read"));
            Assert.Equal(SelfTestOutcome.Passed, report.Outcome);
            Assert.All(
                report.Rows.Where(row => row.Name != "Controllers read"),
                row => Assert.True(row.Outcome is SelfTestRowOutcome.Passed, $"{row.Name}: {row.Reason}"));
        });
    }

    [Fact]
    public void WhenNobodySqueezesTheGripLineIsSkippedAndTheRunStillPasses()
    {
        AvaloniaTestHost.Run(() =>
        {
            using var standIn = Headset();
            var clock = new FakeClock();
            var started = clock.UtcNow;

            var report = Build(new OpenVrSession(standIn), clock).RunAsync().GetAwaiter().GetResult();

            Assert.Equal(SelfTestRowOutcome.Skipped, Outcome(report, "Your grip"));
            Assert.Equal(SelfTestOutcome.Passed, report.Outcome);
            Assert.True(clock.UtcNow - started >= Wait);
        });
    }

    [Fact]
    public void WhenSteamVrClosesMidRunTheRunCouldNotRunAndTheLaterLinesAreSkipped()
    {
        AvaloniaTestHost.Run(() =>
        {
            using var standIn = Headset();
            var clock = new FakeClock();
            var test = Build(new OpenVrSession(standIn), clock);
            var closed = false;
            test.Progress += progress =>
            {
                if (!closed && progress.Rows.Any(row => row.Name == "Panel placed"))
                {
                    closed = true;
                    standIn.SteamVrCloses();
                }
            };

            var report = test.RunAsync().GetAwaiter().GetResult();

            Assert.Equal(SelfTestOutcome.CouldNotRun, report.Outcome);
            Assert.Equal(SelfTestRowOutcome.Passed, Outcome(report, "Panel placed"));
            foreach (var name in OverlaySelfTest.RowNames.Skip(3).Where(name => name != "Put back"))
                Assert.Equal(SelfTestRowOutcome.Skipped, Outcome(report, name));

            Assert.Equal(SelfTestRowOutcome.Passed, Outcome(report, "Put back"));
        });
    }

    [Fact]
    public void WithoutSteamVrTheFirstLineFailsTheRunCouldNotRunAndNothingIsPutUp()
    {
        AvaloniaTestHost.Run(() =>
        {
            using var standIn = new StandInSteamVr();
            var clock = new FakeClock();

            var report = Build(new OpenVrSession(standIn), clock).RunAsync().GetAwaiter().GetResult();

            Assert.Equal(SelfTestOutcome.CouldNotRun, report.Outcome);
            Assert.Equal(SelfTestRowOutcome.Failed, Outcome(report, "SteamVR found"));
            Assert.Empty(standIn.Overlays);
        });
    }
}
