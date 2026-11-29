using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Modbot.Companion.Overlay;
using Modbot.Overlay.Interaction;
using Path = Avalonia.Controls.Shapes.Path;

namespace Modbot.Overlay.Views;

/// <summary>
/// The bar under a headset panel: whether it is up, and the two switches on it.
/// </summary>
/// <param name="Showing">Up while a controller's ray is on the panel; drawn as nothing otherwise.</param>
/// <param name="Locked">The panel cannot be picked up, moved or resized.</param>
/// <param name="ClickThrough">The panel lets rays through to VRChat; only the bar, the X and Dictate still answer.</param>
/// <param name="Hints">
/// The controller hints, or null for none. The main panel draws them beside the bar; the
/// notification panel, which has no room beside its bar, draws them over its box: at its foot, or
/// at its top while the cards sit at the foot.
/// </param>
/// <param name="WidthInMetres">
/// How long the panel's square is on a side in the room, so the bar and the hints can be drawn the same physical size
/// on every panel. Zero (not known) draws the hints at the pop-up panel's pixel size and the bar as it is at
/// the panel's ordinary width. Part of the bar so that stretching the panel, or changing its width, draws them again.
/// </param>
/// <param name="Corner">
/// The resize corner is drawn at the panel's bottom right: edit mode, and the panel is unlocked,
/// not click-through and not on a wrist.
/// </param>
/// <param name="Wide">How many times wider than ordinary the panel has been made. Part of the bar so that resizing the panel draws it again.</param>
/// <param name="Tall">How many times taller than ordinary the panel has been made.</param>
public readonly record struct PanelBar(
    bool Showing,
    bool Locked,
    bool ClickThrough,
    ControlHints? Hints = null,
    double WidthInMetres = 0,
    bool Corner = false,
    double Wide = 1,
    double Tall = 1)
{
    /// <summary>
    /// The bar for a placement, up or not. A locked panel cannot be moved and one letting rays
    /// through is not pointed at, so neither gets hints, and neither gets the resize corner.
    /// </summary>
    /// <param name="corner">Whether this panel has a resize corner at all while it is edited: edit mode, and not on a wrist.</param>
    public static PanelBar For(OverlayPlacement placement, bool showing, ControlHints? hints = null, bool corner = false)
    {
        var shown = placement.Locked || placement.ClickThrough ? null : hints;
        return new(
            showing,
            placement.Locked,
            placement.ClickThrough,
            shown,
            placement.Side,
            corner && !placement.Locked && !placement.ClickThrough,
            placement.Wide,
            placement.Tall);
    }
}

/// <summary>
/// Puts a panel's contents, the bar under them and the cursor over both into one frame, the way
/// XSOverlay puts a bar under each of its windows.
/// </summary>
/// <remarks>
/// <para><strong>Inside the texture.</strong> The panel is one square picture and the room only
/// knows it as a square, so the bar is drawn into the bottom of that square rather than hung under
/// it. The contents are held above the bar's row, so a long roster is cut short before it reaches
/// the bar instead of running under it.</para>
/// <para><strong>Laid out whether it shows or not.</strong> A hidden bar is drawn at no opacity
/// rather than left out, so the contents never jump when it appears, and a ray that lands where the
/// bar is finds it on the very first poll — which is what lets a panel that lets rays through still
/// be switched back.</para>
/// <para>Nothing here reads a controller. What is up, locked or let through is decided by the host
/// and handed in.</para>
/// </remarks>
public static class PanelFrame
{
    private static DesignTokens T => DesignTokens.Vr;

    /// <summary>
    /// The bar drawn on a 1,024-pixel texture about 45 cm across (the main panel at its ordinary width).
    /// Every panel's bar is this one, stretched by <see cref="BarFor"/> to the same size in the room.
    /// </summary>
    public static readonly BarSize MainSize = new(Button: 72, Icon: 40, Gap: 12, Padding: 8, Above: 4);

    /// <summary>One bar button's size in the room, in metres, on every panel: the main panel's at its ordinary width (about 3.2 cm).</summary>
    public static double ButtonMetres => MainSize.Button * OverlayPlacement.Default.Width / OverlayHost.DefaultResolution;

