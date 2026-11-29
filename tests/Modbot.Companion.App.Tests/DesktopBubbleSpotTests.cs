using Avalonia;
using Modbot.Companion.Presentation;

namespace Modbot.Companion.App.Tests;

/// <summary>The desktop bubble saves a spot only when a hand's drag moved it.</summary>
public sealed class DesktopBubbleSpotTests
{
    private static (EscapeBubbleWindow Window, List<DesktopBubbleSettings> Saved) Bubble()
    {
        var window = new EscapeBubbleWindow();
        var saved = new List<DesktopBubbleSettings>();
        window.SwitchesChanged += saved.Add;
        window.Apply(DesktopBubbleSettings.Default, editMode: true);
        return (window, saved);
    }

    [Fact]
    public void ADragByHandSavesWhereTheBubbleWasLetGo()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (window, saved) = Bubble();

            window.DragByHand(() => window.Position = new PixelPoint(100, 100));

            Assert.Equal(new DesktopPoint(100, 100), Assert.Single(saved).Placed);
        });
    }

    [Fact]
    public void ABubbleThatGrowsOffItsScreenIsShownInsideItAndGoesBackWhenItShrinks()
    {
        var saved = new PixelPoint(1700, 900);
        var workArea = new PixelRect(0, 0, 1920, 1040);

        Assert.Equal(new PixelPoint(1520, 840), EscapeBubbleHost.ShownAt(saved, new Size(200, 100), 2, workArea));
        Assert.Equal(saved, EscapeBubbleHost.ShownAt(saved, new Size(100, 60), 2, workArea));
    }

    [Fact]
    public void APressThatMovedNothingSavesNoSpot()
    {
        AvaloniaTestHost.Run(() =>
        {
            var (window, saved) = Bubble();

            window.DragByHand(() => { });

            Assert.Empty(saved);
        });
    }
}
