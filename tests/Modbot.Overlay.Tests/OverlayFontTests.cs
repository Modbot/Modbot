using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Modbot.Overlay.Tests;

/// <summary>
/// The face the overlay's text is really drawn in. The font chain's own text proves nothing: an
/// address that is wrong is skipped without a word and the next name on the list wins.
/// </summary>
public class OverlayFontTests
{
    private static string Drawn(string chain, FontWeight weight) => AvaloniaTestHost.Run(() =>
    {
        var text = new TextBlock
        {
            Text = "Hamburgefons 0123",
            FontFamily = new FontFamily(chain),
            FontWeight = weight,
            FontSize = 20,
        };
        text.Measure(Size.Infinity);

        return Assert.Single(text.TextLayout.TextLines[0].TextRuns.OfType<ShapedTextRun>())
            .GlyphRun.GlyphTypeface.FamilyName;
    });

    [Theory]
    [InlineData(FontWeight.Normal)]
    [InlineData(FontWeight.SemiBold)]
    [InlineData(FontWeight.Bold)]
    [InlineData(FontWeight.ExtraBold)]
    public void WithoutIbmPlexSansTheEmbeddedInterIsDrawn(FontWeight weight)
    {
        // The chain with its first name taken off: what a machine without IBM Plex Sans is left with,
        // so this says the same on a machine that has it.
        var rest = DesignTokens.FontFamily[(DesignTokens.FontFamily.IndexOf(',') + 1)..].Trim();

        Assert.StartsWith("Inter", Drawn(rest, weight), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FontWeight.Normal)]
    [InlineData(FontWeight.SemiBold)]
    [InlineData(FontWeight.Bold)]
    public void TheChainDrawsIbmPlexSansOrInter(FontWeight weight)
    {
        var drawn = Drawn(DesignTokens.FontFamily, weight);

        Assert.True(
            drawn.StartsWith("IBM Plex Sans", StringComparison.Ordinal) || drawn.StartsWith("Inter", StringComparison.Ordinal),
            $"Drawn in {drawn}.");
    }
}
