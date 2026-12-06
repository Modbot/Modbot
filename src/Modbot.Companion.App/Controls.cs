using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Modbot.Companion.Presentation;
using Modbot.Overlay;

namespace Modbot.Companion.App;

/// <summary>
/// The prototype's component vocabulary, as Avalonia controls.
/// </summary>
/// <remarks>
/// <para>Cards, pills, notes and stat tiles, built from the shared design tokens so the client
/// reads as the same product as the web UI. The prototype in <c>explore/design/index.html</c> is
/// the reference; these are its classes, not new inventions.</para>
/// <para>Nothing here reads anything or sends anything. It is shape and colour.</para>
/// </remarks>
internal static class Ui
{
    /// <summary>The desktop token set: the dark palette at the dense scale.</summary>
    internal static DesignTokens T => DesignTokens.Desktop;

    internal static readonly FontFamily Sans = new(DesignTokens.FontFamily);

    internal static readonly FontFamily Mono = new(DesignTokens.MonoFontFamily);

    internal static TextBlock Text(
        string text,
        double? size = null,
        IBrush? brush = null,
        FontWeight weight = FontWeight.Normal,
        bool wrap = true,
        bool mono = false) => new()
        {
            Text = text,
            FontSize = size ?? T.Density.TextSmall,
            FontFamily = mono ? Mono : Sans,
            FontWeight = weight,
            Foreground = brush ?? T.TextBrush,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        };

    internal static TextBlock Dim(string text, double? size = null)
        => Text(text, size, T.TextDimBrush);

    internal static TextBlock Faint(string text)
        => Text(text, T.Density.TextTiny, T.TextFaintBrush);

    /// <summary>An uppercase label above a value. The prototype's <c>.stat .k</c>.</summary>
    internal static TextBlock Label(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = T.Density.TextTiny,
        FontFamily = Sans,
        FontWeight = FontWeight.SemiBold,
        Foreground = T.TextFaintBrush,
        LetterSpacing = 0.6,
        Tag = new LabelMark(text),
    };

    /// <param name="child">What is under the header; null for a card that is only its header.</param>
    /// <param name="showTitle">
    /// False where the heading over the card, or the card's own first line, already says its name.
    /// The card is still marked with it, and its header is drawn only for an <paramref name="action"/>.
    /// </param>
    internal static Border Card(
        Control? child,
        string? title = null,
        Control? action = null,
        Control? picture = null,
        bool showTitle = true)
    {
        var body = new StackPanel { Spacing = 0 };

        if (title is not null && (showTitle || action is not null))
        {
            var head = new DockPanel { LastChildFill = false };

            if (picture is not null)
            {
                picture.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(picture, Dock.Left);
                head.Children.Add(picture);
            }

            if (showTitle)
            {
                var heading = Text(title, T.Density.TextBase, T.TextBrush, FontWeight.SemiBold, wrap: false);
                heading.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(heading, Dock.Left);
                head.Children.Add(heading);
            }

            if (action is not null)
            {
                DockPanel.SetDock(action, Dock.Right);
                head.Children.Add(action);
            }

            body.Children.Add(new Border
            {
                Padding = new Thickness(16, 12),
                BorderBrush = T.BorderBrush,
                BorderThickness = new Thickness(0, 0, 0, child is null ? 0 : T.Density.Hairline),
                Child = head,
            });
        }

        if (child is not null)
            body.Children.Add(new Border { Padding = new Thickness(16, 14), Child = child });

        return new Border
        {
            Background = T.SurfaceBrush,
            BorderBrush = T.BorderBrush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Child = body,
            Tag = title is null ? null : new CardMark(title),
        };
    }

