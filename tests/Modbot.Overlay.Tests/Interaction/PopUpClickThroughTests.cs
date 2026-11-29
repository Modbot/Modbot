using System.Numerics;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Views;
using Modbot.TestSupport;

namespace Modbot.Overlay.Tests.Interaction;

/// <summary>
/// The hand's one rule on the headset's pop-up panel: with the plain hand the pop-up and its
/// buttons take a hand's clicks, with the slashed hand everything passes through but the bar.
/// </summary>
public class PopUpClickThroughTests
{
    private sealed class FakeSurface(int size) : IOverlaySurface
    {
        public int Width => size;

        public int Height => size;

        public nint TextureHandle => 1;

        public ReadOnlyMemory<byte> Pixels => ReadOnlyMemory<byte>.Empty;

        public void Upload(ReadOnlySpan<byte> bgra)
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class AttachedRuntime : IOverlayRuntime
    {
        public OverlayRuntimeStatus Status { get; private set; } = new(OverlayRuntimeState.NotStarted);

        public OverlayTracking Tracking { get; set; } = OverlayTracking.None;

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

        public void Place(OverlayPlacement placement)
        {
        }

        public void Dispose()
        {
        }
    }

    private static (float Across, float Down) Middle(NotificationHost host, Func<OverlayTarget?, bool> wanted)
    {
        var hits = new List<(float Across, float Down)>();
        for (var y = 0; y < 128; y++)
        {
            for (var x = 0; x < 128; x++)
            {
                var (across, down) = ((x + 0.5f) / 128f, (y + 0.5f) / 128f);
                if (wanted(host.TargetAt(across, down)))
                    hits.Add((across, down));
            }
        }

        Assert.NotEmpty(hits);
        return (hits.Average(h => h.Across), hits.Average(h => h.Down));
    }

    private static void Point(NotificationHost host, AttachedRuntime runtime, (float Across, float Down) spot, bool trigger, double ms)
    {
        var placement = host.Placement;
        var at = new Vector3(
            placement.Offset.X + ((spot.Across - 0.5f) * placement.Width),
            placement.Offset.Y - ((spot.Down - 0.5f) * placement.Width),
            placement.Offset.Z);

        runtime.Tracking = Hands.RightOnly(Hands.Hand(Hands.AimingAt(Vector3.Zero, at), click: trigger));
        host.PollInput(TimeSpan.FromMilliseconds(ms));
    }

    private static NotificationScreen UpdateCard()
    {
        var clock = new FakeClock();
        var popUps = new PopUps(clock);
        new UpdatePrompt(popUps, clock, () => Task.FromResult(true)).ShowTest("1.2.3");
        return new NotificationScreen(popUps.Current());
    }

    // The two texture sizes: the design size, and the bigger one the app really draws into.
    [Theory]
    [InlineData(NotifyOverlaySettings.PanelPixels, false, false)]
    [InlineData(NotifyOverlaySettings.PanelPixels, true, false)]
    [InlineData(OverlayHost.NotificationTexture, false, false)]
    [InlineData(OverlayHost.NotificationTexture, false, true)]
    [InlineData(OverlayHost.NotificationTexture, true, false)]
    [InlineData(OverlayHost.NotificationTexture, true, true)]
    public void WithThePlainHandTheUpdateCardsButtonsAreAnsweredInAndOutOfEditMode(int texture, bool editMode, bool locked)
    {
        AvaloniaTestHost.Run(() =>
        {
            var runtime = new AttachedRuntime();
            using var host = new NotificationHost(
                runtime,
                new FakeSurface(texture),
                new AvaloniaFrameRenderer(texture, texture),
                NotifyOverlaySettings.Default.ToPlacement() with { ClickThrough = false, Locked = locked });
            var answers = new List<(string Id, bool Yes)>();
            host.PopUpAnswered += (id, yes) => answers.Add((id, yes));
            runtime.Start();
            host.Start();
            host.EditMode = editMode;
            host.Update(UpdateCard());

            var yes = Middle(host, t => t is OverlayTarget.AnswerPopUp { Yes: true });
            Point(host, runtime, yes, false, 0);
            Assert.Equal(new OverlayTarget.AnswerPopUp(UpdatePrompt.CardId, true), host.LitUp);
            Point(host, runtime, yes, true, 40);

            var no = Middle(host, t => t is OverlayTarget.AnswerPopUp { Yes: false });
            Point(host, runtime, no, false, 80);
            Point(host, runtime, no, true, 120);

            Assert.Equal([(UpdatePrompt.CardId, true), (UpdatePrompt.CardId, false)], answers);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WithTheSlashedHandTheUpdateCardsButtonsLetTheHandThrough(bool editMode, bool locked)
    {
        AvaloniaTestHost.Run(() =>
        {
            const int Texture = OverlayHost.NotificationTexture;
            var runtime = new AttachedRuntime();
            using var host = new NotificationHost(
                runtime,
                new FakeSurface(Texture),
                new AvaloniaFrameRenderer(Texture, Texture),
                NotifyOverlaySettings.Default.ToPlacement() with { ClickThrough = true, Locked = locked });
            var answers = new List<(string Id, bool Yes)>();
            host.PopUpAnswered += (id, yes) => answers.Add((id, yes));
            runtime.Start();
            host.Start();
            host.EditMode = editMode;
            host.Update(UpdateCard());

            var ms = 0.0;
            foreach (var wanted in new[] { true, false })
            {
                var button = Middle(host, t => t is OverlayTarget.AnswerPopUp answer && answer.Yes == wanted);
                Point(host, runtime, button, false, ms += 40);
                Assert.Null(host.LitUp);
                Point(host, runtime, button, true, ms += 40);
            }

            Assert.Empty(answers);

            if (!editMode)
                return;

            // The bar still answers, so the hand can be switched back.
            var hand = Middle(host, t => t is OverlayTarget.ClickThrough);
            Point(host, runtime, hand, false, ms += 40);
            Point(host, runtime, hand, true, ms += 40);
            Assert.False(host.Placement.ClickThrough);
        });
    }
}