    /// <summary>
    /// The bar for a panel, drawn <see cref="ButtonMetres"/> a button whatever the panel's width or
    /// texture, worked out from how many of its pixels are a metre. A panel whose width is not known
    /// is taken at <paramref name="ordinaryMetres"/>, its width before it is made wider or taller.
    /// </summary>
    /// <param name="side">The panel's square canvas in pixels, which <see cref="PanelBar.WidthInMetres"/> is the length of.</param>
    /// <param name="ordinaryMetres">The panel's width in the room at its ordinary shape and width setting.</param>
    /// <param name="room">
    /// The most the bar's row may take of the panel's height, or unlimited. A narrow panel has more
    /// pixels to a metre, so a bar of one real size would outgrow a margin of fixed pixels and run off the
    /// texture; the bar is then drawn as large as the room allows.
    /// </param>
    public static BarSize BarFor(PanelBar bar, double side, double ordinaryMetres, double room = double.PositiveInfinity)
    {
        var metres = bar.WidthInMetres > 0 ? bar.WidthInMetres : ordinaryMetres * Math.Max(bar.Wide, bar.Tall);
        var scale = ButtonMetres * (side / metres) / MainSize.Button;

        // The row is the bar's pixels (which scale) and its two hairlines (which do not).
        var ownPixels = MainSize.Row - (T.Density.Hairline * 2);
        return MainSize.Scaled(Math.Min(scale, Math.Max(0, room - (T.Density.Hairline * 2)) / ownPixels));
    }

    /// <summary>How big the bar is drawn, in panel pixels.</summary>
    /// <param name="Button">One button, square.</param>
    /// <param name="Icon">The picture inside a button.</param>
    /// <param name="Gap">Between the two buttons.</param>
    /// <param name="Padding">Between the bar's edge and the buttons.</param>
    /// <param name="Above">Between the contents and the bar.</param>
    public readonly record struct BarSize(double Button, double Icon, double Gap, double Padding, double Above)
    {
        /// <summary>The whole row the bar takes, from the bottom of the contents down.</summary>
        public double Row => Above + Button + (Padding * 2) + (T.Density.Hairline * 2);

        /// <summary>The bar's own width: two buttons, the gap and the padding.</summary>
        public double Width => (Button * 2) + Gap + (Padding * 2) + (T.Density.Hairline * 2);

        /// <summary>The same bar drawn <paramref name="by"/> times bigger; its hairlines stay as thin as they were.</summary>
        public BarSize Scaled(double by) => new(Button * by, Icon * by, Gap * by, Padding * by, Above * by);
    }

    /// <summary>
    /// How much to stretch a hint pill, drawn as the pop-up panel draws it (text <c>TextTiny</c>,
    /// padding 8 by 3), so it comes out the same physical size on a panel of any width and texture.
    /// The pop-up panel at its default width is 1: the box's 256 pixels are
    /// <see cref="NotifyOverlaySettings.DefaultWidth"/> metres. This is the one place that size is
    /// set; every panel that shows hints draws them through it.
    /// </summary>
    /// <remarks>
    /// Held to what a stack of <see cref="MostHintLines"/> lines may take of the panel's side
    /// (<see cref="HintShare"/>): the narrower the panel, the more pixels a centimetre is, and a
    /// pill kept to one physical size would grow until it filled the panel. At the widths the
    /// panels start at, the cap is not reached.
    /// </remarks>
    /// <param name="side">The panel's texture size in pixels.</param>
    public static double HintScale(PanelBar bar, double side)
    {
        if (bar.WidthInMetres <= 0)
            return 1;

        var same = side / bar.WidthInMetres * (NotifyOverlaySettings.DefaultWidth / NotifyOverlaySettings.BoxPixels);

        // A pill at scale 1: its lines (about 1.25 times the text), the padding and the border.
        var pill = (MostHintLines * T.Density.TextTiny * 1.25) + 6 + (T.Density.Hairline * 2);
        return Math.Min(same, HintShare * side / pill);
    }

    /// <summary>The most of a panel's side that a stack of hint lines may take.</summary>
    private const double HintShare = 0.4;

    /// <summary>The most lines a hint wraps onto beside the main panel's bar.</summary>
    private const double MostHintLines = 3;