    /// <summary>A picture in a rounded square, the way the web app shows a group's icon.</summary>
    internal static Control Picture(Avalonia.Media.Imaging.Bitmap bitmap, double size) => new Border
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 4),
        ClipToBounds = true,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill },
    };

    /// <summary>
    /// A status pill: a dot, then a word.
    /// </summary>
    /// <remarks>
    /// The dot is the point. Colour alone fails for colour-blind readers and stops registering
    /// once somebody has seen it a hundred times, so the word carries the meaning and the colour
    /// only speeds up finding it.
    /// </remarks>
    internal static Control Pill(string text, Color colour, Color background) => new Border
    {
        Background = DesignTokens.Brush(background),
        CornerRadius = new CornerRadius(999),
        Padding = new Thickness(8, 3),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new Ellipse
                {
                    Width = 5,
                    Height = 5,
                    Fill = DesignTokens.Brush(colour),
                    VerticalAlignment = VerticalAlignment.Center,
                },
                Text(text, T.Density.TextTiny, DesignTokens.Brush(colour), FontWeight.Medium, wrap: false),
            },
        },
    };

    /// <summary>A note: a panel with a coloured left edge. The prototype's <c>.note</c>.</summary>
    internal static Control Note(string message, Color edge) => new Border
    {
        Background = T.Surface2Brush,
        BorderBrush = DesignTokens.Brush(edge),
        BorderThickness = new Thickness(2, 0, 0, 0),
        CornerRadius = new CornerRadius(T.Density.Radius),
        Padding = new Thickness(12, 10),
        Child = Text(message, T.Density.TextSmall, T.TextDimBrush),
    };

    internal static Button Button(string caption, bool primary = false, bool danger = false)
    {
        var button = new Button
        {
            Content = Text(
                caption,
                T.Density.TextSmall,
                primary ? T.AccentForegroundBrush : danger ? T.DangerBrush : T.TextBrush,
                FontWeight.Medium,
                wrap: false),
            Height = T.Density.ControlHeight,
            Padding = new Thickness(12, 0),
            CornerRadius = new CornerRadius(T.Density.Radius),
            Background = primary ? T.AccentBrush : danger ? Brushes.Transparent : T.Surface2Brush,
            BorderBrush = primary ? T.AccentBrush : danger ? T.DangerBrush : T.Border2Brush,
            BorderThickness = new Thickness(T.Density.Hairline),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        button.Classes.Set(ChosenClass, primary);
        DimWhenDisabled(button);
        return button;
    }

    /// <summary>How strongly a button that cannot be pressed is drawn.</summary>
    internal const double DisabledOpacity = 0.4;

    /// <summary>
    /// A button that cannot be pressed keeps its own colours and is drawn faint. The theme's own
    /// disabled button is a pale slab, brighter than the live buttons beside it.
    /// </summary>
    private static void DimWhenDisabled(Button button)
    {
        button.Styles.Add(new Style(x => x.OfType<Button>().Class(":disabled"))
        {
            Setters = { new Setter(Visual.OpacityProperty, DisabledOpacity) },
        });

        button.Styles.Add(new Style(x => x.OfType<Button>().Class(":disabled")
            .Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, new TemplateBinding(TemplatedControl.BackgroundProperty)),
                new Setter(ContentPresenter.BorderBrushProperty, new TemplateBinding(TemplatedControl.BorderBrushProperty)),
            },
        });
    }

    /// <summary>On a primary button, which in a <see cref="ChoiceRow"/> is the current choice. No style uses it.</summary>
    internal const string ChosenClass = "chosen";

    /// <summary>
    /// A control with what goes beside it, a status line or a second button, each centred on the
    /// others' height. It wraps rather than clips when the window is narrow.
    /// </summary>
    internal static WrapPanel WithStatus(Control control, params Control[] status)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 8 };

        foreach (var child in status.Prepend(control))
        {
            child.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(child);
        }

        return row;
    }

    /// <summary>On a <see cref="ChoiceRow"/>. No style uses it.</summary>
    internal const string ChoiceRowClass = "choices";

    /// <summary>
    /// An empty row for buttons that are the choices of one setting. Marked, so a palette jump
    /// does not land on a choice that is not the current one.
    /// </summary>
    internal static StackPanel ChoiceRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Classes.Add(ChoiceRowClass);
        return row;
    }

    /// <summary>
    /// Makes a plain button from <see cref="Button"/> the primary one, or plain again, in place.
    /// </summary>
    /// <remarks>
    /// For a row of choices whose chosen one is drawn as primary, on a page that keeps its
    /// controls: the row is built once and lit here, rather than built again every time the
    /// choice changes and taking the pointer's hover with it.
    /// </remarks>
    internal static void SetPrimary(Button button, bool primary)
    {
        button.Background = primary ? T.AccentBrush : T.Surface2Brush;
        button.BorderBrush = primary ? T.AccentBrush : T.Border2Brush;
        button.Classes.Set(ChosenClass, primary);

        if (button.Content is TextBlock caption)
            caption.Foreground = primary ? T.AccentForegroundBrush : T.TextBrush;
    }

    internal static TextBox Input(string? watermark = null) => new()
    {
        Height = T.Density.ControlHeight,
        Padding = new Thickness(10, 0),
        FontSize = T.Density.TextSmall,
        FontFamily = Sans,
        Watermark = watermark,
        Background = T.BackgroundBrush,
        Foreground = T.TextBrush,
        BorderBrush = T.Border2Brush,
        BorderThickness = new Thickness(T.Density.Hairline),
        CornerRadius = new CornerRadius(T.Density.Radius),
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    /// <summary>
    /// A card's own on/off switch, for the card header's action slot: always the one word
    /// <strong>On</strong>, since the card's title says what is on.
    /// </summary>
    /// <param name="named">What the Ctrl K palette calls it: <paramref name="named"/> then "on".</param>
    internal static CheckBox CardSwitch(CheckBox box, string named)
    {
        box.Content = Text("On", T.Density.TextSmall, T.TextBrush, wrap: false);
        box.Tag = new SwitchMark(named);
        box.MinWidth = 0;
        box.MinHeight = 0;
        box.VerticalAlignment = VerticalAlignment.Center;

        // A box is taller than the title beside it; this keeps every card's header one height.
        box.Margin = new Thickness(0, -6);
        return box;
    }

    internal static Control Field(string label, Control input)
    {
        var name = Dim(label);

        return new StackPanel
        {
            Spacing = 4,
            Children = { name, input },
            Tag = new FieldMark(name, input),
        };
    }

    /// <summary>A hairline between two things, the web app's <c>--hairline</c> border.</summary>
    internal static Control Hairline() => new Border
    {
        Height = T.Density.Hairline,
        Background = T.BorderBrush,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    /// <summary>
    /// A key, drawn as a key. <paramref name="keys"/> is the registry's spelling: <c>mod+k</c>,
    /// <c>g e</c>, <c>?</c>. A chord is two caps with "then" between them.
    /// </summary>
    internal static Control Kbd(string keys)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var first = true;
        foreach (var combo in keys.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!first)
            {
                var then = Faint("then");
                then.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(then);
            }

            first = false;
            row.Children.Add(new Border
            {
                Background = T.Surface2Brush,
                BorderBrush = T.BorderBrush,
                BorderThickness = new Thickness(T.Density.Hairline),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1),
                MinWidth = 20,
                VerticalAlignment = VerticalAlignment.Center,
                Child = Text(KeyTokens.DescribeCombo(combo), T.Density.TextTiny, T.TextDimBrush, wrap: false),
            });
        }

        return row;
    }

    /// <summary>
    /// One row of a list the keyboard can move through: the palette, the filter picker. Lit when
    /// it is the one the cursor is on.
    /// </summary>
    internal static Button ListRow(Control content, bool active, Action press)
    {
        var button = new Button
        {
            Content = content,
            Height = T.Density.RowHeight,
            Padding = new Thickness(10, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = active ? T.Surface3Brush : Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(T.Density.Radius),
        };

        button.Click += (_, _) => press();
        return button;
    }

    /// <summary>
    /// A panel that opens over the window: the command palette, the shortcut sheet. Raised off
    /// the page with a shadow rather than a heavier border.
    /// </summary>
    internal static Border Sheet(Control child, double maxWidth) => new()
    {
        Background = T.SurfaceBrush,
        BorderBrush = T.Border2Brush,
        BorderThickness = new Thickness(T.Density.Hairline),
        CornerRadius = new CornerRadius(10),
        MaxWidth = maxWidth,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Top,
        BoxShadow = new BoxShadows(new BoxShadow
        {
            Blur = 32,
            OffsetY = 12,
            Color = Color.FromArgb(0x99, 0x00, 0x00, 0x00),
        }),
        Child = new Border { ClipToBounds = true, CornerRadius = new CornerRadius(10), Child = child },
    };

    /// <summary>A big number with a quiet label. The prototype's <c>.stat</c>.</summary>
    /// <param name="wrapLabel">For a label too long for its tile in a narrow window.</param>
    internal static Control Stat(string label, string value, IBrush? valueBrush = null, bool wrapLabel = false)
    {
        var name = Label(label);
        if (wrapLabel)
            name.TextWrapping = TextWrapping.Wrap;

        return new Border
        {
            Background = T.SurfaceBrush,
            BorderBrush = T.BorderBrush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    name,
                    Text(value, 22, valueBrush ?? T.TextBrush, FontWeight.Medium, wrap: false, mono: true),
                },
            },
        };
    }
}

