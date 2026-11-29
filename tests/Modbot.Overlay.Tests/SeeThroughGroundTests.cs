using Avalonia.Controls;
using Avalonia.Media;
using Modbot.Companion.Chat;
using Modbot.Companion.Overlay;
using Modbot.Companion.Presentation;
using Modbot.Overlay.OpenVr;
using Modbot.Overlay.OpenXr;
using Modbot.Overlay.Rendering;
using Modbot.Overlay.Views;

// An alias, not a using: Silk.NET.OpenXR has an Action of its own.
using LayerFlags = Silk.NET.OpenXR.CompositionLayerFlags;

namespace Modbot.Overlay.Tests;

/// <summary>
/// The headset's opacity: each panel's ground is drawn see-through in the picture itself, everything
/// on it stays solid, and the picture is sent in straight alpha.
/// </summary>
public class SeeThroughGroundTests
{
    private const int Size = 64;
    private const int PanelSide = 512;

    /// <summary>The ground's alpha at 10%.</summary>
    private const byte Thinned = 25;

    private sealed class FixedRenderer(byte[] frame) : IFrameRenderer
    {
        public int Width => frame.Length / 4;

        public int Height => 1;

        public ReadOnlySpan<byte> Render(Control root) => frame;

        public void Dispose()
        {
        }
    }

    private sealed class FakeSurface : IOverlaySurface
    {
        public int Width => Size;

        public int Height => Size;

        public nint TextureHandle => 1;

        public ReadOnlyMemory<byte> Pixels => ReadOnlyMemory<byte>.Empty;

        public int Uploads { get; private set; }

        public void Upload(ReadOnlySpan<byte> bgra) => Uploads++;

        public void Dispose()
        {
        }
    }

    // Premultiplied BGRA: half see-through, nothing at all (with colour left behind) and solid.
    private static byte[] Premultiplied() => [64, 128, 32, 128, 10, 20, 30, 0, 10, 20, 30, 255];

    private static byte[] Composited(byte[] frame, bool straightAlpha) => AvaloniaTestHost.Run(() =>
    {
        var surface = new MemoryOverlaySurface(frame.Length / 4, 1);
        using var compositor = new OverlayCompositor(new FixedRenderer(frame), surface, straightAlpha);
        compositor.DrawIfChanged(new Border());
        return surface.Pixels.ToArray();
    });

    [Fact]
    public void TheStraightCompositorTakesTheAlphaBackOutOfTheColour()
    {
        Assert.Equal(
            new byte[] { 128, 255, 64, 128, 0, 0, 0, 0, 10, 20, 30, 255 },
            Composited(Premultiplied(), straightAlpha: true));
    }

    [Fact]
    public void WithoutStraightAlphaTheFrameGoesAsDrawn()
    {
        Assert.Equal(Premultiplied(), Composited(Premultiplied(), straightAlpha: false));
    }

    /// <summary>The frame a see-through panel's compositor would upload for <paramref name="build"/>.</summary>
    private static byte[] Drawn(Func<Control> build, int side) => AvaloniaTestHost.Run(() =>
    {
        var surface = new MemoryOverlaySurface(side, side);
        using var compositor = new OverlayCompositor(new AvaloniaFrameRenderer(side, side), surface, straightAlpha: true);
        compositor.DrawIfChanged(build());
        return surface.Pixels.ToArray();
    });

