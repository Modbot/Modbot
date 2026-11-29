using Avalonia;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App.Tests;

/// <summary>The desktop overlay's window keeps the spot a hand dragged it to, and no other.</summary>
public sealed class DesktopOverlaySpotTests
{
    [Fact]
    public void ADragByHandSavesWhereTheWindowWasLetGo()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = new DesktopOverlayWindow();
            var saved = new List<DesktopOverlaySettings>();
            window.SwitchPressed += saved.Add;

            window.DragByHand(() => window.Position = new PixelPoint(100, 100));

            Assert.Equal(new DesktopPoint(100, 100), Assert.Single(saved).Placed);
        });
    }

    [Fact]
    public void APressThatMovedNothingSavesNoSpot()
    {
        AvaloniaTestHost.Run(() =>
        {
            var window = new DesktopOverlayWindow();
            var saved = new List<DesktopOverlaySettings>();
            window.SwitchPressed += saved.Add;

            window.DragByHand(() => { });

            Assert.Empty(saved);
        });
    }
}