/// <summary>
/// A folder somebody can name: a box with a folder button at its left end, which opens the
/// system's folder picker, and a "Use the usual folder" button for the caller to put under it.
/// </summary>
/// <remarks>
/// <para>Saves on Enter, when focus leaves the box and both buttons, when a folder is picked, and
/// when the page or the window goes while one of the buttons has focus, and only when the text
/// differs from what the window last put there or handed on. Moving between the box and its own
/// buttons is not leaving. Built once and kept across page builds, so a half-typed path is not
/// lost.</para>
/// <para>The picker is the system's own window. Only the path of the folder somebody picks comes
/// back; nothing in it is read here and nothing leaves the machine.</para>
/// </remarks>
internal sealed class FolderField
{
    private readonly Func<bool> _quiet;
    private readonly Action<string> _save;

    // What the window itself last put in the box, or has already handed on. Any other text is
    // somebody's typing that has not been saved.
    private string _filled = "";

    // The system's picker is open: wherever focus is meanwhile, the person has not left.
    private bool _picking;

    /// <param name="quiet">Whether the window is building or filling controls right now.</param>
    /// <param name="save">Gets the box's text as it stands; blank means the usual folder.</param>
    /// <param name="useUsual">Saves "no folder"; the box is already empty when it is called.</param>
    public FolderField(Func<bool> quiet, Action<string> save, Action useUsual)
    {
        _quiet = quiet;
        _save = save;

        Box = Ui.Input();
        Box.FontFamily = Ui.Mono;
        Box.KeyDown += (_, e) =>
        {
            if (e.Key is not Key.Enter)
                return;

            e.Handled = true;
            Save();
        };

        Choose = ChooseButton();
        Choose.Click += (_, _) => _ = CrashGuard.RunAsync("choosing a folder", PickAsync);

        Usual = Ui.Button("Use the usual folder");
        Usual.HorizontalAlignment = HorizontalAlignment.Left;
        Usual.Click += (_, _) =>
        {
            _filled = "";
            Box.Text = "";
            useUsual();
        };

        foreach (var part in Parts)
            part.LostFocus += (_, _) => Left();
    }

