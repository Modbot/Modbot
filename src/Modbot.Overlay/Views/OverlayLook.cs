using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Modbot.Companion.Presentation;

namespace Modbot.Overlay.Views;

/// <summary>
/// The colours the overlay's screens are drawn in: Modbot's own, or the palette the person selected
/// in VRChat. The layout, the sizes and the shapes are the same in both.
/// </summary>
/// <remarks>
/// <para>Both are made by <see cref="FromColours"/>, so they can differ in colours and in nothing
/// else. <see cref="Headset"/> is Modbot's own, and what is drawn when no other colours are asked
/// for.</para>
/// <para>Plain drawing values; nothing is read here and nothing is sent. The brushes are made on
/// first use, on the UI thread.</para>
/// </remarks>
public sealed class OverlayLook
{
    private OverlayLook(DesignTokens tokens, VRChatLook vrchat)
    {
        Tokens = tokens;
        VRChat = vrchat;
    }

    /// <summary>Modbot's own colours: the headset's palette from the design tokens, with the brand's indigo.</summary>
    public static OverlayLook Headset { get; } = FromColours(ModbotColours());

    /// <summary>Modbot's colours in the same slots a VRChat palette fills.</summary>
    private static OverlayColours ModbotColours()
    {
        static PaletteColour p(Color colour) => new(colour.R, colour.G, colour.B);

        var modbot = DesignTokens.Vr.Palette;
        var text = p(modbot.Text);
        var selected = p(modbot.AccentDim);

        return new OverlayColours(
            Panel: p(modbot.Background),
            Bar: p(modbot.Surface2),
            Button: p(modbot.Surface),
            Border: p(modbot.Border),
            Hover: p(modbot.Surface3),
            Selected: selected,
            SelectedBorder: p(modbot.Accent),
            SelectedText: OverlayColours.ReadableOn(selected, text),
            Icon: text,
            Text: text,
            Subtext: p(modbot.TextDim));
    }

    /// <summary>
    /// The overlay in these colours. The headset's red, yellow and green for danger, warning and
    /// good stay as they are: those are what the data means, not decoration.
    /// </summary>
    public static OverlayLook FromColours(OverlayColours colours)
    {
        ArgumentNullException.ThrowIfNull(colours);

        static Color c(PaletteColour colour) => VRChatLook.ToColor(colour);

        // The dimmest words, which are the small ones: lifted toward the palette's own text colour
        // only as far as they need to read on the panel and on a button, and not at all when they
        // already do.
        colours = colours with
        {
            Subtext = OverlayColours.LiftedToRead(
                colours.Subtext,
                colours.Text,
                OverlayColours.LeastSmallContrast,
                colours.Panel,
                colours.Button),
        };

        var palette = ModbotPalette.VrDark with
        {
            Background = c(colours.Panel),
            Surface = c(colours.Button),
            Surface2 = c(colours.Button),
            Surface3 = c(colours.Button),
            Border = c(colours.Border),
            Border2 = c(colours.Border),
            Text = c(colours.Text),
            TextDim = c(colours.Subtext),
            TextFaint = c(colours.Subtext),
            Accent = c(colours.SelectedBorder),
            AccentForeground = c(colours.Icon),
            AccentDim = c(colours.Hover),
        };

        // Text from the mock's own sizes, a two pixel edge, and the corners it has. Read from
        // further off than a window is, so nothing is small.
        var density = new Density(
            RowHeight: 52,
            ControlHeight: 36,
            TextBase: 18,
            TextSmall: 15,
            TextTiny: 13,
            Hairline: VRChatLook.EdgeWidth,
            Radius: VRChatLook.CardRadius);

        return new OverlayLook(DesignTokens.Create(palette, density), new VRChatLook(colours));
    }

    public DesignTokens Tokens { get; }

    /// <summary>The colours and shapes the tokens have no word for.</summary>
    public VRChatLook VRChat { get; }
}