    /// <summary>
    /// The main panel: its cards from the top, and the bar straight under the last of them; with no
    /// cards at all, the bar at the panel's foot by the resize corner.
    /// </summary>
    /// <param name="content">What <see cref="OverlayView.Build"/> made, without a cursor.</param>
    /// <param name="height">The panel's height in pixels: the texture's, or the texture's times how tall the panel has been made.</param>
    /// <param name="width">
    /// The panel's width in pixels, when it has been made wider or taller than the texture's square;
    /// null is as wide as it is tall. The rectangle sits at the top left of a square as long as its longer side.
    /// </param>
    /// <param name="canvas">
    /// How long the square the rectangle sits in is on a side, in pixels, which the bar's size is worked out
    /// against; null is the longer of the width and the height. It is given when the rectangle is narrower than
    /// the texture is wide, as the headset's frame is.
    /// </param>
    public static Control Main(Control content, PanelBar bar, PanelCursor? cursor, double height, double? width = null, double? canvas = null)
    {
        ArgumentNullException.ThrowIfNull(content);

        var across = width ?? height;
        var side = canvas ?? Math.Max(across, height);
        var size = BarFor(bar, side, OverlayPlacement.Default.Width);
        content.VerticalAlignment = VerticalAlignment.Top;

        // Nothing to show (the idle screen is 0 tall): the bar would sit at the top of the panel
        // while the resize corner sits at its foot. With no cards to be under, it goes to the foot
        // by the corner. Any content leaves the bar straight under it.
        content.Measure(new Size(across, double.PositiveInfinity));
        var empty = content.DesiredSize.Height <= 0;

        var above = new Border
        {
            Background = Brushes.Transparent,
            MinHeight = empty ? Math.Max(0, height - size.Row) : 0,
            MaxHeight = Math.Max(0, height - size.Row),
            ClipToBounds = true,
            Child = content,
        };

        var column = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Top,
            Children = { above, BarRow(bar, size, across, side, bar.Corner ? MainGrip + MainSize.Padding : 0) },
        };

        // Narrower than the square it sits in: the column is the rectangle, from the left.
        if (across < height)
        {
            column.Width = across;
            column.HorizontalAlignment = HorizontalAlignment.Left;
        }

        if (!bar.Corner)
            return WithCursor(column, cursor);

        var grip = Grip(MainGrip);
        grip.HorizontalAlignment = HorizontalAlignment.Right;
        grip.VerticalAlignment = VerticalAlignment.Bottom;
        grip.Margin = new Thickness(0, 0, MainSize.Padding, MainSize.Padding);