    public TextBox Box { get; }

    public Button Choose { get; }

    /// <summary>Not part of <see cref="Build"/>: the caller puts it under the box.</summary>
    public Button Usual { get; }

    private Control[] Parts => [Box, Choose, Usual];

    /// <summary>The box or button of this field that has focus, if one has.</summary>
    public Control? Focused => Parts.FirstOrDefault(part => part.IsFocused);

    /// <summary>Asks for a folder; null when the person cancels. A test puts its own here.</summary>
    internal Func<TopLevel, Task<string?>> Picker { get; set; } = AskSystemAsync;

    /// <summary>The box and the folder button. "Use the usual folder" stays as it is.</summary>
    public bool IsEnabled
    {
        set
        {
            Box.IsEnabled = value;
            Choose.IsEnabled = value;
        }
    }

    /// <summary>
    /// The button and then its box, which is also the Tab order. No label is drawn; the Ctrl K
    /// palette still lists it as "Folder".
    /// </summary>
    public Control Build()
    {
        MainWindow.DetachFromParent(Box);
        MainWindow.DetachFromParent(Choose);
        MainWindow.DetachFromParent(Usual);
        Grid.SetColumn(Box, 1);

        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8,
            Children = { Choose, Box },
            Tag = new FieldMark(Ui.Dim("Folder"), Box),
        };
    }

    /// <summary>
    /// Puts the saved folder in the box, with the one in use as grey text under a blank. The box
    /// is not refilled while the person is in it, or while it holds typing not yet saved.
    /// </summary>
    public void Show(string? saved, string usual)
    {
        Box.Watermark = usual;

        if (Box.IsFocused || (Box.Text ?? "") != _filled)
            return;

        _filled = saved ?? "";
        Box.Text = _filled;
    }

    /// <summary>
    /// For a page or a window about to go: saves when one of the buttons has focus. Called before
    /// it goes, because the focus lost to the page being built comes during a draw, which saves
    /// nothing. Focus in the box itself is not this method's business.
    /// </summary>
    public void LeaveFromButton()
    {
        if (Choose.IsFocused || Usual.IsFocused)
            Save();
    }

    /// <summary>Saves when focus goes from the box or a button to something outside the field.</summary>
    private void Left()
    {
        if (_picking)
            return;

        var now = TopLevel.GetTopLevel(Box)?.FocusManager?.GetFocusedElement();
        if (Parts.Any(part => ReferenceEquals(part, now)))
            return;

        Save();
    }

    /// <summary>Hands on what the box holds. A box nobody typed in saves nothing.</summary>
    private void Save()
    {
        // Focus lost to a page being built, or to the box's own cut and paste menu, is not the
        // person leaving: the path may be half typed.
        if (_quiet() || Box.ContextFlyout?.IsOpen == true)
            return;

        var typed = Box.Text ?? "";
        if (typed == _filled)
            return;

        _filled = typed;
        _save(typed);
    }

    /// <summary>Opens the folder picker; a picked folder is saved at once, cancel changes nothing.</summary>
    private async Task PickAsync()
    {
        if (TopLevel.GetTopLevel(Choose) is not { } window)
            return;

        string? path;
        _picking = true;
        try
        {
            path = await Picker(window);
        }
        finally
        {
            _picking = false;
        }

        if (path is null)
            return;

        Box.Text = path;
        Save();
    }

    private static async Task<string?> AskSystemAsync(TopLevel window)
    {
        var picked = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = false,
        });

        return picked.Count == 0 ? null : picked[0].TryGetLocalPath();
    }

    private static Button ChooseButton()
    {
        var button = Ui.Button("");
        button.Content = new Avalonia.Controls.Shapes.Path
        {
            // Lucide's folder.
            Data = Geometry.Parse(
                "M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9" +
                "A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z"),
            Stroke = Ui.T.TextBrush,
            StrokeThickness = 1.6,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Stretch = Stretch.Uniform,
            Width = 16,
            Height = 16,
        };
        button.Width = Ui.T.Density.ControlHeight;
        button.Padding = new Thickness(0);
        AutomationProperties.SetName(button, "Choose folder");
        return button;
    }
}
