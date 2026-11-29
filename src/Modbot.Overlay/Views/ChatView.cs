using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Modbot.Companion.Chat;
using Modbot.Overlay.Interaction;

namespace Modbot.Overlay.Views;

/// <summary>
/// Builds the Avalonia visual tree for one <see cref="ChatScreen"/>: your message on the right, the
/// answer on the left, scrolled to where the hands left it.
/// </summary>
/// <remarks>
/// <para>Every word is placed as plain text, never parsed: the answer comes from a model and is not
/// to be trusted with markup.</para>
/// <para>The log is one target (<see cref="OverlayTarget.ChatLog"/>), so a drag or the right stick
/// that starts on it scrolls it.</para>
/// </remarks>
public static class ChatView
{
    /// <summary>How many typing-animation frames there are in a round; a dot is lit for two of them.</summary>
    public const int Frames = 8;

    /// <summary>How long one typing-animation frame lasts, in milliseconds.</summary>
    public const double FrameMilliseconds = 150;

    private const double DotSize = 9;

    /// <summary>The microphone picture on the chat's button, in layout pixels.</summary>
    private const double MicPicture = 28;

    /// <summary>
    /// The widest the microphone button's words get beside the headset's text box, in layout pixels, so a
    /// long notice or Getting ready does not push the box off the panel.
    /// </summary>
    private const double NarrowMicWords = 92;

    /// <summary>The room kept clear on the far side of a bubble, so the two sides read apart.</summary>
    private const double SideRoom = 40;

    /// <param name="scrollOffset">How far the log is scrolled, in layout pixels.</param>
    /// <param name="frame">Which frame of the typing animation to draw, 0 to <see cref="Frames"/> - 1.</param>
    public static Control Build(ChatScreen screen, double scrollOffset, int frame, OverlayLook look)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(look);