/// <summary>
/// The parts of the layout (drawn after VRChat's own menu) that the tokens have no word for: the
/// title strip, the selected tab, the icon colour and the shapes the mock gives them.
/// </summary>
/// <remarks>
/// The corner roundness and the spacing are by eye, from a picture of VRChat's menu; they are
/// constants here so that a closer look changes one number.
/// </remarks>
public sealed class VRChatLook
{
    /// <summary>How round the panel's own corners are.</summary>
    public const double FrameRadius = 14;

    /// <summary>How round a card, a row and a tab are.</summary>
    public const double CardRadius = 10;

    /// <summary>How round a small pill is.</summary>
    public const double PillRadius = 8;

    /// <summary>The edge on the panel, the cards, the rows, the tabs and the buttons.</summary>
    public const double EdgeWidth = 2;

    /// <summary>
    /// How wide and tall one of the round icon buttons in the title strip is: the size VRChat's
    /// side panels give theirs, as near as it can be read off a picture.
    /// </summary>
    public const double RoundButton = 40;

    /// <summary>How far in from the window's edge the panel is drawn, so its shadow has room to fall.</summary>
    public const double ShadowRoom = 8;

    private static readonly PaletteColour White = new(0xFF, 0xFF, 0xFF);

    private readonly Dictionary<(PaletteColour Fill, PaletteColour Edge), IBrush> _raised = [];

    internal VRChatLook(OverlayColours colours) => Colours = colours;

    public OverlayColours Colours { get; }

    /// <summary>The panel behind everything, thinned out to <paramref name="alpha"/>.</summary>
    public IBrush Panel(byte alpha = 255) => Ground(Colours.Panel, alpha);

    /// <summary>The title strip, thinned out to <paramref name="alpha"/>.</summary>
    public IBrush Bar(byte alpha = 255) => Ground(Colours.Bar, alpha);

    /// <summary>The panel's own edge, drawn in the cards' edge colour.</summary>
    public IBrush Edge => Solid(Colours.Border);

    public IBrush Button => Solid(Colours.Button);

    /// <summary>
    /// The button colour where it is a panel's own ground (a pop-up's card, a headset chat, the wrist
    /// card), thinned out to <paramref name="alpha"/>. A button itself stays <see cref="Button"/>.
    /// </summary>
    public IBrush ButtonGround(byte alpha) => Ground(Colours.Button, alpha);

    public IBrush Hover => Solid(Colours.Hover);

    public IBrush Selected => Solid(Colours.Selected);

    public IBrush SelectedEdge => Solid(Colours.SelectedBorder);

    public IBrush SelectedText => Solid(Colours.SelectedText);

    public IBrush Icon => Solid(Colours.Icon);

    public IBrush Text => Solid(Colours.Text);

    public IBrush Subtext => Solid(Colours.Subtext);

    /// <summary>The icon colour as it reads on the cards' edge colour, which a person's stand-in picture is filled with.</summary>
    public IBrush IconOnEdge => Solid(OverlayColours.LiftedToRead(
        Colours.Icon,
        Colours.Text,
        OverlayColours.LeastContrast,
        Colours.Border));

    /// <summary>
    /// The fill of the tab showing: the highlights colour itself, at full strength, where the
    /// <see cref="Selected"/> fill is a notch darker.
    /// </summary>
    public IBrush Bright => Solid(Colours.SelectedBorder);

    /// <summary>Words on <see cref="Bright"/>: the palette's text while it reads there, else near-white or near-black.</summary>
    public IBrush BrightText => Solid(OverlayColours.ReadableOn(Colours.SelectedBorder, Colours.Text));

    /// <summary>
    /// The colour of VRChat's own headings: the highlights colour, lightened toward the palette's text
    /// colour only as far as it needs to read on the panel and on the title strip. A light gold in a
    /// palette whose text is gold and whose highlights are red.
    /// </summary>
    public IBrush Heading => Solid(HeadingColour);

    private PaletteColour HeadingColour => OverlayColours.LiftedToRead(
        Colours.SelectedBorder,
        Colours.Text,
        OverlayColours.LeastContrast,
        Colours.Panel,
        Colours.Bar);

