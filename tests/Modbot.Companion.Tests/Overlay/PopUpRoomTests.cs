using Modbot.Companion.Overlay;

namespace Modbot.Companion.Tests.Overlay;

/// <summary>How many pop-ups a taller panel has room for, in the headset and on the screen alike.</summary>
public sealed class PopUpRoomTests
{
    [Theory]
    [InlineData(0.5, 3)]
    [InlineData(1, 3)]
    [InlineData(1.5, 5)]
    [InlineData(2, 6)]
    public void ThreeTimesItsHeightAndNeverUnderThree(double tall, int most)
        => Assert.Equal(most, NotifyOverlaySettings.MostPopUpsFor(tall));
}
