using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Modbot.Core.Users;

namespace Modbot.Overlay.Views;

/// <summary>
/// The marks drawn beside a person's name: their trust rank and Modbot's 18+ mark.
/// </summary>
/// <remarks>
/// The pop-ups, on the headset and on a monitor, the panel's alert card and the people-list rows
/// draw the same rank mark. The pop-ups draw the 18+ mark from here too, and so do the Instance
/// list's and the Audit Log's rows, with their own corner and text size. Each takes the tokens of
/// the surface it is drawn on.
/// </remarks>
public static class PersonMarks
{
    /// <summary>
    /// A trust rank: a dark, half see-through pill with only the rank's VRChat colour in it as a
    /// dot, no words.
    /// </summary>
    public static Control RankMark(TrustRank rank, DesignTokens t)
    {
        ArgumentNullException.ThrowIfNull(t);

        // A line of words in the smallest size, so the pill is a block with the dot in it and not a
        // thin strip. The line is never seen.
        var line = Text(" ", t.Density.TextTiny, t.TextBrush, FontWeight.Bold);
        line.Opacity = 0;

        var dot = new Ellipse
        {
            Width = 8,
            Height = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = DesignTokens.Brush(Color.Parse(TrustRanks.Colour(rank))),
        };

        return new Border
        {
            Background = VRChatLook.PillGround,
            BorderBrush = t.BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(VRChatLook.PillRadius),
            Padding = new Thickness(8, 2),

            // As wide as the dot needs, also on a card that stacks its lines.
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Grid { Children = { line, dot } },
        };
    }

    /// <summary>
    /// Modbot's 18+ mark, in the green the website's Members list gives it. Shown only on those who
    /// carry it, so somebody without it gets no mark at all.
    /// </summary>
    /// <param name="corner">How round its corners are; the surface's own when null.</param>
    /// <param name="size">How big the words are; the surface's small text when null.</param>
    public static Control EighteenPlusChip(DesignTokens t, CornerRadius? corner = null, double? size = null)
    {
        ArgumentNullException.ThrowIfNull(t);

        var label = Text("18+", size ?? t.Density.TextSmall, t.OkBrush, FontWeight.SemiBold);
        label.VerticalAlignment = VerticalAlignment.Center;

        return new Border
        {
            Background = new SolidColorBrush(t.Palette.Ok, 0.16),
            BorderBrush = t.OkBrush,
            BorderThickness = new Thickness(t.Density.Hairline),
            CornerRadius = corner ?? t.CornerRadius,
            Padding = new Thickness(6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = label,
        };
    }

    private static TextBlock Text(string content, double size, IBrush brush, FontWeight weight = FontWeight.Normal) => new()
    {
        Text = content,
        FontSize = size,
        FontFamily = new FontFamily(DesignTokens.FontFamily),
        FontWeight = weight,
        Foreground = brush,
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1,
    };
}
