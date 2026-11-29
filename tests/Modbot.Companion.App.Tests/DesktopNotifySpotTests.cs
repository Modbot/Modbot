using Avalonia;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App.Tests;

/// <summary>The desktop pop-ups' window keeps the spot a hand dragged it to until the hand sends it back.</summary>
public sealed class DesktopNotifySpotTests
{
    private static readonly DesktopPoint Spot = new(100, 100);

    private static (DesktopNotifyWindow Window, List<DesktopNotifySettings> Saved) With(DesktopNotifySettings settings)
    {
        var window = new DesktopNotifyWindow();
        var saved = new List<DesktopNotifySettings>();
        window.SettingsChanged += saved.Add;
        window.Apply(settings);
        return (window, saved);
    }

    [Fact]
    public void ADragByHandSavesWhereTheWindowWasLetGo()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (window, saved) = With(DesktopNotifySettings.Default);

            window.DragByHand(() => window.Position = new PixelPoint(100, 100));

            Assert.Equal(Spot, Assert.Single(saved).Placed);
        });
    }

    [Fact]
    public void APressThatMovedNothingSavesNoSpot()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (window, saved) = With(DesktopNotifySettings.Default);

            window.DragByHand(() => { });

            Assert.Empty(saved);
        });
    }

    [Fact]
    public void BackToTheCornerClearsTheSpotAndTheSize()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (window, saved) = With(DesktopNotifySettings.Default with { Placed = Spot, Wide = 2, Tall = 2 });

            window.BackToTheCorner();

            Assert.Equal(DesktopNotifySettings.Default, Assert.Single(saved));
        });
    }

    [Fact]
    public void AResizeKeepsTheSpot()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (window, saved) = With(DesktopNotifySettings.Default with { Placed = Spot });

            // On a spot of its own the window is held by its top left, so right and down make it larger.
            window.ResizeByHand(() => window.ResizeFrom(1, 1, 10_000, 10_000));

            Assert.Equal(
                DesktopNotifySettings.Default with { Placed = Spot, Wide = DesktopPanelSize.Most, Tall = DesktopPanelSize.Most },
                Assert.Single(saved));
        });
    }

    [Fact]
    public void AResizeThatPulledNowhereChangesNoSize()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (window, saved) = With(DesktopNotifySettings.Default with { Wide = 1.5, Tall = 1.5 });

            window.ResizeByHand(() => window.ResizeFrom(1.5, 1.5, 0, 0));

            Assert.Empty(saved);
        });
    }
}
