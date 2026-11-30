using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;

namespace Modbot.Overlay.Views;

/// <summary>
/// Builds the Avalonia visual tree for one <see cref="NotificationScreen"/>.
/// </summary>
/// <remarks>
/// <para><strong>Read at a glance, from the corner of an eye.</strong> One card per pop-up, a
/// heading in small dim text and one large line under it, a coloured left edge so the eye can
/// tell a flagged arrival from a fault without reading either. No lists, no controls, nothing to
/// point at.</para>
/// <para><strong>Nothing here can be tapped, except the update prompt's two buttons.</strong> There
/// are no targets in this tree at all, which is what makes the notification panel a thing that
/// tells you something rather than a thing that swallows trigger presses (two overlay modes design
/// §2.1); the one card that asks something, <see cref="UpdatePrompt"/>, has an Update and a Later
/// to point at, and only while it is up (update checking design §10).</para>
/// <para><strong>Display names are hostile input.</strong> They are arbitrary user-controlled
/// text, so they are placed as text — never parsed, never interpreted as markup — and each is
/// given one line, so a name built out of newlines cannot push the rest off the panel.</para>
/// </remarks>
public static class NotificationView
{
    /// <summary>The pop-ups in Modbot's own colours.</summary>
    public static Control Build(NotificationScreen screen) => Build(screen, OverlayLook.Headset);

    /// <summary>
    /// The pop-ups in an overlay look's colours, on cards drawn as the panel's own, so a pop-up reads
    /// as part of the same panel as the lists.
    /// </summary>
    /// <param name="look">The colours in use.</param>
    /// <param name="scale">
    /// How many times bigger than its layout the cards are drawn. The headset draws them as laid out;
    /// a monitor draws them smaller, as the desktop panel is drawn (<see cref="DesktopScale"/>).
    /// </param>
    /// <param name="alpha">The opacity of each card's ground; everything on a card stays solid.</param>
    public static Control Build(NotificationScreen screen, OverlayLook look, double scale = 1, byte alpha = 255)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(look);

        var cards = Build(screen, look.Tokens, look.VRChat, alpha);
        return scale == 1 || screen.IsEmpty ? cards : new Zoom(scale, cards);
    }

    /// <summary>
    /// How big the pop-ups on a monitor are drawn, against the size they are laid out at: about what
    /// the desktop panel is drawn at over a 1080p VRChat window.
    /// </summary>
    public const double DesktopScale = 0.78;

    private static Control Build(NotificationScreen screen, DesignTokens t, VRChatLook v, byte alpha)
    {
        ArgumentNullException.ThrowIfNull(screen);

        // Nothing to say, nothing drawn. Not a faint outline, not an empty card.
        if (screen.IsEmpty)
            return new Border { Background = Brushes.Transparent };

        // Slim, because a panel in the corner of an eye has no room to spare: the cards run to the
        // panel's edge and sit close together, with only enough inside each for the text not to
        // touch its border. With the old margins a 256-pixel panel held two of its three cards.
        var stack = new StackPanel { Spacing = 6 };
        foreach (var popUp in screen.PopUps)
            stack.Children.Add(Card(popUp, t, v, alpha));

        return new Border
        {
            // Nothing behind the cards: each paints its own surface and the rest of the panel
            // lets the world through, so an empty corner is not a dark slab in the view.
            Background = Brushes.Transparent,

            // The cards' shadows fall a few pixels outside them; this is the room they fall into.
            Padding = new Thickness(ShadowMargin, 2, ShadowMargin, ShadowMargin),
            Child = stack,
        };
    }

    private const double ShadowMargin = 6;

    private static StackPanel Lines(PopUp popUp, DesignTokens t, VRChatLook v)
    {
        var lines = new StackPanel { Spacing = 0 };

        // The smallest size: a flag and where it happened have to fit on one line, and in Inter at
        // the next size up "Flagged user joined" and a short instance name are cut even on one card.
        lines.Children.Add(Text(popUp.Heading, t.Density.TextTiny, t.TextDimBrush, FontWeight.SemiBold));
        lines.Children.Add(Text(popUp.Body, t.Density.TextBase * 1.3, t.TextBrush, FontWeight.SemiBold));

        if (popUp.Detail is { Length: > 0 } detail)
            lines.Children.Add(Text(detail, t.Density.TextSmall, Edge(popUp.Tone, t)));

        // Who just arrived: their rank and 18+ mark, drawn as the roster row draws them.
        if (popUp.HasPersonInfo)
        {
            var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

            if (popUp.Rank is { } rank)
                marks.Children.Add(PersonMarks.RankMark(rank, t));

            if (popUp.EighteenPlus)
                marks.Children.Add(PersonMarks.EighteenPlusChip(t));

            lines.Children.Add(marks);
        }

        if (popUp.Ask is { } ask)
        {
            lines.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Margin = new Thickness(0, 6, 0, 0),
                Children =
                {
                    AskButton(ask.Yes, new OverlayTarget.AnswerPopUp(popUp.Id, true), true, t, v),
                    AskButton(ask.No, new OverlayTarget.AnswerPopUp(popUp.Id, false), false, t, v),
                },
            });
        }

        return lines;
    }

    /// <summary>
    /// One of a card's two buttons: the first in the accent, the second plain. The tap target is
    /// the whole button.
    /// </summary>
    private static Border AskButton(string words, OverlayTarget target, bool first, DesignTokens t, VRChatLook v)
    {
        var label = Text(words, t.Density.TextBase, first ? v.BrightText : v.Text, FontWeight.SemiBold);
        label.HorizontalAlignment = HorizontalAlignment.Center;

        return new Border
        {
            Tag = target,
            MinWidth = 96,
            Padding = new Thickness(14, 5),
            Background = first ? v.Bright : v.Hover,
            BorderBrush = first ? v.RaisedBrightEdge : v.RaisedEdge,
            BorderThickness = new Thickness(VRChatLook.EdgeWidth),
            CornerRadius = new CornerRadius(VRChatLook.PillRadius),
            Child = label,
        };
    }

    /// <summary>
    /// A card as VRChat's menu draws one: the button colour, the raised edge and a soft shadow, with
    /// the tone's colour as a strip down the left so a flagged arrival still reads before the words do.
    /// </summary>
    private static Control Card(PopUp popUp, DesignTokens t, VRChatLook v, byte alpha)
    {
        var strip = new Border { Width = 6, Background = Edge(popUp.Tone, t) };
        DockPanel.SetDock(strip, Dock.Left);

        var words = Lines(popUp, t, v);
        words.Margin = new Thickness(10, 6);

        return new Border
        {
            Background = v.ButtonGround(alpha),
            BorderBrush = v.RaisedEdge,
            BorderThickness = new Thickness(VRChatLook.EdgeWidth),
            CornerRadius = new CornerRadius(VRChatLook.CardRadius),
            BoxShadow = v.CardShadow,
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = new DockPanel { LastChildFill = true, Children = { strip, words } },
        };
    }

    private static IBrush Edge(PopUpTone tone, DesignTokens t) => tone switch
    {
        PopUpTone.Flagged => t.DangerBrush,
        PopUpTone.Problem => t.WarnBrush,
        _ => t.AccentForegroundBrush,
    };

    private static TextBlock Text(string content, double size, IBrush brush, FontWeight weight = FontWeight.Normal) => new()
    {
        Text = content,
        FontSize = size,
        FontFamily = new FontFamily(DesignTokens.FontFamily),
        FontWeight = weight,
        Foreground = brush,

        // Names are arbitrary user-controlled text. One line each means a name made of newlines
        // cannot push the rest of the panel out of the headset's view.
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1,
    };
}