        return WithCursor(
            new Panel
            {
                Width = across,
                Height = height,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Children = { column, grip },
            },
            cursor);
    }

    /// <summary>The resize corner on the main panel, in panel pixels: bigger than a bar button.</summary>
    private const double MainGrip = 128;

    /// <summary>The resize corner on the notification panel, in panel pixels.</summary>
    private const double NotificationGrip = 52;

    /// <summary>How far the notification panel's resize corner sits from the box's edge, in panel pixels.</summary>
    private const double NotificationGripMargin = 3;

    /// <summary>
    /// The resize corner: two thick, see-through slanted strokes, the mark a window's corner wears,
    /// on nothing. The square around them is clear but still takes a press (a transparent brush, not
    /// none, so the press finds it). Tagged so a trigger held on it can be told from a press anywhere else.
    /// </summary>
    private static Border Grip(double side) => new()
    {
        Tag = new OverlayTarget.ResizeCorner(),
        Width = side,
        Height = side,
        Background = Brushes.Transparent,
        Child = new Viewbox
        {
            Width = side * 0.85,
            Height = side * 0.85,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Path
            {
                Data = Geometry.Parse("M21,3 L3,21 M21,12 L12,21"),
                Stroke = new SolidColorBrush(T.Palette.Text, 0.55),
                StrokeThickness = 3.2,
                StrokeLineCap = PenLineCap.Round,
                Width = 24,
                Height = 24,
            },
        },
    };

    /// <summary>
    /// The bar, and beside it the controller hints while there are any. The bar stays in the
    /// middle and the hints fill the row's two sides, so the row is as tall as it was and nothing
    /// above it moves.
    /// </summary>
    /// <param name="across">How wide the row is: the bar is in the middle of it.</param>
    /// <param name="side">The square canvas's side, which the hints are sized by.</param>
    /// <param name="corner">How much of the row's right end the resize corner takes.</param>
    private static Control BarRow(PanelBar bar, BarSize size, double across, double side, double corner)
    {
        var strip = Bar(bar, size);
        if (bar.Hints is not { } hints)
            return strip;

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*") };
        Grid.SetColumn(strip, 1);
        row.Children.Add(strip);

        var scale = HintScale(bar, side);
        var room = ((across - size.Width) / 2) - (size.Padding * 2);

        var left = HintColumn([hints.Move, hints.Resize], HorizontalAlignment.Right, size, scale, room);
        Grid.SetColumn(left, 0);
        row.Children.Add(left);

        var right = HintColumn([hints.Distance], HorizontalAlignment.Left, size, scale, Math.Max(0, room - corner));
        Grid.SetColumn(right, 2);
        row.Children.Add(right);

        return row;
    }

    /// <summary>
    /// Hints stacked beside the bar, against it, level with its middle. At the size the pop-up's
    /// pills are, a long one wraps onto more lines than the row is tall; the stack then grows
    /// upward over the foot of the cards, so nothing moves and the bar's row stays as it was.
    /// </summary>
    /// <param name="room">The widest a pill may be: what the row has on this side of the bar.</param>
    private static Control HintColumn(ControlHint?[] hints, HorizontalAlignment against, BarSize size, double scale, double room)
    {
        var stack = new StackPanel { Spacing = 4 * scale };

        foreach (var hint in hints.OfType<ControlHint>())
            stack.Children.Add(Hint(hint, scale, room));

        // A Canvas, because a Grid cell would cut the stack to the row's height. Measured here so it
        // can be centred on the bar, and kept off the texture's foot when it is taller than the row.
        stack.Measure(new Size(room, double.PositiveInfinity));
        var top = Math.Min(((size.Above + size.Row) / 2) - (stack.DesiredSize.Height / 2), size.Row - stack.DesiredSize.Height);
        Canvas.SetTop(stack, top);

        if (against == HorizontalAlignment.Right)
            Canvas.SetRight(stack, size.Padding * 2);
        else
            Canvas.SetLeft(stack, size.Padding * 2);

        return new Canvas { Children = { stack } };
    }

    /// <summary>
    /// One hint as a pill: the control in the text colour, what it does beside it in the dim one.
    /// Lit, with the accent colours, while the control it names is held down.
    /// </summary>
    /// <param name="scale">How much to stretch it from the pop-up's own size: <see cref="HintScale"/>.</param>
    /// <param name="maxWidth">
    /// The widest the pill may be; its words wrap onto a second line rather than run past it.
    /// Unlimited keeps them on one line.
    /// </param>
    private static Control Hint(ControlHint hint, double scale, double maxWidth = double.PositiveInfinity) => new Border
    {
        Background = hint.Lit ? T.AccentDimBrush : T.SurfaceBrush,
        BorderBrush = hint.Lit ? T.AccentBrush : T.Border2Brush,
        BorderThickness = new Thickness(T.Density.Hairline * scale),
        CornerRadius = new CornerRadius(T.Density.Radius * 2 * scale),
        Padding = new Thickness(8 * scale, 3 * scale),
        MaxWidth = maxWidth,
        HorizontalAlignment = HorizontalAlignment.Left,
        Child = new TextBlock
        {
            FontSize = T.Density.TextTiny * scale,
            FontFamily = new FontFamily(DesignTokens.FontFamily),
            TextWrapping = double.IsFinite(maxWidth) ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Inlines = new InlineCollection
            {
                new Run($"{hint.Control}:") { FontWeight = FontWeight.SemiBold, Foreground = T.TextBrush },
                new Run($" {hint.Action}") { Foreground = T.TextDimBrush },
            },
        },
    };

    /// <summary>
    /// The notification panel: a fixed box the pop-ups stack in, outlined while it can still be
    /// moved, with the bar under it.
    /// </summary>
    /// <remarks>
    /// The box is there even with nothing in it, because an empty panel is still a thing that can
    /// be picked up. Outlined while unlocked, so it can be found and placed; once locked the
    /// outline goes and an empty panel draws nothing again, apart from the bar while a ray is on it.
    /// While unlocked the whole box is one target, so a ray finds the panel anywhere on it, in the
    /// gaps between the cards and when there are none, and not only on a card or the bar.
    /// </remarks>
    /// <param name="cards">What <see cref="NotificationView.Build"/> made.</param>
    /// <param name="side">The panel's design size in pixels before it is made wider or taller; the box is the same share of it at any size.</param>
    /// <param name="wide">How many times wider than ordinary the box is.</param>
    /// <param name="tall">How many times taller than ordinary the box is: room for more pop-ups.</param>
    /// <param name="atBottom">
    /// Whether the cards sit on the foot of the box rather than hang from its top, for a panel on a bottom spot.
    /// The hint pills then go to the top of the box, which is the end the cards leave free.
    /// </param>
    /// <param name="editing">
    /// Whether edit mode is on. Cards on the foot of the box then stop above the resize corner. They stay there
    /// while the panel is carried, when the corner is not drawn, so taking hold of it does not move them.
    /// </param>
    public static Control Notification(Control cards, PanelBar bar, PanelCursor? cursor, double side, double wide = 1, double tall = 1, bool atBottom = false, bool editing = false)
    {
        ArgumentNullException.ThrowIfNull(cards);

        var edge = atBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        cards.VerticalAlignment = edge;

        var boxSide = side * NotifyOverlaySettings.BoxPixels / NotifyOverlaySettings.PanelPixels;
        var canvas = side * Math.Max(wide, tall);

        // The bar has the strip under the box to fit in: the canvas below the box, which a taller panel has more of.
        var size = BarFor(bar, canvas, NotifyOverlaySettings.DefaultWidth * NotifyOverlaySettings.PanelPerBox, canvas - (boxSide * tall));
        var boxWide = boxSide * wide;
        var box = new Panel
        {
            Width = boxWide,
            Height = boxSide * tall,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            ClipToBounds = true,
            Tag = bar.Locked ? null : new OverlayTarget.PopUpBox(),
        };
        if (!bar.Locked)
        {
            box.Children.Add(new Rectangle
            {
                Stroke = new SolidColorBrush(T.Palette.TextDim, 0.7),
                StrokeThickness = 2,
                StrokeDashArray = [4, 3],
                RadiusX = 6,
                RadiusY = 6,
            });
        }

        var gripRoom = atBottom && editing && !bar.Locked && !bar.ClickThrough ? NotificationGrip + NotificationGripMargin : 0;
        box.Children.Add(new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(NotificationBoxPadding, NotificationBoxPadding, NotificationBoxPadding, NotificationBoxPadding + gripRoom),
            Child = Whole(cards, boxWide - (2 * NotificationBoxPadding), (boxSide * tall) - (2 * NotificationBoxPadding) - gripRoom, edge),
        });

        if (bar.Hints is { } hints)
            box.Children.Add(BoxHints(hints, boxWide, HintScale(bar, canvas), atTop: atBottom));

        if (bar.Corner)
        {
            var grip = Grip(NotificationGrip);
            grip.HorizontalAlignment = HorizontalAlignment.Right;
            grip.VerticalAlignment = VerticalAlignment.Bottom;
            grip.Margin = new Thickness(0, 0, NotificationGripMargin, NotificationGripMargin);
            box.Children.Add(grip);
        }

        var column = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Top,
            Children = { box, Bar(bar, size) },
        };

        // Narrower than the square it sits in: the box keeps its margin, and the column is the rectangle.
        var across = boxWide + (side - boxSide);
        if (across < canvas)
        {
            column.Width = across;
            column.HorizontalAlignment = HorizontalAlignment.Left;
        }

        return WithCursor(column, cursor);
    }

    /// <summary>The room between the pop-up panel's box and its cards, on every side.</summary>
    private const double NotificationBoxPadding = 3;

    /// <summary>
    /// The pop-up cards, all of them whole: as laid out while they fit the room's height, and drawn
    /// smaller together, by just enough, when they are taller than it.
    /// </summary>
    /// <remarks>
    /// <see cref="Zoom"/> lays them out wider by the same step it draws them smaller, so they still
    /// fill the box's width, and a tap is still matched to the card and button under it.
    /// </remarks>
    private static Control Whole(Control cards, double width, double height, VerticalAlignment edge)
    {
        cards.Measure(new Size(width, double.PositiveInfinity));
        var needed = cards.DesiredSize.Height;

        return needed <= height
            ? cards
            : new Zoom(height / needed, cards) { VerticalAlignment = edge };
    }

    /// <summary>The share of the chat panel's square its box takes: the same as the pop-up panel's.</summary>
    public const double ChatBoxShare = 0.88;

    /// <summary>The X on the chat panel, in panel pixels.</summary>
    private const double CloseSide = 36;

    /// <summary>
    /// The chat panel: a solid box with a heading and an X at the top and the messages under them,
    /// with the bar under the box and the resize corner at its foot in edit mode.
    /// </summary>
    /// <remarks>
    /// The box is always there while the panel is up, so it can be taken anywhere on it. Its ground is
    /// as see-through as <c>alpha</c> says; what is on it stays solid. The X works whether or not edit
    /// mode is on.
    /// </remarks>
    /// <param name="log">What <see cref="ChatView.Build"/> made.</param>
    /// <param name="side">The panel's design size in pixels before it is made wider or taller.</param>
    /// <param name="wide">How many times wider than ordinary the box is.</param>
    /// <param name="tall">How many times taller than ordinary the box is.</param>
    /// <param name="foot">What goes along the foot of the box under the messages (<see cref="ChatView.Foot"/>), or null for nothing.</param>
    /// <param name="alpha">The opacity of the box's ground; 255 is solid.</param>
    public static Control Chat(Control log, PanelBar bar, PanelCursor? cursor, double side, double wide = 1, double tall = 1, Control? foot = null, byte alpha = 255)
    {
        ArgumentNullException.ThrowIfNull(log);

        var boxSide = side * ChatBoxShare;
        var canvas = side * Math.Max(wide, tall);
        var size = BarFor(bar, canvas, ChatHost.DefaultWidth, canvas - (boxSide * tall));
        var boxWide = boxSide * wide;

        var heading = new TextBlock
        {
            Text = "Chat",
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = T.Density.TextBase,
            FontFamily = new FontFamily(DesignTokens.FontFamily),
            FontWeight = FontWeight.SemiBold,
            Foreground = T.TextDimBrush,
        };

        var close = new Border
        {
            Tag = new OverlayTarget.CloseChat(),
            Width = CloseSide,
            Height = CloseSide,
            HorizontalAlignment = HorizontalAlignment.Right,
            CornerRadius = new CornerRadius(CloseSide / 2),
            Background = T.Surface2Brush,
            BorderBrush = T.Border2Brush,
            BorderThickness = new Thickness(T.Density.Hairline),
            Child = new Viewbox
            {
                Width = CloseSide * 0.4,
                Height = CloseSide * 0.4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Path
                {
                    Data = Geometry.Parse("M0,0 L10,10 M10,0 L0,10"),
                    Stroke = T.TextBrush,
                    StrokeThickness = 1.6,
                    StrokeLineCap = PenLineCap.Round,
                },
            },
        };

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 6) };
        Grid.SetColumn(close, 1);
        top.Children.Add(heading);
        top.Children.Add(close);

        var inside = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(10) };
        Grid.SetRow(log, 1);
        inside.Children.Add(top);
        inside.Children.Add(log);

        if (foot is not null)
        {
            Grid.SetRow(foot, 2);
            inside.Children.Add(foot);
        }

        var box = new Panel
        {
            Width = boxWide,
            Height = boxSide * tall,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            ClipToBounds = true,
            Children =
            {
                new Border
                {
                    Background = T.SurfaceGround(alpha),
                    BorderBrush = T.Border2Brush,
                    BorderThickness = new Thickness(T.Density.Hairline),
                    CornerRadius = new CornerRadius(T.Density.Radius * 2),
                    Child = inside,
                },
            },
        };

        if (bar.Hints is { } hints)
            box.Children.Add(BoxHints(hints, boxWide, HintScale(bar, canvas)));

        if (bar.Corner)
        {
            var grip = Grip(NotificationGrip);
            grip.HorizontalAlignment = HorizontalAlignment.Right;
            grip.VerticalAlignment = VerticalAlignment.Bottom;
            grip.Margin = new Thickness(0, 0, NotificationGripMargin, NotificationGripMargin);
            box.Children.Add(grip);
        }

        var column = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Top,
            Children = { box, Bar(bar, size) },
        };

        // Narrower than the square it sits in: the box keeps its margin, and the column is the rectangle.
        var across = boxWide + (side - boxSide);
        if (across < canvas)
        {
            column.Width = across;
            column.HorizontalAlignment = HorizontalAlignment.Left;
        }

        return WithCursor(column, cursor);
    }

    /// <summary>
    /// The show and hide button: its card in the middle of the picture, and the bar in a strip of its
    /// own under the card while the bar is there at all (edit mode).
    /// </summary>
    /// <remarks>
    /// <para>The card is the same size and in the same place with the bar there or not (user,
    /// 2026-10-18; it used to give up a row to the bar, so the card shrank and its middle moved up when
    /// edit mode came on). The picture is a square with clear ground around the card
    /// (<see cref="OverlayButton.EdgePixels"/> on every side), and the room is told the square is
    /// that much bigger around the same middle (<see cref="OverlayButton.Drawn"/>). With the bar
    /// off the ground is empty, and a ray on it looks past the button
    /// (<see cref="OverlayTargets.Drawn"/> finds nothing there).</para>
    /// <para>The bar never covers the eye or the words. The button is small, so the bar is the only
    /// thing beside the card, and it has no room for hints.</para>
    /// </remarks>
    /// <param name="card">What <see cref="ButtonView.Build"/> made, without a cursor.</param>
    /// <param name="bar">The bar, or null while edit mode is off.</param>
    /// <param name="side">The button's texture size in pixels (the card and its ground), which the bar is sized by.</param>
    public static Control Button(Control card, PanelBar? bar, PanelCursor? cursor, double side = OverlayButton.PanelPixels)
    {
        ArgumentNullException.ThrowIfNull(card);

        var cardSide = side * OverlayButton.CardPixels / OverlayButton.PanelPixels;
        var edge = (side - cardSide) / 2;

        var frame = new Panel
        {
            Width = side,
            Height = side,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Children =
            {
                new Panel
                {
                    Width = cardSide,
                    Height = cardSide,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { card },
                },
            },
        };

        if (bar is { } shown)
        {
            // The strip under the card is as tall as the ground there; the bar is held to it.
            var strip = Bar(shown, BarFor(shown, side, OverlayButton.CornerWidth * OverlayButton.CanvasScale, edge));
            strip.VerticalAlignment = VerticalAlignment.Top;
            frame.Children.Add(new Panel
            {
                Width = side,
                Height = edge,
                Margin = new Thickness(0, edge + cardSide, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Children = { strip },
            });
        }

        return WithCursor(frame, cursor);
    }

    /// <summary>
    /// The hints over the notification box, at its foot or its top, one pill under another. The
    /// bar's row has no room for them: it is about two thirds the width of the box, and the longest
    /// hint is not much narrower than the box. A pill that would run past the box wraps instead.
    /// These are the pills every panel's hints are sized after (<see cref="HintScale"/>).
    /// </summary>
    private static Control BoxHints(ControlHints hints, double boxSide, double scale, bool atTop = false)
    {
        var stack = new StackPanel
        {
            Spacing = 4 * scale,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = atTop ? VerticalAlignment.Top : VerticalAlignment.Bottom,
            Margin = new Thickness(0, atTop ? 8 * scale : 0, 0, atTop ? 0 : 8 * scale),
        };

        foreach (var hint in new[] { hints.Move, hints.Resize, hints.Distance }.OfType<ControlHint>())
        {
            var pill = Hint(hint, scale, boxSide - 16);
            pill.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(pill);
        }

        return stack;
    }

    private static Control WithCursor(Control frame, PanelCursor? cursor)
        => cursor is { } where
            ? new Panel { Children = { frame, new OverlayView.CursorLayer(where) } }
            : frame;

    /// <summary>
    /// The bar under the desktop window's panel in edit mode: the lock and the hand, drawn as the headset's bar
    /// is, at half its pixel size (the desktop window is laid out at half the headset's size). One target each
    /// (<see cref="OverlayTarget.Lock"/>, <see cref="OverlayTarget.ClickThrough"/>) and the bar's own
    /// (<see cref="OverlayTarget.Bar"/>), so the window can tell a press on a button from a press on the bar.
    /// </summary>
    public static Control EditBar(bool locked, bool clickThrough)
        => Bar(new PanelBar(true, locked, clickThrough), MainSize.Scaled(0.5));

    /// <summary>The bar itself: a rounded strip with the lock and the hand on it.</summary>
    private static Control Bar(PanelBar bar, BarSize size)
    {
        var strip = new Border
        {
            Tag = new OverlayTarget.Bar(),
            Background = T.SurfaceBrush,
            BorderBrush = T.Border2Brush,
            BorderThickness = new Thickness(T.Density.Hairline),
            CornerRadius = new CornerRadius((size.Button / 2) + size.Padding),
            Padding = new Thickness(size.Padding),
            Margin = new Thickness(0, size.Above, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = bar.Showing ? 1 : 0,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = size.Gap,
                Children =
                {
                    Button(new OverlayTarget.Lock(), bar.Locked, LockIcon(bar.Locked, Foreground(bar.Locked)), size),
                    Button(
                        new OverlayTarget.ClickThrough(),
                        bar.ClickThrough,
                        HandIcon(bar.ClickThrough, Foreground(bar.ClickThrough), Background(bar.ClickThrough)),
                        size),
                },
            },
        };

        return strip;
    }

    private static IBrush Foreground(bool on) => on ? T.AccentForegroundBrush : T.TextBrush;

    private static IBrush Background(bool on) => on ? T.AccentBrush : T.Surface2Brush;

    private static Control Button(OverlayTarget target, bool on, Control icon, BarSize size) => new Border
    {
        Tag = target,
        Width = size.Button,
        Height = size.Button,
        CornerRadius = new CornerRadius(size.Button / 2),
        Background = Background(on),
        BorderBrush = on ? T.AccentBrush : T.Border2Brush,
        BorderThickness = new Thickness(T.Density.Hairline),
        Child = new Viewbox
        {
            Width = size.Icon,
            Height = size.Icon,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = icon,
        },
    };

    /// <summary>
    /// A padlock on a 24-unit square: shut when <paramref name="locked"/>, its shackle lifted
    /// out of the body when not.
    /// </summary>
    public static Control LockIcon(bool locked, IBrush brush)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };

        canvas.Children.Add(new Path
        {
            Data = Geometry.Parse(locked
                ? "M8,11 V8 A4,4 0 0 1 16,8 V11"
                : "M16,11 V6 A4,4 0 0 0 8,6 V7.5"),
            Stroke = brush,
            StrokeThickness = 2.4,
            StrokeLineCap = PenLineCap.Round,
        });

        var body = new Border
        {
            Width = 15,
            Height = 10.5,
            CornerRadius = new CornerRadius(2),
            Background = brush,
        };
        Canvas.SetLeft(body, 4.5);
        Canvas.SetTop(body, 10.5);
        canvas.Children.Add(body);

        return canvas;
    }

    /// <summary>
    /// An open hand on a 24-unit square, struck through when the panel lets rays through.
    /// </summary>
    /// <param name="background">What the stroke is cut out of, so it reads as a gap in the hand.</param>
    public static Control HandIcon(bool through, IBrush brush, IBrush background)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };

        void Piece(double left, double top, double width, double height, double radius)
        {
            var piece = new Border
            {
                Width = width,
                Height = height,
                CornerRadius = new CornerRadius(radius),
                Background = brush,
            };
            Canvas.SetLeft(piece, left);
            Canvas.SetTop(piece, top);
            canvas.Children.Add(piece);
        }

        // Four fingers, the middle two tallest, over a palm, with the thumb out to the left.
        Piece(7.0, 5.5, 2.8, 9, 1.4);
        Piece(10.1, 3.0, 2.8, 11, 1.4);
        Piece(13.2, 3.5, 2.8, 10.5, 1.4);
        Piece(16.3, 5.5, 2.8, 9, 1.4);
        Piece(7.0, 11.0, 12.1, 10.5, 3.5);
        canvas.Children.Add(new Line
        {
            StartPoint = new Point(8.8, 17.5),
            EndPoint = new Point(4.4, 12.2),
            Stroke = brush,
            StrokeThickness = 2.8,
            StrokeLineCap = PenLineCap.Round,
        });

        if (through)
        {
            canvas.Children.Add(new Line
            {
                StartPoint = new Point(3, 3),
                EndPoint = new Point(21, 21),
                Stroke = background,
                StrokeThickness = 5,
                StrokeLineCap = PenLineCap.Round,
            });
            canvas.Children.Add(new Line
            {
                StartPoint = new Point(3, 3),
                EndPoint = new Point(21, 21),
                Stroke = brush,
                StrokeThickness = 2.2,
                StrokeLineCap = PenLineCap.Round,
            });
        }

        return canvas;
    }
}