    /// <summary>
    /// The ground of the banner that holds the moderator's own row: the highlights colour at the left,
    /// running into the selected fill at the right.
    /// </summary>
    public IBrush Banner => _banner ??= new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(ToColor(Colours.SelectedBorder), 0),
            new GradientStop(ToColor(Colours.Selected), 1),
        },
    };

    private IBrush? _banner;

    /// <summary>
    /// Words on <see cref="Banner"/>: the palette's text while it reads at both ends of the banner,
    /// else near-white or near-black, whichever reads better at the worse end.
    /// </summary>
    public IBrush BannerText => Solid(WordsOnBanner);

    private PaletteColour WordsOnBanner
    {
        get
        {
            double Worst(PaletteColour words)
                => Math.Min(
                    PaletteColour.Contrast(words, Colours.SelectedBorder),
                    PaletteColour.Contrast(words, Colours.Selected));

            var best = Colours.Text;
            foreach (var candidate in new[] { Colours.Text, OverlayColours.LightWords, OverlayColours.DarkWords })
            {
                if (Worst(candidate) >= OverlayColours.LeastContrast)
                    return candidate;

                if (Worst(candidate) > Worst(best))
                    best = candidate;
            }

            return best;
        }
    }

    /// <summary>
    /// The edge of a button, a tab or a chip as VRChat draws one standing up: lighter along the top,
    /// darker along the bottom. Worked out from the button colour and its edge, so it follows any palette.
    /// </summary>
    public IBrush RaisedEdge => Raised(Colours.Button, Colours.Border);

    /// <summary>The same edge for the one that is on: the highlights colour, lighter on top and darker below.</summary>
    public IBrush RaisedBrightEdge => Raised(Colours.SelectedBorder, Colours.SelectedBorder);

    /// <summary>The soft shadow under the panel. Falls into <see cref="ShadowRoom"/>.</summary>
    /// <remarks>
    /// Its reach is the offset plus the blur, 8 px at the bottom and less elsewhere, which is exactly
    /// <see cref="ShadowRoom"/>, so the window's edge never cuts it. Change one, change the other.
    /// </remarks>
    public BoxShadows PanelShadow => new(new BoxShadow { OffsetX = 0, OffsetY = ShadowOffset, Blur = ShadowRoom - ShadowOffset, Color = ShadowColour(0xA0) });

    private const double ShadowOffset = 2;

    /// <summary>The softer one under a row, a tab or a chip.</summary>
    public BoxShadows CardShadow => new(new BoxShadow { OffsetX = 0, OffsetY = 2, Blur = 5, Color = ShadowColour(0x70) });

    /// <summary>
    /// A top-to-bottom edge: <paramref name="edge"/> lightened at the top, <paramref name="fill"/>
    /// darkened at the bottom. One brush for each pair, kept.
    /// </summary>
    private IBrush Raised(PaletteColour fill, PaletteColour edge)
    {
        if (_raised.TryGetValue((fill, edge), out var known))
            return known;

        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(ToColor(edge.Toward(White, 0.35)), 0),
                new GradientStop(ToColor(fill.Times(0.5)), 1),
            },
        };

        return _raised[(fill, edge)] = brush;
    }

    /// <summary>A shadow is the bar's colour taken a long way down, so it is dark in every palette and never black on a dark one.</summary>
    private Color ShadowColour(byte alpha)
    {
        var dark = Colours.Bar.Times(0.2);
        return Color.FromArgb(alpha, dark.R, dark.G, dark.B);
    }

    /// <summary>The dark, half see-through fill the mock gives a small pill, so it reads on any button colour.</summary>
    public static IBrush PillGround { get; } = new ImmutableSolidColorBrush(Color.FromArgb(0x88, 0, 0, 0));

    internal static Color ToColor(PaletteColour colour) => Color.FromRgb(colour.R, colour.G, colour.B);

    private static IBrush Solid(PaletteColour colour) => DesignTokens.Brush(ToColor(colour));

    private static IBrush Ground(PaletteColour colour, byte alpha)
        => alpha == 255
            ? Solid(colour)
            : DesignTokens.Brush(Color.FromArgb(alpha, colour.R, colour.G, colour.B));
}
