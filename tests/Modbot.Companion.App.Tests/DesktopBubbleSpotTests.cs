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