        var t = look.Tokens;
        var rows = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 4) };

        foreach (var line in screen.Lines)
            rows.Children.Add(Row(line, frame, t));

        return new Border
        {
            Tag = new OverlayTarget.ChatLog(),
            Background = Brushes.Transparent,
            Child = new ScrollingList(rows, t.TextDimBrush, scrollOffset),
        };
    }

    /// <summary>How far the log in a laid-out tree from <see cref="Build"/> can be scrolled, in layout pixels; 0 when it has none.</summary>
    public static double MaxOffset(Control tree)
    {
        ArgumentNullException.ThrowIfNull(tree);

        return ScrollingList.In(tree)?.MaxOffset ?? 0;
    }

    /// <summary>Scrolls the log in a tree from <see cref="Build"/> to <paramref name="offset"/>, held inside its ends.</summary>
    /// <returns>Where the log now is, in layout pixels.</returns>
    public static double SetOffset(Control tree, double offset)
    {
        ArgumentNullException.ThrowIfNull(tree);

        if (ScrollingList.In(tree) is not { } list)
            return 0;

        list.Offset = Math.Clamp(offset, 0, list.MaxOffset);
        return list.Offset;
    }

    /// <summary>
    /// What goes under the messages on the headset panel, or null for a screen with no microphone, which
    /// is the rule that hides the desktop window's box too. With a keyboard it is the desktop's row: the
    /// text box, Send and the chat's microphone button. With none it is the microphone button across the
    /// panel's width.
    /// </summary>
    /// <param name="words">What is in the text box, or null where there is no keyboard to type with.</param>
    public static Control? Foot(ChatScreen screen, int frame, OverlayLook look, string? words = null)
    {
        ArgumentNullException.ThrowIfNull(screen);
        ArgumentNullException.ThrowIfNull(look);

        if (screen.Mic is not { } mic)
            return null;

        var button = MicButton(mic, frame, look, narrow: words is not null);
        var top = new Thickness(0, 6, 0, 0);

        if (words is null)
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Margin = top;

            return button;
        }

        var box = WordBox(words, look);
        var send = SendButton(look);

        // The box and Send stay one line tall along the bottom, so they do not move or grow when the
        // microphone's words take more lines.
        foreach (var beside in new[] { box, send })
        {
            beside.Height = MicPicture + 12 + (2 * VRChatLook.EdgeWidth);
            beside.VerticalAlignment = VerticalAlignment.Bottom;
        }

        send.Margin = new Thickness(6, 0, 0, 0);
        button.Margin = new Thickness(6, 0, 0, 0);
        button.VerticalAlignment = VerticalAlignment.Bottom;
        button.MinHeight = box.Height;

        Grid.SetColumn(send, 1);
        Grid.SetColumn(button, 2);

        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            Margin = top,
            Children = { box, send, button },
        };
    }

    /// <summary>The headset chat's text box: one line of what was typed, or the desktop box's watermark while it is empty.</summary>
    private static Border WordBox(string words, OverlayLook look)
    {
        var t = look.Tokens;
        var v = look.VRChat;
        var empty = words.Length == 0;

        var line = Words(empty ? "Message" : words, empty ? v.Subtext : v.Text, t);
        line.TextWrapping = TextWrapping.NoWrap;
        line.TextTrimming = TextTrimming.CharacterEllipsis;
        line.MaxLines = 1;
        line.VerticalAlignment = VerticalAlignment.Center;

        return new Border
        {
            Tag = new OverlayTarget.ChatBox(),
            Background = v.Button,
            BorderBrush = v.RaisedEdge,
            BorderThickness = new Thickness(VRChatLook.EdgeWidth),
            CornerRadius = new CornerRadius(t.Density.Radius * 2),
            Padding = new Thickness(10, 6),
            Child = line,
        };
    }

    private static Border SendButton(OverlayLook look)
    {
        var t = look.Tokens;
        var v = look.VRChat;

        var label = Words("Send", v.SelectedText, t);
        label.TextWrapping = TextWrapping.NoWrap;
        label.FontWeight = FontWeight.SemiBold;
        label.VerticalAlignment = VerticalAlignment.Center;

        return new Border
        {
            Tag = new OverlayTarget.ChatSend(),
            Background = v.Selected,
            BorderBrush = v.RaisedBrightEdge,
            BorderThickness = new Thickness(VRChatLook.EdgeWidth),
            CornerRadius = new CornerRadius(t.Density.Radius * 2),
            Padding = new Thickness(10, 6),
            Child = label,
        };
    }

    /// <summary>
    /// The chat's microphone button: the Dictate picture, what it says (AI, Listening, Writing,
    /// Sending, Getting ready or a notice) and, while listening, the level meter. One target
    /// (<see cref="OverlayTarget.ChatMic"/>, or <paramref name="target"/> where another panel draws it),
    /// so a ray or a click on any part of it is a tap.
    /// </summary>
    /// <param name="narrow">Whether the words wrap, with the percent or the level meter under them, to leave room beside the button.</param>
    public static Border MicButton(ChatMicScreen mic, int frame, OverlayLook look, OverlayTarget? target = null, bool narrow = false)
    {
        ArgumentNullException.ThrowIfNull(mic);
        ArgumentNullException.ThrowIfNull(look);

        var t = look.Tokens;
        var v = look.VRChat;

        var ink = v.Icon;
        var bright = v.Bright;
        var track = v.Edge;

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        row.Children.Add(new Viewbox
        {
            Width = MicPicture,
            Height = MicPicture,
            Child = ButtonView.Dictation(mic.State, frame, ink, bright, mic.Level),
        });

        var label = Words(mic.Label, v.Text, t);
        label.TextWrapping = TextWrapping.NoWrap;
        label.FontWeight = FontWeight.SemiBold;
        label.VerticalAlignment = VerticalAlignment.Center;

        // Where the button's words and what follows them go: along the row, or one under the other.
        var after = row;

        if (narrow)
        {
            label.TextWrapping = TextWrapping.Wrap;
            label.MaxWidth = NarrowMicWords;
            after = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(after);
        }

        after.Children.Add(label);

        if (mic.PercentText.Length > 0)
        {
            var percent = Words(mic.PercentText, v.Subtext, t);
            percent.VerticalAlignment = VerticalAlignment.Center;
            after.Children.Add(percent);
        }
        else if (mic.State is DictateState.Listening)
        {
            var meter = ButtonView.Meter(mic.Level, bright, track, 6, 14);
            meter.VerticalAlignment = VerticalAlignment.Center;
            meter.HorizontalAlignment = HorizontalAlignment.Left;
            after.Children.Add(meter);
        }

        return new Border
        {
            Tag = target ?? new OverlayTarget.ChatMic(),
            Background = v.Button,
            BorderBrush = v.RaisedEdge,
            BorderThickness = new Thickness(VRChatLook.EdgeWidth),
            CornerRadius = new CornerRadius(t.Density.Radius * 2),
            Padding = new Thickness(10, 6),
            Child = row,
        };
    }

    private static Control Row(ChatLine line, int frame, DesignTokens t)
    {
        if (line.Mine)
            return Bubble(Words(line.Text, t.TextBrush, t), t.AccentDimBrush, HorizontalAlignment.Right, t);

        return line.State switch
        {
            ChatLineState.Typing => Bubble(Waiting(frame, t), t.Surface2Brush, HorizontalAlignment.Left, t),
            ChatLineState.Error => Words(line.Text, t.DangerBrush, t),
            _ => Bubble(Words(line.Text, t.TextBrush, t), t.Surface2Brush, HorizontalAlignment.Left, t),
        };
    }

    private static Border Bubble(Control content, IBrush fill, HorizontalAlignment side, DesignTokens t) => new()
    {
        Background = fill,
        CornerRadius = new CornerRadius(t.Density.Radius * 2),
        Padding = new Thickness(10, 7),
        HorizontalAlignment = side,
        Margin = side == HorizontalAlignment.Right ? new Thickness(SideRoom, 0, 0, 0) : new Thickness(0, 0, SideRoom, 0),
        Child = content,
    };

    private static TextBlock Words(string text, IBrush brush, DesignTokens t) => new()
    {
        Text = text,
        FontSize = t.Density.TextBase,
        FontFamily = new FontFamily(DesignTokens.FontFamily),
        Foreground = brush,
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>The dots with their label.</summary>
    private static StackPanel Waiting(int frame, DesignTokens t)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(Dots(frame, t));
        var label = Words("Waiting for an answer", t.TextFaintBrush, t);
        label.TextWrapping = TextWrapping.NoWrap;
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        return row;
    }

    /// <summary>Three dots, each lit in its turn.</summary>
    private static StackPanel Dots(int frame, DesignTokens t)
    {
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        var lit = Math.Abs(frame) % Frames / 2;

        for (var i = 0; i < 3; i++)
        {
            dots.Children.Add(new Ellipse
            {
                Width = DotSize,
                Height = DotSize,
                Fill = i == lit ? t.TextBrush : t.TextFaintBrush,
            });
        }

        return dots;
    }
}
