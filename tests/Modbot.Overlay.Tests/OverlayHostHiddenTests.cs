using System.Numerics;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Tests.Interaction;
using Modbot.Overlay.Tests.OpenVr.StandIn;

namespace Modbot.Overlay.Tests;

/// <summary>
/// The headset panel's hidden state: it is a flag the host keeps, so a reattach does not undo it,
/// showing and putting back clear it, and a hidden panel takes no pointing.
/// </summary>
public class OverlayHostHiddenTests
{
    private const int Size = 64;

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

    private static (OverlayHost Host, StandInOverlayRuntime Runtime) Build()
    {
        var runtime = new StandInOverlayRuntime();
        var host = new OverlayHost(runtime, new FakeSurface(), new AvaloniaFrameRenderer(Size, Size));
        host.Start();
        return (host, runtime);
    }

    [Fact]
    public void HidingTakesDownThePanelAndShowingBringsItBack()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            using var panel = host;

            Assert.False(host.Hidden);

            host.Hide();
            Assert.True(host.Hidden);
            Assert.False(runtime.IsShowing);

            host.Show();
            Assert.False(host.Hidden);
            Assert.True(runtime.IsShowing);
        });
    }

    [Fact]
    public void AHiddenPanelStaysHiddenWhenTheRuntimeComesBack()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            using var panel = host;

            host.Hide();
            runtime.Detach();
            host.Start();

            // The runtime shows a freshly made overlay; the host puts the curtain back.
            Assert.True(host.Hidden);
            Assert.False(runtime.IsShowing);
        });
    }

    [Fact]
    public void PuttingThePanelBackShowsItAgain()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            using var panel = host;

            host.Hide();
            host.PutBack(OverlayPlacement.StraightAhead);

            Assert.False(host.Hidden);
            Assert.True(runtime.IsShowing);
        });
    }

    [Fact]
    public void AHiddenPanelTakesNoPointing()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (host, runtime) = Build();
            using var panel = host;
            var taps = 0;
            host.Tapped += _ => taps++;

            var centre = new Vector3(0.35f, -0.28f, -1.0f);
            runtime.Tracking = Hands.RightOnly(Hands.Hand(Hands.AimingAt(Vector3.Zero, centre), click: true));

            host.Hide();
            host.PollInput(TimeSpan.Zero);

            Assert.Null(host.Busy);
            Assert.Equal(0, runtime.ReadsOfTracking);
            Assert.Equal(0, taps);
        });
    }
}