    [Fact]
    public void WhiteWordsOnAThinGroundGetNoSolidBlackAroundThem()
    {
        var pixels = Drawn(
            () => new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(Thinned, 128, 128, 128)),
                Child = new TextBlock
                {
                    Text = "Modbot",
                    FontFamily = new FontFamily(DesignTokens.FontFamily),
                    FontSize = 48,
                    Foreground = Brushes.White,
                },
            },
            256);

        var white = 0;
        var black = 0;
        for (var at = 0; at < pixels.Length; at += 4)
        {
            if (pixels[at + 3] != 255)
                continue;

            if (pixels[at] > 200 && pixels[at + 1] > 200 && pixels[at + 2] > 200)
                white++;
            else if (pixels[at] < 48 && pixels[at + 1] < 48 && pixels[at + 2] < 48)
                black++;
        }

        Assert.True(white > 0, "The words should have been drawn solid.");
        Assert.Equal(0, black);
    }

    /// <summary>
    /// How many pixels of flat ground are at exactly <see cref="Thinned"/>: the pixel and the four beside it,
    /// so a smoothed edge that happens to pass through that alpha is not counted.
    /// </summary>
    private static int FlatThinned(byte[] pixels, int side)
    {
        bool At(int x, int y) => pixels[(((y * side) + x) * 4) + 3] == Thinned;

        var count = 0;
        for (var y = 1; y < side - 1; y++)
        {
            for (var x = 1; x < side - 1; x++)
            {
                if (At(x, y) && At(x - 1, y) && At(x + 1, y) && At(x, y - 1) && At(x, y + 1))
                    count++;
            }
        }

        return count;
    }

    private static void GroundIsThinnedOnlyWhenAskedFor(Func<byte, Control> build, int side)
    {
        var solid = OverlayPlacement.Default.GroundAlpha;
        var thin = (OverlayPlacement.Default with { Opacity = 0.1f }).GroundAlpha;
        Assert.Equal(Thinned, thin);

        var thinned = FlatThinned(Drawn(() => build(thin), side), side);
        Assert.True(thinned > 1000, $"Only {thinned} pixels of ground were see-through at 10%.");
        Assert.Equal(0, FlatThinned(Drawn(() => build(solid), side), side));
    }

    private static OverlayScreen Roster(OverlayPage page = OverlayPage.Instance) => new(
        "Cat Lounge",
        new Cached<InstanceContext>(
            new InstanceContext("39911", [new RosterMember("usr_rin", "Rin", RosterStanding.Member, 0, [])]),
            Freshness.Fresh,
            TimeSpan.Zero),
        Freshness.Fresh,
        Page: page);

    private static Control MainPanel(OverlayScreen screen, byte alpha) => PanelFrame.Main(
        OverlayView.BuildForHeadset(screen, null, OverlayLook.Headset, PanelSide, 1, alpha),
        PanelBar.For(OverlayPlacement.Default, false),
        null,
        PanelSide);

    [Fact]
    public void TheMainPanelsGroundIsSeeThrough()
        => GroundIsThinnedOnlyWhenAskedFor(alpha => MainPanel(Roster(), alpha), PanelSide);

    [Fact]
    public void TheWristCardsGroundIsSeeThrough()
        => GroundIsThinnedOnlyWhenAskedFor(alpha => MainPanel(Roster(OverlayPage.Wrist), alpha), PanelSide);

    [Fact]
    public void APopUpCardsGroundIsSeeThrough()
    {
        var screen = new NotificationScreen([new PopUp("a1", "Cat Lounge", "Somebody", null, PopUpTone.Flagged)]);

        GroundIsThinnedOnlyWhenAskedFor(
            alpha => PanelFrame.Notification(
                NotificationView.Build(screen, OverlayLook.Headset, alpha: alpha),
                PanelBar.For(OverlayPlacement.Default, false),
                null,
                OverlayHost.DefaultNotificationResolution),
            OverlayHost.DefaultNotificationResolution);
    }

    private static ChatScreen Chat() => new([new ChatLine(false, "Hello", ChatLineState.Done)]);

    [Fact]
    public void AChatsGroundIsSeeThrough()
        => GroundIsThinnedOnlyWhenAskedFor(
            alpha => PanelFrame.Chat(
                ChatView.Build(Chat(), 0, 0, OverlayLook.Headset),
                PanelBar.For(OverlayPlacement.Default, false),
                null,
                ChatHost.DesignPixels,
                1,
                1,
                ChatView.Foot(Chat(), 0, OverlayLook.Headset),
                alpha),
            ChatHost.DesignPixels);

    /// <summary>A new opacity is one new frame; the same placement again is none.</summary>
    private static void RedrawsOnceForANewOpacity(FakeSurface surface, OverlayPlacement now, Action<OverlayPlacement> place)
    {
        var before = surface.Uploads;
        var fainter = now with { Opacity = 0.5f };

        place(fainter);
        Assert.Equal(before + 1, surface.Uploads);

        place(fainter);
        Assert.Equal(before + 1, surface.Uploads);
    }

    [Fact]
    public void TheMainPanelRedrawsWhenItsOpacityChanges()
    {
        AvaloniaTestHost.Run(() =>
        {
            var surface = new FakeSurface();
            using var host = new OverlayHost(new HeadlessOverlayRuntime(), surface, new AvaloniaFrameRenderer(Size, Size));
            host.Update(Roster());

            RedrawsOnceForANewOpacity(surface, host.Placement, host.Place);
        });
    }

    [Fact]
    public void ThePopUpPanelRedrawsWhenItsOpacityChanges()
    {
        AvaloniaTestHost.Run(() =>
        {
            var surface = new FakeSurface();
            using var host = new NotificationHost(new HeadlessOverlayRuntime(), surface, new AvaloniaFrameRenderer(Size, Size));
            host.Update(new NotificationScreen([new PopUp("a1", "Cat Lounge", "Somebody", null, PopUpTone.Flagged)]));

            RedrawsOnceForANewOpacity(surface, host.Placement, host.Place);
        });
    }

    [Fact]
    public void AChatRedrawsWhenItsOpacityChanges()
    {
        AvaloniaTestHost.Run(() =>
        {
            var surface = new FakeSurface();
            using var host = new ChatHost(new HeadlessOverlayRuntime(), surface, new AvaloniaFrameRenderer(Size, Size));
            host.Show(Chat());

            RedrawsOnceForANewOpacity(surface, host.Placement, host.Place);
        });
    }

    [Fact]
    public void TheHeadsetAndTheDesktopWindowWorkOutTheSameAlpha()
    {
        for (var percent = 10; percent <= 100; percent++)
        {
            Assert.Equal(
                (DesktopOverlaySettings.Default with { Opacity = percent }).Alpha,
                (OverlayPlacement.Default with { Opacity = percent / 100f }).GroundAlpha);
        }
    }

    /// <summary>Only the show and hide button (panel 2) still sends a premultiplied picture.</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public void OnlyTheButtonsLayerIsReadAsPremultiplied(int panel, bool straight)
    {
        var expected = straight
            ? LayerFlags.BlendTextureSourceAlphaBit | LayerFlags.UnpremultipliedAlphaBit
            : LayerFlags.BlendTextureSourceAlphaBit;

        Assert.Equal(expected, OpenXrOverlayRuntime.LayerFlagsFor(panel));
    }
}
