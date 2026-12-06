using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;

namespace Modbot.Overlay.Views;

/// <summary>The Find box under the tabs.</summary>
public sealed partial class OverlayView
{
    /// <summary>
    /// Shut, one Find button. Open, the button, the box with what is typed, the microphone and the cross,
    /// then the people found, one row each as the Instance list draws them; a tap on a row opens the usual card.
    /// </summary>
    private Control FindStrip(OverlayScreen screen, FindBox find)
    {
        var open = find.Open;
        var top = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
        top.Children.Add(Chip("Find", set: find.Text.Length > 0, open: open, new OverlayTarget.FindToggle()));

        if (!open)
            return Backed(top);

        // Without a keyboard the box cannot be typed in; what was said still shows.
        if (!screen.NoKeyboard)
            top.Children.Add(FindTextBox(find.Text));
        else if (find.Text.Length > 0)
            top.Children.Add(Text(find.Text, T.Density.TextBase, T.TextBrush));

        if (find.Mic is { } mic)
            top.Children.Add(FindMic(mic));

        if (find.Text.Length > 0)
            top.Children.Add(Choice("Clear", false, new OverlayTarget.FindClear()));

        var strip = new StackPanel { Spacing = 8, Children = { top } };

        if (find.Text.Trim().Length > 0)
        {
            if (find.Matches.Count > 0)
            {
                var rows = new StackPanel { Spacing = RosterCardGap };

                foreach (var person in find.Matches)
                    rows.Children.Add(VRChatRosterRow(new RosterMember(person.SubjectId, person.DisplayName, RosterStanding.Ordinary, 0, []), null, null, false, null, false));

                strip.Children.Add(rows);
            }
            else
            {
                strip.Children.Add(Text(find.Done ? "No matches" : "Searching", T.Density.TextBase, T.TextDimBrush));
            }
        }

        return Backed(strip, fill: true, shown: true);
    }

    /// <summary>The name typed, in a box that looks like one. Drawn as text, like every name on the panel.</summary>
    private Control FindTextBox(string text)
    {
        var label = Text(text + "|", T.Density.TextBase, T.TextBrush);
        label.VerticalAlignment = VerticalAlignment.Center;

        return new Border
        {
            Tag = new OverlayTarget.TypeFind(text),
            Background = T.Surface3Brush,
            BorderBrush = T.Border2Brush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = T.CornerRadius,
            Width = 360,
            MinHeight = ChipHeight,
            Padding = new Thickness(12, 6),
            Child = label,
        };
    }

    /// <summary>
    /// The microphone beside the box: its picture always, and its words only while it is doing something,
    /// because its resting word belongs to the chat's button.
    /// </summary>
    private Control FindMic(ChatMicScreen mic)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

        line.Children.Add(new Viewbox
        {
            Width = 24,
            Height = 24,
            Child = ButtonView.Dictation(mic.State, 0, V.Icon, V.Bright, mic.Level),
        });

        if (mic.State is not DictateState.Idle || mic.Notice is { Length: > 0 })
        {
            var words = Text(mic.Label + (mic.PercentText.Length > 0 ? " " + mic.PercentText : ""), T.Density.TextSmall, V.Text, FontWeight.Bold);
            words.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(words);
        }

        var button = new Border
        {
            Tag = new OverlayTarget.FindSpeak(),
            CornerRadius = T.CornerRadius,
            MinHeight = ChipHeight,
            MinWidth = 56,
            Padding = new Thickness(12, 6),
            Child = line,
        };

        Raise(button, V.Button, mic.State is not DictateState.Idle);
        return button;
    }
}
